using GestionReservas.Application.Common.Exceptions;
using GestionReservas.Application.Common.Interfaces;
using GestionReservas.Application.Features.Academico;
using GestionReservas.Application.Features.Comisiones.DTOs;
using GestionReservas.Domain.Constants;
using GestionReservas.Domain.Entities;
using ValidationException = GestionReservas.Application.Common.Exceptions.ValidationException;

namespace GestionReservas.Application.Features.Comisiones.Services;

// Reubicación: un cambio real que rige desde una fecha. La asignación anterior se conserva para las fechas
// previas. Para corregir un error de carga se usa la corrección de la asignación, que reescribe todo su tramo.
public sealed partial class ComisionesService
{
    public async Task<ReubicacionDto> ReubicarAsync(
        int comisionId, int asignacionId, ReubicarAsignacionRequest request, CancellationToken cancellationToken = default)
    {
        _currentUser.ValidarPermiso(PermisosDefinidos.EspaciosEditar);
        if (!_currentUser.IsInRole("Administrador") && !_currentUser.IsInRole("SecretariaAcademica"))
        {
            throw new ForbiddenException("Solo Secretaría Académica o Administración puede reubicar aulas desde una fecha.");
        }

        var desde = LeerReubicacion(request, _reloj.Hoy());
        var referencia = await ObtenerReferenciaAsync(comisionId, cancellationToken);

        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        await _context.BloquearFilaAsync(FilaAcademica.CicloLectivo, referencia.CicloLectivoId, compartido: true, cancellationToken);
        var comision = await BloquearComisionAsync(referencia, cancellationToken);
        var actual = comision.Asignaciones.FirstOrDefault(a => a.Id == asignacionId)
            ?? throw new NotFoundException("AsignacionEspacio", asignacionId);

        var periodo = comision.Cursada.PeriodoLectivo;
        var (inicio, fin) = actual.VigenciaEfectiva(periodo);
        if (desde <= inicio)
        {
            throw new ConflictException(
                $"La reubicación debe regir después del {inicio:yyyy-MM-dd}, cuando empieza esta asignación. Para cambiarla en toda su vigencia, usá la corrección.");
        }
        if (desde > fin)
        {
            throw new ConflictException($"Esta asignación rige hasta el {fin:yyyy-MM-dd}; no se puede reubicar desde una fecha posterior.");
        }

        var anterior = HorarioDe(actual);
        var nuevo = new Horario(
            request.EspacioId!.Value,
            request.DiaSemana ?? actual.DiaSemana,
            request.HoraInicio ?? actual.HoraInicio,
            request.HoraFin ?? actual.HoraFin);
        ValidarHorarios(new[] { nuevo });
        if (nuevo == anterior)
        {
            throw new ValidationException("espacioId", "La reubicación debe cambiar el aula, el día o el horario.");
        }

        var ahora = _reloj.AhoraUtc();
        var hoy = FechasFacultad.DiaLocal(ahora);
        if (desde == hoy && (EmpezoLaClaseDeHoy(anterior, hoy, ahora) || EmpezoLaClaseDeHoy(nuevo, hoy, ahora)))
        {
            throw new ConflictException("La clase de hoy ya empezó. Indicá una fecha desde mañana.");
        }

        var tramoNuevo = new Tramo(desde, actual.VigenteHasta);
        if (!ClaseEn(periodo, nuevo, tramoNuevo).Fechas(desde, fin).Any())
        {
            throw new ConflictException(
                $"No hay ninguna clase del {NombresDeDias[(int)nuevo.DiaSemana]} entre el {desde:yyyy-MM-dd} y el {fin:yyyy-MM-dd}.");
        }

        var fila = new AsignacionEspacio();
        var plan = new PlanDeAsignaciones(new[]
        {
            new CambioDeAsignacion(TipoDeCambio.Cierre, actual, null, new Tramo(actual.VigenteDesde, desde.AddDays(-1))),
            new CambioDeAsignacion(TipoDeCambio.Reubicacion, fila, nuevo, tramoNuevo) { Reemplazada = actual }
        });
        // Si ya había una reubicación posterior, pasa a reemplazar a la nueva: queda en el medio de la cadena.
        var posterior = comision.Asignaciones.FirstOrDefault(a => a.ReemplazaAsignacionId == actual.Id);
        if (posterior != null)
        {
            plan.Enlaces.Add((posterior, fila));
        }

        ValidarSinSuperposicionPropia(comision, periodo, plan.Cambios, hoy, esListaDeComision: false);
        var espacios = await BloquearYValidarCambiosAsync(comision, periodo, plan.Cambios, cancellationToken);
        await AplicarCambiosAsync(comisionId, periodo, plan, espacios, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var requerida = CursantesDeComision.CapacidadRequerida(comision, hoy);
        return new ReubicacionDto(
            MapearAsignacion(actual, espacios[actual.EspacioId], requerida, periodo, hoy),
            MapearAsignacion(fila, espacios[fila.EspacioId], requerida, periodo, hoy));
    }

    private static DateOnly LeerReubicacion(ReubicarAsignacionRequest request, DateOnly hoy)
    {
        var errores = new ErroresDeEntrada();
        if (request.VigenteDesde is not { } desde)
        {
            errores.Agregar("vigenteDesde", "Debe indicar desde qué fecha rige la reubicación.");
        }
        else if (desde < hoy)
        {
            errores.Agregar("vigenteDesde", "La reubicación no puede regir desde una fecha anterior a hoy.");
        }

        errores.IdObligatorio("espacioId", request.EspacioId, "el aula de destino");
        errores.LanzarSiHay();
        return request.VigenteDesde!.Value;
    }
}
