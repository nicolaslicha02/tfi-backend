using GestionReservas.Application.Common.Interfaces;
using GestionReservas.Domain.Entities;
using GestionReservas.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GestionReservas.Application.Features.Academico;

/// <summary>
/// Regla única de ocupación académica. Una asignación ocupa su espacio en las fechas del período de su cursada
/// recortadas por su propia vigencia, esté el ciclo activo o en preparación. La activación del ciclo solo decide
/// si se publica en el calendario.
/// </summary>
public static class OcupacionAcademica
{
    public static IQueryable<AsignacionEspacio> ConDetalleAcademico(this IQueryable<AsignacionEspacio> query) => query
        .Include(a => a.Comision).ThenInclude(c => c.Cursada).ThenInclude(c => c.Materia)
        .Include(a => a.Comision).ThenInclude(c => c.Cursada).ThenInclude(c => c.PeriodoLectivo)
        .Include(a => a.Comision).ThenInclude(c => c.Cursada).ThenInclude(c => c.CicloLectivo);

    /// <summary>Asignaciones cuyo período y vigencia tocan el rango de fechas (inclusive).</summary>
    public static IQueryable<AsignacionEspacio> VigentesEntre(this IQueryable<AsignacionEspacio> query, DateOnly desde, DateOnly hasta) =>
        query.Where(a => a.Comision.Cursada.PeriodoLectivo.FechaInicio <= hasta &&
                         a.Comision.Cursada.PeriodoLectivo.FechaFin >= desde &&
                         (a.VigenteDesde == null || a.VigenteDesde <= hasta) &&
                         (a.VigenteHasta == null || a.VigenteHasta >= desde));

    /// <summary>Requiere la asignación cargada con <see cref="ConDetalleAcademico"/>.</summary>
    public static ClaseSemanal ClaseDe(AsignacionEspacio asignacion)
    {
        var (desde, hasta) = asignacion.VigenciaEfectiva(asignacion.Comision.Cursada.PeriodoLectivo);
        return new ClaseSemanal(desde, hasta, asignacion.DiaSemana, asignacion.HoraInicio, asignacion.HoraFin);
    }

    /// <summary>
    /// Mensaje para quien intenta reservar o bloquear. Si el ciclo está en preparación no nombra la materia
    /// ni la comisión, porque esa carga todavía no está publicada.
    /// </summary>
    public static string MensajeEspacioOcupado(AsignacionEspacio asignacion)
    {
        var cursada = asignacion.Comision.Cursada;
        return cursada.CicloLectivo.Activo
            ? $"El espacio se encuentra ocupado por la cursada oficial: {cursada.Materia.Nombre} - Comisión {asignacion.Comision.Codigo}."
            : $"El espacio está tomado por la carga del ciclo lectivo {cursada.CicloLectivo.Anio}, que todavía está en preparación.";
    }

    /// <summary>
    /// Asignaciones del espacio que tienen alguna clase en curso o futura, con los cursantes actuales cargados.
    /// </summary>
    public static async Task<List<AsignacionEspacio>> ConClasesPendientesAsync(
        IApplicationDbContext context, int espacioId, DateTime ahoraUtc, CancellationToken cancellationToken)
    {
        var hoy = FechasFacultad.DiaLocal(ahoraUtc);
        var desde = hoy.AddDays(-1);
        var candidatas = await context.AsignacionesEspacio.AsNoTracking().ConDetalleAcademico()
            .IncluirCursantesActuales(hoy)
            .Where(a => a.EspacioId == espacioId && a.Comision.Cursada.PeriodoLectivo.FechaFin >= desde &&
                        (a.VigenteHasta == null || a.VigenteHasta >= desde))
            .ToListAsync(cancellationToken);
        return candidatas.Where(a => ClaseDe(a).Pendientes(ahoraUtc).Count > 0).ToList();
    }

    /// <summary>
    /// Busca el primer cruce de las clases que todavía no terminaron contra otras comisiones, reservas aprobadas
    /// y bloqueos. Debe llamarse con el bloqueo del espacio ya tomado. Devuelve null si no hay cruces.
    /// </summary>
    public static async Task<string?> BuscarCruceAsync(
        IApplicationDbContext context,
        int espacioId,
        ClaseSemanal clase,
        IReadOnlyCollection<int> asignacionesExcluidas,
        DateTime ahoraUtc,
        CancellationToken cancellationToken)
    {
        var pendientes = clase.Pendientes(ahoraUtc);
        if (pendientes.Count == 0)
        {
            return null;
        }

        var primerDia = pendientes[0].Fecha;
        var ultimoDia = pendientes[^1].Fecha;
        var otras = await context.AsignacionesEspacio.AsNoTracking().ConDetalleAcademico()
            .VigentesEntre(primerDia, ultimoDia)
            .Where(a => a.EspacioId == espacioId && a.DiaSemana == clase.Dia &&
                        a.HoraInicio < clase.HoraFin && a.HoraFin > clase.HoraInicio &&
                        !asignacionesExcluidas.Contains(a.Id))
            .ToListAsync(cancellationToken);

        var clasesAjenas = otras.Select(ClaseDe).ToList();
        foreach (var pendiente in pendientes)
        {
            if (clasesAjenas.Any(c => c.TieneClaseEl(pendiente.Fecha)))
            {
                return $"El espacio ya tiene una comisión asignada en ese día y horario (primer cruce el {pendiente.Fecha:yyyy-MM-dd}).";
            }
        }

        // Los eventos que ya terminaron no impiden asignar.
        var inicio = pendientes[0].InicioUtc;
        var fin = pendientes[^1].FinUtc;
        var reservas = await context.Reservas.AsNoTracking()
            .Where(r => r.EspacioId == espacioId && r.Estado == EstadoReserva.Aprobada &&
                        r.FechaHoraFin > ahoraUtc && r.FechaHoraInicio < fin && r.FechaHoraFin > inicio)
            .Select(r => new { Desde = r.FechaHoraInicio, Hasta = r.FechaHoraFin })
            .ToListAsync(cancellationToken);
        var bloqueos = await context.Bloqueos.AsNoTracking()
            .Where(b => b.EspacioId == espacioId &&
                        b.FechaHoraHasta > ahoraUtc && b.FechaHoraDesde < fin && b.FechaHoraHasta > inicio)
            .Select(b => new { Desde = b.FechaHoraDesde, Hasta = b.FechaHoraHasta })
            .ToListAsync(cancellationToken);

        var eventos = reservas.Concat(bloqueos).ToList();
        foreach (var pendiente in pendientes)
        {
            if (eventos.Any(e => e.Desde < pendiente.FinUtc && e.Hasta > pendiente.InicioUtc))
            {
                return $"El espacio tiene una reserva o bloqueo incompatible el {pendiente.Fecha:yyyy-MM-dd}.";
            }
        }

        return null;
    }
}
