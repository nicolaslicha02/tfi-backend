using GestionReservas.Application.Common.Exceptions;
using GestionReservas.Application.Common.Interfaces;
using GestionReservas.Application.Features.Academico;
using GestionReservas.Application.Features.Comisiones.DTOs;
using GestionReservas.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using ValidationException = GestionReservas.Application.Common.Exceptions.ValidationException;

namespace GestionReservas.Application.Features.Comisiones.Services;

// Validaciones, bloqueos y conversiones que comparten las operaciones de ComisionesService.
public sealed partial class ComisionesService
{
    private const int MaximoDeInscriptos = 100_000;
    private const int MaximoDeAsignaciones = 50;
    private static readonly string[] Turnos = { "Mañana", "Tarde", "Noche" };
    private static readonly string[] Modalidades = { "Presencial", "Virtual", "Híbrida" };
    private static readonly string[] NombresDeDias = { "domingo", "lunes", "martes", "miércoles", "jueves", "viernes", "sábado" };

    private sealed record ItemDeAsignacion(int? Id, Horario Horario);

    private sealed record DatosDeComision(
        int MateriaId, int CicloLectivoId, int PeriodoLectivoId, string Codigo, string Turno, string Modalidad,
        int AlumnosInscriptos, IReadOnlyList<ItemDeAsignacion>? Asignaciones);

    private sealed record ReferenciaDeComision(
        int Id, int CicloLectivoId, int PeriodoLectivoId, int MateriaId, int DepartamentoId);

    private static Horario HorarioDe(GuardarAsignacionComisionRequest r) => new(r.EspacioId, r.DiaSemana, r.HoraInicio, r.HoraFin);

    private static DatosDeComision LeerDatos(GuardarComisionRequest request, bool esAlta)
    {
        var errores = new ErroresDeEntrada();
        var materiaId = errores.IdObligatorio("materiaId", request.MateriaId, "la materia");
        var cicloId = errores.IdObligatorio("cicloLectivoId", request.CicloLectivoId, "el ciclo lectivo");
        var periodoId = errores.IdObligatorio("periodoLectivoId", request.PeriodoLectivoId, "el período");
        var codigo = errores.Texto("codigo", request.Codigo, 50, "el código de la comisión").ToUpperInvariant();
        var turno = LeerOpcion(errores, "turno", request.Turno, Turnos, "El turno");
        var modalidad = LeerOpcion(errores, "modalidad", request.Modalidad, Modalidades, "La modalidad");
        if (request.AlumnosInscriptos is not (>= 1 and <= MaximoDeInscriptos))
        {
            errores.Agregar("alumnosInscriptos", $"La cantidad de inscriptos debe estar entre 1 y {MaximoDeInscriptos}.");
        }

        List<ItemDeAsignacion>? asignaciones = null;
        if (request.Asignaciones != null)
        {
            asignaciones = new List<ItemDeAsignacion>();
            if (request.Asignaciones.Count > MaximoDeAsignaciones)
            {
                errores.Agregar("asignaciones", $"Una comisión no puede tener más de {MaximoDeAsignaciones} horarios.");
            }

            foreach (var item in request.Asignaciones)
            {
                if (item?.EspacioId is not > 0 || item.DiaSemana is not { } dia ||
                    item.HoraInicio is not { } inicio || item.HoraFin is not { } fin)
                {
                    errores.Agregar("asignaciones", "Cada asignación debe indicar espacioId, diaSemana, horaInicio y horaFin.");
                }
                else if (esAlta && item.Id != null)
                {
                    errores.Agregar("asignaciones", "Al crear una comisión las asignaciones no deben tener id.");
                }
                else
                {
                    asignaciones.Add(new ItemDeAsignacion(item.Id, new Horario(item.EspacioId.Value, dia, inicio, fin)));
                }
            }

            if (asignaciones.Where(a => a.Id != null).GroupBy(a => a.Id).Any(g => g.Count() > 1))
            {
                errores.Agregar("asignaciones", "Hay asignaciones repetidas en la lista.");
            }
        }

        errores.LanzarSiHay();
        return new DatosDeComision(materiaId, cicloId, periodoId, codigo, turno, modalidad,
            request.AlumnosInscriptos!.Value, asignaciones);
    }

