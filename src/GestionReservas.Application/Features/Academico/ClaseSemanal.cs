using GestionReservas.Application.Common.Helpers;

namespace GestionReservas.Application.Features.Academico;

/// <summary>
/// Clase que se repite un día de la semana, en una franja local, entre dos fechas (ambas inclusive).
/// </summary>
public readonly record struct ClaseSemanal(DateOnly Desde, DateOnly Hasta, DayOfWeek Dia, TimeSpan HoraInicio, TimeSpan HoraFin)
{
    /// <summary>Fechas con clase dentro de la intersección entre la vigencia y el rango indicado.</summary>
    public IEnumerable<DateOnly> Fechas(DateOnly desde, DateOnly hasta)
    {
        var primera = desde > Desde ? desde : Desde;
        var ultima = hasta < Hasta ? hasta : Hasta;
        var corrimiento = ((int)Dia - (int)primera.DayOfWeek + 7) % 7;

        // Se itera por número de día para no desbordar DateOnly cerca de su valor máximo.
        for (var numero = primera.DayNumber + corrimiento; numero <= ultima.DayNumber; numero += 7)
        {
            yield return DateOnly.FromDayNumber(numero);
        }
    }

    public bool TieneClaseEl(DateOnly fecha) => fecha >= Desde && fecha <= Hasta && fecha.DayOfWeek == Dia;

    /// <summary>Indica si ambas tienen al menos una clase el mismo día y con horas superpuestas.</summary>
    public bool SeCruzaCon(ClaseSemanal otra) =>
        Dia == otra.Dia && HoraInicio < otra.HoraFin && HoraFin > otra.HoraInicio && Fechas(otra.Desde, otra.Hasta).Any();

    public (DateTime InicioUtc, DateTime FinUtc) IntervaloUtc(DateOnly fecha)
    {
        // Sumar sobre DateTime admite filas antiguas que terminan a las 24:00.
        var medianoche = fecha.ToDateTime(TimeOnly.MinValue);
        return (
            DateTimeZoneHelper.NormalizeToUtc(DateTime.SpecifyKind(medianoche.Add(HoraInicio), DateTimeKind.Unspecified)),
            DateTimeZoneHelper.NormalizeToUtc(DateTime.SpecifyKind(medianoche.Add(HoraFin), DateTimeKind.Unspecified)));
    }

    /// <summary>Clases que todavía no terminaron en el instante indicado.</summary>
    public List<(DateOnly Fecha, DateTime InicioUtc, DateTime FinUtc)> Pendientes(DateTime ahoraUtc)
    {
        var desde = FechasFacultad.DiaLocal(ahoraUtc).AddDays(-1);
        var resultado = new List<(DateOnly, DateTime, DateTime)>();
        foreach (var fecha in Fechas(desde, Hasta))
        {
            var (inicio, fin) = IntervaloUtc(fecha);
            if (fin > ahoraUtc)
            {
                resultado.Add((fecha, inicio, fin));
            }
        }

        return resultado;
    }

    /// <summary>Indica si alguna clase se superpone con el intervalo [desdeUtc, hastaUtc).</summary>
    public bool SeSuperpone(DateTime desdeUtc, DateTime hastaUtc)
    {
        foreach (var fecha in Fechas(FechasFacultad.DiaLocal(desdeUtc), FechasFacultad.DiaLocal(hastaUtc)))
        {
            var (inicio, fin) = IntervaloUtc(fecha);
            if (inicio < hastaUtc && fin > desdeUtc)
            {
                return true;
            }
        }

        return false;
    }
}
