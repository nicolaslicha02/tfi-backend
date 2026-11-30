namespace GestionReservas.Domain.Entities;

/// <summary>
/// Representa una asignación física recurrente u oficial para una comisión en el cronograma académico.
/// </summary>
public class AsignacionEspacio
{
    public int Id { get; set; }

    public int ComisionId { get; set; }
    public Comision Comision { get; set; } = null!;

    public int EspacioId { get; set; }
    public Espacio Espacio { get; set; } = null!;

    /// <summary>
    /// Día de la semana en el que se dicta la clase recurrente.
    /// </summary>
    public DayOfWeek DiaSemana { get; set; }

    /// <summary>
    /// Hora de inicio del bloque horario fijo.
    /// </summary>
    public TimeSpan HoraInicio { get; set; }

    /// <summary>
    /// Hora de fin del bloque horario fijo.
    /// </summary>
    public TimeSpan HoraFin { get; set; }

    /// <summary>Primer día en que rige. Si es null, rige desde el inicio del período.</summary>
    public DateOnly? VigenteDesde { get; set; }

    /// <summary>Último día en que rige. Si es null, rige hasta el fin del período.</summary>
    public DateOnly? VigenteHasta { get; set; }

    /// <summary>Asignación que esta reemplazó mediante una reubicación.</summary>
    public int? ReemplazaAsignacionId { get; set; }

    /// <summary>Fechas en que realmente rige: la vigencia propia recortada por las fechas del período.</summary>
    public static (DateOnly Desde, DateOnly Hasta) VigenciaEfectiva(
        DateOnly inicioDelPeriodo, DateOnly finDelPeriodo, DateOnly? vigenteDesde, DateOnly? vigenteHasta) =>
        (vigenteDesde > inicioDelPeriodo ? vigenteDesde.Value : inicioDelPeriodo,
         vigenteHasta < finDelPeriodo ? vigenteHasta.Value : finDelPeriodo);

    public (DateOnly Desde, DateOnly Hasta) VigenciaEfectiva(PeriodoLectivo periodo) =>
        VigenciaEfectiva(periodo.FechaInicio, periodo.FechaFin, VigenteDesde, VigenteHasta);
}
