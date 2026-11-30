using GestionReservas.Application.Common.Exceptions;
using GestionReservas.Application.Common.Interfaces;
using GestionReservas.Application.Features.Academico;
using GestionReservas.Application.Features.Comisiones.DTOs;
using GestionReservas.Application.Features.Espacios;
using GestionReservas.Domain.Constants;
using GestionReservas.Domain.Entities;
using GestionReservas.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using ValidationException = GestionReservas.Application.Common.Exceptions.ValidationException;

namespace GestionReservas.Application.Features.Comisiones.Services;

/// <summary>
/// Gestión de comisiones y de sus aulas, días y horarios. Toda escritura bloquea en este orden:
/// ciclo, materia, cursada, comisión y espacios; y valida permisos y reglas después de bloquear.
/// </summary>
public sealed partial class ComisionesService : IComisionesService
{
    private const string EntidadAsignacion = "AsignacionEspacio";

    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly IEspacioAuthorizationService _authorization;
    private readonly TimeProvider _reloj;

    public ComisionesService(
        IApplicationDbContext context,
        ICurrentUserService currentUser,
        IEspacioAuthorizationService authorization,
        TimeProvider reloj)
    {
        _context = context;
        _currentUser = currentUser;
        _authorization = authorization;
        _reloj = reloj;
    }

    public async Task<IReadOnlyList<ComisionListadoDto>> ListarAsync(int departamentoId, CancellationToken cancellationToken = default)
    {
        _currentUser.ValidarPermiso(PermisosDefinidos.EspaciosVer);
        if (departamentoId <= 0)
        {
            throw new ValidationException("departamentoId", "departamentoId debe ser mayor que cero.");
        }

        await ValidarDepartamentoAsync(departamentoId, cancellationToken);
        var hoy = _reloj.Hoy();
        var comisiones = await ConsultaDeListado(hoy)
            .Where(c => c.Cursada.Materia.DepartamentoId == departamentoId)
            .OrderBy(c => c.Cursada.CicloLectivo.Anio).ThenBy(c => c.Cursada.Materia.Codigo).ThenBy(c => c.Codigo)
            .ToListAsync(cancellationToken);
        return comisiones.Select(c => MapearComision(c, hoy)).ToList();
    }

