using GestionReservas.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GestionReservas.Application.Features.Academico;

/// <summary>
/// Reglas únicas sobre los cursantes de una comisión. El registro actual es el de fecha de dato más reciente
/// que no sea futura; con la misma fecha, el último cargado.
/// </summary>
public static class CursantesDeComision
{
    /// <summary>
    /// Carga junto con cada comisión solo su registro actual. Es obligatorio antes de usar
    /// <see cref="Actual"/> o <see cref="CapacidadRequerida"/>.
    /// </summary>
    public static IQueryable<Comision> IncluirCursantesActuales(this IQueryable<Comision> query, DateOnly hoy) =>
        query.Include(c => c.HistorialMatriculas
            .Where(h => h.FechaDato <= hoy)
            .OrderByDescending(h => h.FechaDato).ThenByDescending(h => h.Id)
            .Take(1));

    /// <summary>Igual que la anterior, para consultas que parten de las asignaciones.</summary>
    public static IQueryable<AsignacionEspacio> IncluirCursantesActuales(this IQueryable<AsignacionEspacio> query, DateOnly hoy) =>
        query.Include(a => a.Comision).ThenInclude(c => c.HistorialMatriculas
            .Where(h => h.FechaDato <= hoy)
            .OrderByDescending(h => h.FechaDato).ThenByDescending(h => h.Id)
            .Take(1));

    public static HistorialMatricula? Actual(Comision comision, DateOnly hoy) => comision.HistorialMatriculas
        .Where(h => h.FechaDato <= hoy)
        .OrderByDescending(h => h.FechaDato).ThenByDescending(h => h.Id)
        .FirstOrDefault();

    /// <summary>Lugares que necesita la comisión: los cursantes actuales o, sin historial, los inscriptos.</summary>
    public static int CapacidadRequerida(Comision comision, DateOnly hoy) =>
        Actual(comision, hoy)?.CantidadCursantes ?? comision.CantidadInscriptos;
}
