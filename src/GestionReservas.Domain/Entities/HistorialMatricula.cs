namespace GestionReservas.Domain.Entities;

/// <summary>
/// Registro de cuántos alumnos siguen cursando una comisión a una fecha, para analizar el desgranamiento
/// y optimizar el uso de los espacios. No es la asistencia a una clase. Los registros no se modifican ni se borran;
/// los inscriptos iniciales se guardan aparte, en <see cref="Comision.CantidadInscriptos"/>.
/// </summary>
public class HistorialMatricula
{
    public int Id { get; set; }

    public int ComisionId { get; set; }
    public Comision Comision { get; set; } = null!;

    /// <summary>Día calendario de la facultad al que corresponde el dato.</summary>
    public DateOnly FechaDato { get; set; }

    /// <summary>Cantidad de alumnos que siguen cursando a la fecha del dato.</summary>
    public int CantidadCursantes { get; set; }

    /// <summary>Momento (UTC) en que se cargó el registro. Quién lo cargó queda en la auditoría.</summary>
    public DateTime FechaCarga { get; set; } = DateTime.UtcNow;

    public string? Observaciones { get; set; }
}