    public async Task<ComisionListadoDto> CrearAsync(GuardarComisionRequest request, CancellationToken cancellationToken = default)
    {
        _currentUser.ValidarPermiso(PermisosDefinidos.EspaciosEditar);
        var datos = LeerDatos(request, esAlta: true);
        var (materia, _) = await ObtenerDestinoAsync(datos, cancellationToken);
        await ValidarDepartamentoAsync(materia.DepartamentoId, cancellationToken);

        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        await _context.BloquearFilaAsync(FilaAcademica.CicloLectivo, datos.CicloLectivoId, compartido: true, cancellationToken);
        await _context.BloquearFilaAsync(FilaAcademica.Materia, datos.MateriaId, compartido: true, cancellationToken);

        // Se releen después de bloquear: el departamento o las fechas pudieron cambiar.
        var (materiaActual, periodo) = await ObtenerDestinoAsync(datos, cancellationToken);
        await ValidarDepartamentoAsync(materiaActual.DepartamentoId, cancellationToken);

        var cursadaId = await ObtenerCursadaBloqueadaAsync(datos.MateriaId, periodo, cancellationToken);
        await ValidarCodigoLibreAsync(cursadaId, datos.Codigo, null, cancellationToken);

        var comision = new Comision
        {
            CursadaId = cursadaId,
            Codigo = datos.Codigo,
            Turno = datos.Turno,
            Modalidad = datos.Modalidad,
            CantidadInscriptos = datos.AlumnosInscriptos
        };

        var plan = new PlanDeAsignaciones((datos.Asignaciones ?? Array.Empty<ItemDeAsignacion>())
            .Select(i => new CambioDeAsignacion(TipoDeCambio.Alta, new AsignacionEspacio(), i.Horario, Tramo.TodoElPeriodo)));
        ValidarHorarios(plan.Cambios.Select(c => c.Nuevo!));
        ValidarSinSuperposicionPropia(comision, periodo, plan.Cambios, _reloj.Hoy(), esListaDeComision: true);

        var espacios = await BloquearYValidarCambiosAsync(comision, periodo, plan.Cambios, cancellationToken);

        // No se registra un evento de alta: no se guarda quién creó la comisión.
        _context.Comisiones.Add(comision);
        await _context.SaveChangesAsync(cancellationToken);
        await AplicarCambiosAsync(comision.Id, periodo, plan, espacios, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return await ObtenerListadoAsync(comision.Id, cancellationToken);
    }

    public async Task<ComisionListadoDto> ActualizarAsync(int id, GuardarComisionRequest request, CancellationToken cancellationToken = default)
    {
        _currentUser.ValidarPermiso(PermisosDefinidos.EspaciosEditar);
        var datos = LeerDatos(request, esAlta: false);
        var referencia = await ObtenerReferenciaAsync(id, cancellationToken);
        await ValidarDepartamentoAsync(referencia.DepartamentoId, cancellationToken);
        await ObtenerDestinoAsync(datos, cancellationToken);

        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        foreach (var cicloId in new[] { referencia.CicloLectivoId, datos.CicloLectivoId }.Distinct().OrderBy(x => x))
        {
            await _context.BloquearFilaAsync(FilaAcademica.CicloLectivo, cicloId, compartido: true, cancellationToken);
        }
        await _context.BloquearFilaAsync(FilaAcademica.Materia, datos.MateriaId, compartido: true, cancellationToken);
        var (materia, periodo) = await ObtenerDestinoAsync(datos, cancellationToken);
        var cursadaDestino = await ObtenerCursadaBloqueadaAsync(datos.MateriaId, periodo, cancellationToken);

        var comision = await BloquearComisionAsync(referencia, cancellationToken);
        await ValidarDepartamentoAsync(materia.DepartamentoId, cancellationToken);

        var cambiaMateria = referencia.MateriaId != datos.MateriaId;
        var cambiaPeriodo = referencia.PeriodoLectivoId != datos.PeriodoLectivoId;
        if (cambiaMateria || cambiaPeriodo)
        {
            if (comision.Cursada.PeriodoLectivo.FechaInicio <= _reloj.Hoy())
            {
                throw new ConflictException("No se puede cambiar la materia, el ciclo ni el período porque el período de la comisión ya comenzó.");
            }
            if (await _context.HistorialesMatricula.AnyAsync(h => h.ComisionId == id, cancellationToken))
            {
                throw new ConflictException("No se puede cambiar la materia, el ciclo ni el período porque la comisión tiene cursantes cargados.");
            }
        }

        // Las fechas de una reubicación pertenecen a su período: no se pueden trasladar a otro.
        if (cambiaPeriodo && comision.Asignaciones.Any(a => a.VigenteDesde != null || a.VigenteHasta != null))
        {
            throw new ConflictException(
                "No se puede cambiar el ciclo ni el período porque la comisión tiene reubicaciones. Primero anulá o quitá esas asignaciones.");
        }

        ValidarInscriptosContraCursantes(comision, datos.AlumnosInscriptos);
        await ValidarCodigoLibreAsync(cursadaDestino, datos.Codigo, id, cancellationToken);
        var ahora = _reloj.AhoraUtc();
        var hoy = FechasFacultad.DiaLocal(ahora);
        var plan = new PlanDeAsignaciones(PlanificarCambios(comision, datos.Asignaciones, cambiaPeriodo, hoy));
        AgregarAnulaciones(comision, plan, ahora);
        ValidarSinSuperposicionPropia(comision, periodo, plan.Cambios, hoy, esListaDeComision: true);

        var descripcion = DescribirCambiosDeDatos(comision, datos, cambiaMateria, cambiaPeriodo);
        comision.Codigo = datos.Codigo;
        comision.Turno = datos.Turno;
        comision.Modalidad = datos.Modalidad;
        comision.CantidadInscriptos = datos.AlumnosInscriptos;

        var espacios = await BloquearYValidarCambiosAsync(comision, periodo, plan.Cambios, cancellationToken);

        comision.CursadaId = cursadaDestino;
        if (descripcion.Count > 0)
        {
            _context.RegistrarAuditoria(_currentUser, _reloj.AhoraUtc(), "ModificarComision", "Comision", id,
                "Gestión de comisiones", $"Comisión #{id}; {string.Join("; ", descripcion)}.");
        }
        await _context.SaveChangesAsync(cancellationToken);
        await AplicarCambiosAsync(id, periodo, plan, espacios, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return await ObtenerListadoAsync(id, cancellationToken);
    }

    public async Task EliminarAsync(int id, CancellationToken cancellationToken = default)
    {
        _currentUser.ValidarPermiso(PermisosDefinidos.EspaciosEditar);
        var referencia = await ObtenerReferenciaAsync(id, cancellationToken);
        await ValidarDepartamentoAsync(referencia.DepartamentoId, cancellationToken);

        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        await _context.BloquearFilaAsync(FilaAcademica.CicloLectivo, referencia.CicloLectivoId, compartido: true, cancellationToken);
        var comision = await BloquearComisionAsync(referencia, cancellationToken);

        var asignaciones = comision.Asignaciones.OrderBy(a => a.Id).ToList();
        var espacios = await BloquearEspaciosAsync(asignaciones.Select(a => a.EspacioId), cancellationToken);
        foreach (var asignacion in asignaciones)
        {
            await ValidarPuedeUsarAulaAsync(espacios[asignacion.EspacioId], cancellationToken);
        }

        if (comision.Cursada.PeriodoLectivo.FechaInicio <= _reloj.Hoy())
        {
            throw new ConflictException("No se puede eliminar la comisión porque su período ya comenzó.");
        }
        // El bloqueo de la fila impide que se carguen cursantes entre esta consulta y el borrado.
        if (await _context.HistorialesMatricula.AnyAsync(h => h.ComisionId == id, cancellationToken))
        {
            throw new ConflictException("No se puede eliminar la comisión porque tiene cursantes cargados.");
        }

        var resumen = new List<string>
        {
            $"código {comision.Codigo}",
            $"materia {comision.Cursada.Materia.Codigo}",
            $"ciclo {comision.Cursada.CicloLectivo.Anio}",
            $"período {comision.Cursada.Periodo}",
            $"inscriptos {comision.CantidadInscriptos}"
        };
        foreach (var asignacion in asignaciones)
        {
            var texto = DescribirAsignacion(espacios[asignacion.EspacioId], HorarioDe(asignacion));
            AuditarAsignacion("QuitarEspacioComision", id, asignacion.Id, $"quitada: {texto}");
            resumen.Add(texto);
        }

        _context.AsignacionesEspacio.RemoveRange(asignaciones);
        _context.Comisiones.Remove(comision);
        _context.RegistrarAuditoria(_currentUser, _reloj.AhoraUtc(), "EliminarComision", "Comision", id,
            "Gestión de comisiones", $"Comisión #{id}; eliminada: {string.Join("; ", resumen)}.");
        await _context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<HistorialAsignacionDto>> ObtenerHistorialAsignacionesAsync(int id, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsInRole("Administrador") && !_currentUser.IsInRole("SecretariaAcademica"))
        {
            throw new ForbiddenException("Solo Secretaría Académica o Administración puede consultar quién asignó o cambió aulas.");
        }

        var actuales = await _context.AsignacionesEspacio.AsNoTracking()
            .Where(a => a.ComisionId == id).Select(a => a.Id).ToListAsync(cancellationToken);
        var idsActuales = actuales.Select(a => a.ToString()).ToList();

        // El prefijo permite encontrar también asignaciones ya borradas. Los eventos anteriores a este
        // formato solo se recuperan si la asignación todavía existe.
        var prefijo = PrefijoDeAuditoria(id);
        var eventos = await _context.Auditorias.AsNoTracking()
            .Where(a => a.Entidad == EntidadAsignacion &&
                        (a.Detalle!.StartsWith(prefijo) || idsActuales.Contains(a.EntidadId!)))
            .OrderBy(a => a.FechaHora).ThenBy(a => a.Id)
            .Select(a => new HistorialAsignacionDto(a.FechaHora, a.Accion, a.UsuarioId,
                a.UsuarioNombre ?? (a.Usuario != null ? a.Usuario.NombreCompleto : null), a.Rol, a.Detalle))
            .ToListAsync(cancellationToken);

        if (eventos.Count == 0 && !await _context.Comisiones.AnyAsync(c => c.Id == id, cancellationToken))
        {
            throw new NotFoundException("Comision", id);
        }

        return eventos;
    }

    public async Task<AsignacionComisionDto> AsignarAsync(int comisionId, GuardarAsignacionComisionRequest request, CancellationToken cancellationToken = default)
    {
        var resultado = await CambiarUnaAsignacionAsync(comisionId, null, HorarioDe(request), cancellationToken);
        return resultado!;
    }

    public async Task<AsignacionComisionDto> ReasignarAsync(int comisionId, int asignacionId, GuardarAsignacionComisionRequest request, CancellationToken cancellationToken = default)
    {
        var resultado = await CambiarUnaAsignacionAsync(comisionId, asignacionId, HorarioDe(request), cancellationToken);
        return resultado!;
    }

    public async Task QuitarAsync(int comisionId, int asignacionId, CancellationToken cancellationToken = default) =>
        await CambiarUnaAsignacionAsync(comisionId, asignacionId, null, cancellationToken);

    /// <summary>Alta (sin asignacionId), corrección o baja (sin horario) de una sola asignación.</summary>
    private async Task<AsignacionComisionDto?> CambiarUnaAsignacionAsync(
        int comisionId, int? asignacionId, Horario? nuevo, CancellationToken ct)
    {
        _currentUser.ValidarPermiso(PermisosDefinidos.EspaciosEditar);
        var referencia = await ObtenerReferenciaAsync(comisionId, ct);
        await ValidarDepartamentoAsync(referencia.DepartamentoId, ct);
        if (nuevo != null)
        {
            ValidarHorarios(new[] { nuevo });
        }

        await using var transaction = await _context.Database.BeginTransactionAsync(ct);
        await _context.BloquearFilaAsync(FilaAcademica.CicloLectivo, referencia.CicloLectivoId, compartido: true, ct);
        var comision = await BloquearComisionAsync(referencia, ct);

        AsignacionEspacio? actual = null;
        if (asignacionId != null)
        {
            actual = comision.Asignaciones.FirstOrDefault(a => a.Id == asignacionId)
                ?? throw new NotFoundException("AsignacionEspacio", asignacionId);
        }

        var cambio = nuevo == null
            ? new CambioDeAsignacion(TipoDeCambio.Baja, actual!, null, TramoDe(actual!))
            : actual == null
                ? new CambioDeAsignacion(TipoDeCambio.Alta, new AsignacionEspacio(), nuevo, Tramo.TodoElPeriodo)
                // Corregir reescribe el tramo completo de la fila; su vigencia no cambia.
                : new CambioDeAsignacion(TipoDeCambio.Correccion, actual, nuevo, TramoDe(actual));
        var periodo = comision.Cursada.PeriodoLectivo;
        var ahora = _reloj.AhoraUtc();
        var hoy = FechasFacultad.DiaLocal(ahora);
        var plan = new PlanDeAsignaciones(new[] { cambio });
        AgregarAnulaciones(comision, plan, ahora);
        ValidarSinSuperposicionPropia(comision, periodo, plan.Cambios, hoy, esListaDeComision: false);

        var espacios = await BloquearYValidarCambiosAsync(comision, periodo, plan.Cambios, ct);
        await AplicarCambiosAsync(comisionId, periodo, plan, espacios, ct);
        await transaction.CommitAsync(ct);

        return nuevo == null
            ? null
            : MapearAsignacion(cambio.Fila, espacios[cambio.Fila.EspacioId],
                CursantesDeComision.CapacidadRequerida(comision, hoy), periodo, hoy);
    }
}
