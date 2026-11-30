using GestionReservas.Domain.Enums;

namespace GestionReservas.Domain.Entities;

/// <summary>
/// Período de un ciclo lectivo con fechas propias. Las fechas son días calendario de la facultad, sin hora.
/// </summary>
public class PeriodoLectivo
{
    public int Id { get; set; }

    public int CicloLectivoId { get; set; }
    public CicloLectivo CicloLectivo { get; set; } = null!;

    public TipoPeriodo Tipo { get; set; }

    /// <summary>Primer día del período (inclusive).</summary>
    public DateOnly FechaInicio { get; set; }

    /// <summary>Último día del período (inclusive).</summary>
    public DateOnly FechaFin { get; set; }

    public ICollection<Cursada> Cursadas { get; set; } = new List<Cursada>();

    /// <summary>Denominación que se guarda en <see cref="Cursada.Periodo"/> y devuelve el listado.</summary>
    public static string NombreDe(TipoPeriodo tipo) => tipo switch
    {
        TipoPeriodo.PrimerCuatrimestre => "1er Cuatrimestre",
        TipoPeriodo.SegundoCuatrimestre => "2do Cuatrimestre",
        TipoPeriodo.Anual => "Anual",
        _ => throw new ArgumentOutOfRangeException(nameof(tipo), tipo, "Tipo de período desconocido.")
    };
}
