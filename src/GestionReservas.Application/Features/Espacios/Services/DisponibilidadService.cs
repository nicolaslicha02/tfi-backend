using GestionReservas.Application.Common.Helpers;
using GestionReservas.Application.Common.Interfaces;
using GestionReservas.Application.Features.Academico;
using GestionReservas.Domain.Entities;
using GestionReservas.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GestionReservas.Application.Features.Espacios.Services;

/// <summary>
/// Implementación de la lógica de disponibilidad y cálculo de superposiciones para espacios físicos.
/// Evalúa superposiciones con bloqueos, reservas aprobadas y ocupación académica oficial (AsignacionEspacio).
/// </summary>
public class DisponibilidadService : IDisponibilidadService
{
    private readonly IApplicationDbContext _context;

    public DisponibilidadService(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<bool> EstaDisponibleAsync(
        int espacioId,
        DateTime desdeUtc,
        DateTime hastaUtc,
        int? excluirReservaId = null,
        CancellationToken cancellationToken = default)
    {
        // 1. El espacio debe existir, no estar dado de baja y estar en estado Disponible
        var espacioActivo = await _context.Espacios
            .AsNoTracking()
            .AnyAsync(e => e.Id == espacioId && e.FechaBaja == null && e.Estado == EstadoEspacio.Disponible, cancellationToken);

        if (!espacioActivo)
        {
            return false;
        }

        // 2. Verificar superposición con bloqueos: inicioA < finB AND finA > inicioB
        var tieneBloqueo = await _context.Bloqueos
            .AsNoTracking()
            .AnyAsync(b => b.EspacioId == espacioId &&
                           b.FechaHoraDesde < hastaUtc &&
                           b.FechaHoraHasta > desdeUtc,
                      cancellationToken);

        if (tieneBloqueo)
        {
            return false;
        }

        // 3. Verificar superposición con reservas aprobadas: inicioA < finB AND finA > inicioB
        var queryReservas = _context.Reservas
            .AsNoTracking()
            .Where(r => r.EspacioId == espacioId &&
                        r.Estado == EstadoReserva.Aprobada &&
                        r.FechaHoraInicio < hastaUtc &&
                        r.FechaHoraFin > desdeUtc);

        if (excluirReservaId.HasValue)
        {
            queryReservas = queryReservas.Where(r => r.Id != excluirReservaId.Value);
        }

        var tieneReservaAprobada = await queryReservas.AnyAsync(cancellationToken);
        if (tieneReservaAprobada)
        {
            return false;
        }

        // 4. Verificar superposición con asignación de cursada académica oficial
        var asignacionSuperpuesta = await ObtenerAsignacionSuperpuestaAsync(espacioId, desdeUtc, hastaUtc, cancellationToken);
        if (asignacionSuperpuesta != null)
        {
            return false;
        }

        return true;
    }

    public async Task<AsignacionEspacio?> ObtenerAsignacionSuperpuestaAsync(
        int espacioId,
        DateTime desdeUtc,
        DateTime hastaUtc,
        CancellationToken cancellationToken = default)
    {
        // La ocupación rige en las fechas del período, esté el ciclo activo o en preparación.
        var candidatas = await _context.AsignacionesEspacio
            .AsNoTracking()
            .ConDetalleAcademico()
            .VigentesEntre(FechasFacultad.DiaLocal(desdeUtc), FechasFacultad.DiaLocal(hastaUtc))
            .Where(a => a.EspacioId == espacioId)
            .ToListAsync(cancellationToken);

        // Si hay varias, se informa primero una publicada.
        return candidatas
            .Where(a => OcupacionAcademica.ClaseDe(a).SeSuperpone(desdeUtc, hastaUtc))
            .OrderByDescending(a => a.Comision.Cursada.CicloLectivo.Activo)
            .ThenBy(a => a.Id)
            .FirstOrDefault();
    }

    public IQueryable<int> ObtenerEspaciosNoDisponiblesQuery(
        DateTime desdeUtc,
        DateTime hastaUtc,
        int? excluirReservaId = null)
    {
        // 1. Espacios con bloqueos superpuestos
        var bloqueosQuery = _context.Bloqueos
            .Where(b => b.FechaHoraDesde < hastaUtc && b.FechaHoraHasta > desdeUtc)
            .Select(b => b.EspacioId);

        // 2. Espacios con reservas aprobadas superpuestas
        var reservasQuery = _context.Reservas
            .Where(r => r.Estado == EstadoReserva.Aprobada &&
                        r.FechaHoraInicio < hastaUtc &&
                        r.FechaHoraFin > desdeUtc &&
                        (!excluirReservaId.HasValue || r.Id != excluirReservaId.Value))
            .Select(r => r.EspacioId);

        // 3. Espacios dados de baja o fuera de servicio
        var inhabilitadosQuery = _context.Espacios
            .Where(e => e.FechaBaja != null || e.Estado == EstadoEspacio.FueraDeServicio)
            .Select(e => e.Id);

        var resultadoQuery = bloqueosQuery
            .Union(reservasQuery)
            .Union(inhabilitadosQuery);

        // 4. Espacios con asignaciones académicas oficiales recurrentes en cualquiera de los días del rango
        var tramos = ConstruirTramosLocales(desdeUtc, hastaUtc);
        foreach (var t in tramos)
        {
            var diaSemana = t.DiaSemana;
            var horaInicio = t.HoraInicio;
            var horaFin = t.HoraFin;

            var asignacionesTramoQuery = _context.AsignacionesEspacio
                .VigentesEntre(t.PrimeraFecha, t.UltimaFecha)
                .Where(a => a.DiaSemana == diaSemana &&
                            a.HoraInicio < horaFin &&
                            a.HoraFin > horaInicio)
                .Select(a => a.EspacioId);

            resultadoQuery = resultadoQuery.Union(asignacionesTramoQuery);
        }

        return resultadoQuery;
    }

    private static List<(DateOnly PrimeraFecha, DateOnly UltimaFecha, DayOfWeek DiaSemana, TimeSpan HoraInicio, TimeSpan HoraFin)> ConstruirTramosLocales(
        DateTime desdeUtc,
        DateTime hastaUtc)
    {
        var localDesde = DateTimeZoneHelper.ToFacultadLocal(desdeUtc);
        var localHasta = DateTimeZoneHelper.ToFacultadLocal(hastaUtc);

        var tramos = new List<(DateOnly PrimeraFecha, DateOnly UltimaFecha, DayOfWeek DiaSemana, TimeSpan HoraInicio, TimeSpan HoraFin)>();
        // Índice en 'tramos' del tramo consolidado de días completos para cada día de la semana
        var indiceDiaCompleto = new Dictionary<DayOfWeek, int>();

        for (var date = localDesde.Date; date <= localHasta.Date; date = date.AddDays(1))
        {
            var reqInicio = date == localDesde.Date ? localDesde.TimeOfDay : TimeSpan.Zero;
            var reqFin = date == localHasta.Date ? localHasta.TimeOfDay : TimeSpan.FromDays(1);

            if (reqFin <= reqInicio)
            {
                continue;
            }

            var fecha = DateOnly.FromDateTime(date);
            var esDiaCompleto = reqInicio == TimeSpan.Zero && reqFin == TimeSpan.FromDays(1);

            if (esDiaCompleto && indiceDiaCompleto.TryGetValue(date.DayOfWeek, out var indice))
            {
                // Mismo día de la semana ya consolidado: conservar la fecha mínima y extender la máxima
                var existente = tramos[indice];
                tramos[indice] = (existente.PrimeraFecha, fecha, existente.DiaSemana, existente.HoraInicio, existente.HoraFin);
                continue;
            }

            if (esDiaCompleto)
            {
                indiceDiaCompleto[date.DayOfWeek] = tramos.Count;
            }

            tramos.Add((fecha, fecha, date.DayOfWeek, reqInicio, reqFin));
        }

        return tramos;
    }
}
