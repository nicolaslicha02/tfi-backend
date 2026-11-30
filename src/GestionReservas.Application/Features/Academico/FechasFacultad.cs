using GestionReservas.Application.Common.Helpers;

namespace GestionReservas.Application.Features.Academico;

/// <summary>
/// Conversiones entre instantes UTC y días calendario de la facultad.
/// </summary>
public static class FechasFacultad
{
    public static DateTime AhoraUtc(this TimeProvider reloj) => reloj.GetUtcNow().UtcDateTime;

    /// <summary>Día calendario en la facultad al que pertenece un instante.</summary>
    public static DateOnly DiaLocal(DateTime instanteUtc) =>
        DateOnly.FromDateTime(DateTimeZoneHelper.ToFacultadLocal(instanteUtc));

    public static DateOnly Hoy(this TimeProvider reloj) => DiaLocal(reloj.AhoraUtc());

    // CicloLectivo conserva columnas con hora: el componente de fecha en UTC es el día calendario.
    public static DateOnly DiaDeCiclo(DateTime fechaDeCiclo) => DateOnly.FromDateTime(fechaDeCiclo);

    public static DateTime InicioDeCiclo(DateOnly dia) => DateTime.SpecifyKind(dia.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);

    public static DateTime FinDeCiclo(DateOnly dia) => DateTime.SpecifyKind(dia.ToDateTime(new TimeOnly(23, 59, 59)), DateTimeKind.Utc);
}