    private static string LeerOpcion(ErroresDeEntrada errores, string campo, string? valor, string[] opciones, string nombre)
    {
        var opcion = opciones.FirstOrDefault(o => string.Equals(o, valor?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (opcion == null)
        {
            errores.Agregar(campo, $"{nombre} debe ser uno de estos valores: {string.Join(", ", opciones)}.");
        }

        return opcion ?? string.Empty;
    }

    private static void ValidarHorarios(IEnumerable<Horario> horarios)
    {
        foreach (var horario in horarios)
        {
            if (!Enum.IsDefined(horario.DiaSemana))
            {
                throw new ValidationException("Horario", "El día de la asignación no es válido.");
            }
            if (horario.HoraInicio < TimeSpan.Zero || horario.HoraFin >= TimeSpan.FromDays(1) || horario.HoraFin <= horario.HoraInicio)
            {
                throw new ValidationException("Horario", "La hora de fin debe ser posterior a la de inicio y anterior a las 24:00.");
            }
        }
    }

    private static string PrefijoDeAuditoria(int comisionId) => $"Comisión #{comisionId};";

    private static string DescribirAsignacion(Espacio espacio, Horario horario) =>
        $"aula {espacio.Codigo} (#{espacio.Id}), {NombresDeDias[(int)horario.DiaSemana]} " +
        $"{horario.HoraInicio:hh\\:mm}-{horario.HoraFin:hh\\:mm}";

    private void AuditarAsignacion(string accion, int comisionId, int asignacionId, string texto) =>
        _context.RegistrarAuditoria(_currentUser, _reloj.AhoraUtc(), accion, EntidadAsignacion, asignacionId,
            "Gestión de asignación académica",
            $"{PrefijoDeAuditoria(comisionId)} asignación #{asignacionId} {texto}.");

    private static List<string> DescribirCambiosDeDatos(
        Comision comision, DatosDeComision datos, bool cambiaMateria, bool cambiaPeriodo)
    {
        var cambios = new List<string>();
        if (cambiaMateria) cambios.Add($"materia #{comision.Cursada.MateriaId} -> #{datos.MateriaId}");
        if (cambiaPeriodo) cambios.Add($"período #{comision.Cursada.PeriodoLectivoId} -> #{datos.PeriodoLectivoId}");
        if (comision.Codigo != datos.Codigo) cambios.Add($"código {comision.Codigo} -> {datos.Codigo}");
        if (comision.Turno != datos.Turno) cambios.Add($"turno {comision.Turno} -> {datos.Turno}");
        if (comision.Modalidad != datos.Modalidad) cambios.Add($"modalidad {comision.Modalidad} -> {datos.Modalidad}");
        if (comision.CantidadInscriptos != datos.AlumnosInscriptos)
        {
            cambios.Add($"inscriptos {comision.CantidadInscriptos} -> {datos.AlumnosInscriptos}");
        }

        return cambios;
    }

    private async Task ValidarDepartamentoAsync(int departamentoId, CancellationToken ct)
    {
        if (!await _authorization.PuedeAdministrarDepartamentoAsync(departamentoId, ct))
        {
            throw new ForbiddenException("No posee permisos sobre las comisiones de este departamento.");
        }
    }

    private async Task ValidarPuedeUsarAulaAsync(Espacio espacio, CancellationToken ct)
    {
        if (!await _authorization.PuedeAdministrarDepartamentoAsync(espacio.DepartamentoId, ct))
        {
            throw new ForbiddenException(
                $"No puede asignar, cambiar ni quitar el aula {espacio.Codigo} porque pertenece a otro departamento.");
        }
    }

    private async Task<(Materia Materia, PeriodoLectivo Periodo)> ObtenerDestinoAsync(DatosDeComision datos, CancellationToken ct)
    {
        var materia = await _context.Materias.AsNoTracking().FirstOrDefaultAsync(m => m.Id == datos.MateriaId, ct)
            ?? throw new NotFoundException("No se encontró la materia indicada.");
        if (!await _context.CiclosLectivos.AnyAsync(c => c.Id == datos.CicloLectivoId, ct))
        {
            throw new NotFoundException("No se encontró el ciclo lectivo indicado.");
        }

        var periodo = await _context.PeriodosLectivos.AsNoTracking().FirstOrDefaultAsync(p => p.Id == datos.PeriodoLectivoId, ct)
            ?? throw new NotFoundException("No se encontró el período indicado.");
        if (periodo.CicloLectivoId != datos.CicloLectivoId)
        {
            throw new ValidationException("periodoLectivoId", "El período no pertenece al ciclo lectivo indicado.");
        }

        return (materia, periodo);
    }

    /// <summary>
    /// Crea o reutiliza la cursada y la bloquea, de modo que la unicidad del código se valide sin carreras.
    /// </summary>
    private async Task<int> ObtenerCursadaBloqueadaAsync(int materiaId, PeriodoLectivo periodo, CancellationToken ct)
    {
        await _context.AsegurarCursadaAsync(materiaId, periodo.CicloLectivoId, periodo.Id, PeriodoLectivo.NombreDe(periodo.Tipo), ct);
        var cursadaId = await _context.Cursadas.Where(c => c.MateriaId == materiaId && c.PeriodoLectivoId == periodo.Id)
            .Select(c => c.Id).SingleAsync(ct);
        await _context.BloquearFilaAsync(FilaAcademica.Cursada, cursadaId, cancellationToken: ct);
        return cursadaId;
    }

    private async Task ValidarCodigoLibreAsync(int cursadaId, string codigo, int? excluirId, CancellationToken ct)
    {
        if (await _context.Comisiones.AnyAsync(
                c => c.CursadaId == cursadaId && c.Id != excluirId && c.Codigo.Trim().ToUpper() == codigo, ct))
        {
            throw new ConflictException($"Ya existe la comisión '{codigo}' en esa materia y período.");
        }
    }

    private async Task<ReferenciaDeComision> ObtenerReferenciaAsync(int id, CancellationToken ct) =>
        await _context.Comisiones.AsNoTracking().Where(c => c.Id == id)
            .Select(c => new ReferenciaDeComision(c.Id, c.Cursada.CicloLectivoId, c.Cursada.PeriodoLectivoId,
                c.Cursada.MateriaId, c.Cursada.Materia.DepartamentoId))
            .FirstOrDefaultAsync(ct)
        ?? throw new NotFoundException("Comision", id);

    private async Task<Comision> BloquearComisionAsync(ReferenciaDeComision referencia, CancellationToken ct)
    {
        await _context.BloquearFilaAsync(FilaAcademica.Comision, referencia.Id, cancellationToken: ct);
        var comision = await _context.Comisiones
            .Include(c => c.Cursada).ThenInclude(c => c.Materia)
            .Include(c => c.Cursada).ThenInclude(c => c.PeriodoLectivo)
            .Include(c => c.Cursada).ThenInclude(c => c.CicloLectivo)
            .Include(c => c.Asignaciones)
            .IncluirCursantesActuales(_reloj.Hoy())
            .FirstOrDefaultAsync(c => c.Id == referencia.Id, ct)
            ?? throw new NotFoundException("Comision", referencia.Id);

        // Si se movió mientras se esperaba el bloqueo, los bloqueos ya tomados no son los correctos.
        if (comision.Cursada.PeriodoLectivoId != referencia.PeriodoLectivoId || comision.Cursada.MateriaId != referencia.MateriaId)
        {
            throw new ConflictException("La comisión cambió mientras se procesaba el pedido. Volvé a intentar.");
        }

        await ValidarDepartamentoAsync(comision.Cursada.Materia.DepartamentoId, ct);
        return comision;
    }

    private IQueryable<Comision> ConsultaDeListado(DateOnly hoy) => _context.Comisiones.AsNoTracking()
        .IncluirCursantesActuales(hoy)
        .Include(c => c.Cursada).ThenInclude(c => c.Materia).ThenInclude(m => m.Departamento)
        .Include(c => c.Cursada).ThenInclude(c => c.PeriodoLectivo)
        .Include(c => c.Cursada).ThenInclude(c => c.CicloLectivo)
        .Include(c => c.Asignaciones).ThenInclude(a => a.Espacio);

    private async Task<ComisionListadoDto> ObtenerListadoAsync(int id, CancellationToken ct)
    {
        var hoy = _reloj.Hoy();
        return MapearComision(await ConsultaDeListado(hoy).SingleAsync(c => c.Id == id, ct), hoy);
    }

    private static ComisionListadoDto MapearComision(Comision c, DateOnly hoy)
    {
        var cursada = c.Cursada;
        var cursantes = CursantesDeComision.Actual(c, hoy);
        var requerida = CursantesDeComision.CapacidadRequerida(c, hoy);
        var periodo = cursada.PeriodoLectivo;
        List<AsignacionComisionDto> Mapear(IEnumerable<AsignacionEspacio> filas) => filas
            .OrderBy(a => a.DiaSemana).ThenBy(a => a.HoraInicio).ThenBy(a => a.VigenteDesde ?? periodo.FechaInicio)
            .Select(a => MapearAsignacion(a, a.Espacio, requerida, periodo, hoy)).ToList();
        var porVigencia = c.Asignaciones.ToLookup(a => EsAnterior(a, periodo, hoy));
        var asignaciones = Mapear(porVigencia[false]);
        return new ComisionListadoDto(
            c.Id, c.Codigo, cursada.Materia.Codigo, cursada.Materia.Nombre,
            cursada.Materia.DepartamentoId, cursada.Materia.Departamento.Nombre, cursada.CicloLectivo.Anio,
            cursada.Periodo, c.Turno, c.Modalidad, c.CantidadInscriptos,
            asignaciones.Count > 0 ? "Asignada" : "SinAsignar", asignaciones,
            cursada.MateriaId, cursada.CicloLectivoId, cursada.PeriodoLectivoId,
            FechasFacultad.DiaDeCiclo(cursada.CicloLectivo.FechaInicio), FechasFacultad.DiaDeCiclo(cursada.CicloLectivo.FechaFin),
            cursada.PeriodoLectivo.FechaInicio, cursada.PeriodoLectivo.FechaFin, cursada.CicloLectivo.Activo,
            asignaciones.Any(a => a.CapacidadExcedida),
            cursantes?.CantidadCursantes, cursantes?.FechaDato,
            Mapear(porVigencia[true]));
    }

    private static AsignacionComisionDto MapearAsignacion(
        AsignacionEspacio a, Espacio espacio, int capacidadRequerida, PeriodoLectivo periodo, DateOnly hoy)
    {
        var (desde, hasta) = a.VigenciaEfectiva(periodo);
        var estado = desde > hoy ? EstadoVigencia.Programada
            : hasta < hoy ? EstadoVigencia.Anterior
            : EstadoVigencia.Actual;
        // En una asignación ya reemplazada la capacidad actual no dice nada: no se marca.
        var excedida = !EsAnterior(a, periodo, hoy) && capacidadRequerida > espacio.CapacidadMaxima;
        return new AsignacionComisionDto(a.Id, a.EspacioId, espacio.Codigo, espacio.Nombre, a.DiaSemana,
            a.HoraInicio, a.HoraFin, espacio.CapacidadMaxima, excedida, desde, hasta, estado, a.ReemplazaAsignacionId);
    }
}
