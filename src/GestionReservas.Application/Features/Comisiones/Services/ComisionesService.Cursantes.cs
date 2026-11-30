using GestionReservas.Application.Common.Exceptions;
using GestionReservas.Application.Features.Academico;
using GestionReservas.Application.Features.Comisiones.DTOs;
using GestionReservas.Domain.Constants;
using GestionReservas.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using ValidationException = GestionReservas.Application.Common.Exceptions.ValidationException;

namespace GestionReservas.Application.Features.Comisiones.Services;

// Historial de cursantes. Cada carga agrega un registro; quién lo cargó se guarda en la auditoría.
public sealed partial class ComisionesService
{
    private const string EntidadCursantes = "HistorialMatricula";
    private const string AccionCargarCursantes = "CargarCursantes";
    private const int LargoMaximoDeObservaciones = 300;
    private static readonly DateOnly PrimeraFechaDeDato = new(2000, 1, 1);

    public async Task<IReadOnlyList<RegistroDeCursantesDto>> ObtenerCursantesAsync(int id, CancellationToken cancellationToken = default)
    {
        _currentUser.ValidarPermiso(PermisosDefinidos.EspaciosVer);
        var referencia = await ObtenerReferenciaAsync(id, cancellationToken);
        await ValidarDepartamentoAsync(referencia.DepartamentoId, cancellationToken);

        var inscriptos = await _context.Comisiones.Where(c => c.Id == id)
            .Select(c => c.CantidadInscriptos).SingleAsync(cancellationToken);
        var registros = await _context.HistorialesMatricula.AsNoTracking()
            .Where(h => h.ComisionId == id)
            .OrderByDescending(h => h.FechaDato).ThenByDescending(h => h.Id)
            .ToListAsync(cancellationToken);

        var autores = PuedeVerQuienCargo()
            ? await ObtenerAutoresAsync(registros.Select(r => r.Id), cancellationToken)
            : new Dictionary<string, CargadoPorDto>();

        return registros
            .Select(r => MapearRegistro(r, inscriptos, autores.GetValueOrDefault(r.Id.ToString())))
            .ToList();
    }

    public async Task<RegistroDeCursantesDto> RegistrarCursantesAsync(
        int id, RegistrarCursantesRequest request, CancellationToken cancellationToken = default)
    {
        _currentUser.ValidarPermiso(PermisosDefinidos.EspaciosEditar);
        var datos = LeerCarga(request, _reloj.Hoy());
        var referencia = await ObtenerReferenciaAsync(id, cancellationToken);
        await ValidarDepartamentoAsync(referencia.DepartamentoId, cancellationToken);

        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        // El mismo bloqueo usan la corrección de inscriptos y la eliminación: no pueden cruzarse.
        var comision = await BloquearComisionAsync(referencia, cancellationToken);
        if (datos.Cantidad > comision.CantidadInscriptos)
        {
            throw new ValidationException("cantidad",
                $"Los cursantes ({datos.Cantidad}) no pueden superar a los inscriptos ({comision.CantidadInscriptos}).");
        }

        // Si con este dato se excede la capacidad de un aula, se guarda igual y la comisión queda marcada.
        var registro = new HistorialMatricula
        {
            ComisionId = id,
            CantidadCursantes = datos.Cantidad,
            FechaDato = datos.FechaDato,
            FechaCarga = _reloj.AhoraUtc(),
            Observaciones = datos.Observaciones
        };
        _context.HistorialesMatricula.Add(registro);
        await _context.SaveChangesAsync(cancellationToken);

        _context.RegistrarAuditoria(_currentUser, registro.FechaCarga, AccionCargarCursantes, EntidadCursantes, registro.Id,
            "Carga de cursantes",
            $"{PrefijoDeAuditoria(id)} registro #{registro.Id}: {registro.CantidadCursantes} cursantes al " +
            $"{registro.FechaDato:yyyy-MM-dd} (inscriptos: {comision.CantidadInscriptos}).");
        await _context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var autor = PuedeVerQuienCargo() ? new CargadoPorDto(_currentUser.UsuarioId, _currentUser.NombreCompleto) : null;
        return MapearRegistro(registro, comision.CantidadInscriptos, autor);
    }

    /// <summary>
    /// Una corrección no puede dejar los inscriptos por debajo de los cursantes actuales. Si no se modifican,
    /// no se controla, para no trabar otras correcciones de comisiones con datos antiguos incoherentes.
    /// </summary>
    private void ValidarInscriptosContraCursantes(Comision comision, int inscriptosNuevos)
    {
        var actual = CursantesDeComision.Actual(comision, _reloj.Hoy());
        if (inscriptosNuevos != comision.CantidadInscriptos && actual != null && inscriptosNuevos < actual.CantidadCursantes)
        {
            throw new ConflictException(
                $"No se pueden dejar {inscriptosNuevos} inscriptos porque hay {actual.CantidadCursantes} cursantes actuales.");
        }
    }

    private bool PuedeVerQuienCargo() =>
        _currentUser.IsInRole("Administrador") || _currentUser.IsInRole("SecretariaAcademica");

    private async Task<Dictionary<string, CargadoPorDto>> ObtenerAutoresAsync(IEnumerable<int> registroIds, CancellationToken ct)
    {
        var ids = registroIds.Select(x => x.ToString()).ToList();
        var eventos = await _context.Auditorias.AsNoTracking()
            .Where(a => a.Entidad == EntidadCursantes && a.Accion == AccionCargarCursantes && ids.Contains(a.EntidadId!))
            .Select(a => new
            {
                a.EntidadId,
                a.UsuarioId,
                Nombre = a.UsuarioNombre ?? (a.Usuario != null ? a.Usuario.NombreCompleto : null)
            })
            .ToListAsync(ct);
        return eventos.GroupBy(e => e.EntidadId!)
            .ToDictionary(g => g.Key, g => new CargadoPorDto(g.First().UsuarioId, g.First().Nombre));
    }

    private static (int Cantidad, DateOnly FechaDato, string? Observaciones) LeerCarga(RegistrarCursantesRequest request, DateOnly hoy)
    {
        var errores = new ErroresDeEntrada();
        if (request.Cantidad is null)
        {
            errores.Agregar("cantidad", "Debe indicar la cantidad de cursantes.");
        }
        else if (request.Cantidad < 0)
        {
            errores.Agregar("cantidad", "La cantidad de cursantes no puede ser negativa.");
        }

        if (request.FechaDato is not { } fecha)
        {
            errores.Agregar("fechaDato", "Debe indicar la fecha del dato.");
        }
        else if (fecha > hoy)
        {
            errores.Agregar("fechaDato", "La fecha del dato no puede ser futura.");
        }
        else if (fecha < PrimeraFechaDeDato)
        {
            errores.Agregar("fechaDato", $"La fecha del dato no puede ser anterior al {PrimeraFechaDeDato:dd/MM/yyyy}.");
        }

        var observaciones = errores.TextoOpcional(
            "observaciones", request.Observaciones, LargoMaximoDeObservaciones, "las observaciones");

        errores.LanzarSiHay();
        return (request.Cantidad!.Value, request.FechaDato!.Value, observaciones);
    }

    private static RegistroDeCursantesDto MapearRegistro(HistorialMatricula r, int inscriptos, CargadoPorDto? autor) =>
        new(r.Id, r.CantidadCursantes, r.FechaDato, r.Observaciones, r.FechaCarga, r.CantidadCursantes > inscriptos, autor);
}
