using GestionReservas.Application.Common.Exceptions;
using GestionReservas.Application.Features.Academico;
using GestionReservas.Domain.Entities;
using GestionReservas.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using ValidationException = GestionReservas.Application.Common.Exceptions.ValidationException;

namespace GestionReservas.Application.Features.Comisiones.Services;

// Todo cambio de aulas, días y horarios (alta, corrección, baja, reubicación y anulación) se arma como un plan
// y pasa por el mismo recorrido: superposición propia, bloqueo de espacios, validación y guardado.
public sealed partial class ComisionesService
{
    private sealed record Horario(int EspacioId, DayOfWeek DiaSemana, TimeSpan HoraInicio, TimeSpan HoraFin);

    /// <summary>Vigencia propia de una asignación. Null hereda el inicio o el fin del período.</summary>
    private sealed record Tramo(DateOnly? Desde, DateOnly? Hasta)
    {
        public static readonly Tramo TodoElPeriodo = new(null, null);
    }

    private enum TipoDeCambio
    {
        Alta,
        /// <summary>Modifica la misma fila. Si el horario no cambia, solo se revalida (cambio de período).</summary>
        Correccion,
        Baja,
        /// <summary>La fila deja de regir el día anterior a una reubicación.</summary>
        Cierre,
        /// <summary>Fila nueva que rige desde la fecha de una reubicación.</summary>
        Reubicacion,
        /// <summary>La fila recupera vigencia porque se anuló la reubicación que la reemplazaba.</summary>
        Restauracion
    }

    private sealed record CambioDeAsignacion(TipoDeCambio Tipo, AsignacionEspacio Fila, Horario? Nuevo, Tramo Tramo)
    {
        /// <summary>La fila ya guardada sobre la que se opera, o null si es una fila nueva.</summary>
        public AsignacionEspacio? Actual => Tipo is TipoDeCambio.Alta or TipoDeCambio.Reubicacion ? null : Fila;

        /// <summary>En una reubicación, la asignación a la que reemplaza.</summary>
        public AsignacionEspacio? Reemplazada { get; init; }

        /// <summary>Primer día que la fila recupera al anular una reubicación.</summary>
        public DateOnly? RecuperaDesde { get; init; }

        public bool Recupera => RecuperaDesde != null;

        /// <summary>Indica si pasa a ocupar algo que antes no ocupaba. Debe evaluarse antes de guardar.</summary>
        public bool AmpliaOcupacion => Tipo is TipoDeCambio.Alta or TipoDeCambio.Reubicacion or TipoDeCambio.Restauracion ||
            (Tipo == TipoDeCambio.Correccion && (Recupera || HorarioDe(Fila) != Nuevo));
    }

    private sealed class PlanDeAsignaciones
    {
        public PlanDeAsignaciones(IEnumerable<CambioDeAsignacion> cambios) => Cambios = cambios.ToList();

        public List<CambioDeAsignacion> Cambios { get; }

        /// <summary>Filas cuyo "reemplaza a" cambia. La predecesora puede ser una fila todavía no guardada.</summary>
        public List<(AsignacionEspacio Fila, AsignacionEspacio Predecesora)> Enlaces { get; } = new();

        /// <summary>Reubicaciones anuladas: id de la fila quitada y asignación que vuelve a regir.</summary>
        public Dictionary<int, AsignacionEspacio> Anuladas { get; } = new();
    }

    private static Horario HorarioDe(AsignacionEspacio a) => new(a.EspacioId, a.DiaSemana, a.HoraInicio, a.HoraFin);

    private static Tramo TramoDe(AsignacionEspacio a) => new(a.VigenteDesde, a.VigenteHasta);

    private static ClaseSemanal ClaseEn(PeriodoLectivo periodo, Horario horario, Tramo tramo)
    {
        var (desde, hasta) = AsignacionEspacio.VigenciaEfectiva(periodo.FechaInicio, periodo.FechaFin, tramo.Desde, tramo.Hasta);
        return new ClaseSemanal(desde, hasta, horario.DiaSemana, horario.HoraInicio, horario.HoraFin);
    }

    /// <summary>Reemplazada por una reubicación y ya vencida: se informa aparte y no se edita desde la comisión.</summary>
    private static bool EsAnterior(AsignacionEspacio a, PeriodoLectivo periodo, DateOnly hoy) =>
        a.VigenteHasta != null && a.VigenciaEfectiva(periodo).Hasta < hoy;

    private static bool EmpezoLaClaseDeHoy(Horario horario, DateOnly hoy, DateTime ahoraUtc)
    {
        var clase = new ClaseSemanal(hoy, hoy, horario.DiaSemana, horario.HoraInicio, horario.HoraFin);
        return clase.TieneClaseEl(hoy) && clase.IntervaloUtc(hoy).InicioUtc <= ahoraUtc;
    }

    /// <summary>Traduce la lista final enviada en un PUT a altas, correcciones y bajas.</summary>
    private static List<CambioDeAsignacion> PlanificarCambios(
        Comision comision, IReadOnlyList<ItemDeAsignacion>? items, bool cambiaPeriodo, DateOnly hoy)
    {
        // Las asignaciones anteriores no integran la lista: no se modifican ni se borran desde aquí.
        var editables = comision.Asignaciones
            .Where(a => !EsAnterior(a, comision.Cursada.PeriodoLectivo, hoy)).OrderBy(a => a.Id).ToList();
        if (items == null)
        {
            // Al cambiar de período, las asignaciones se mueven a otras fechas y hay que revalidarlas.
            return cambiaPeriodo
                ? editables.Select(a => new CambioDeAsignacion(TipoDeCambio.Correccion, a, HorarioDe(a), TramoDe(a))).ToList()
                : new List<CambioDeAsignacion>();
        }

        var cambios = new List<CambioDeAsignacion>();
        foreach (var item in items)
        {
            if (item.Id == null)
            {
                ValidarHorarios(new[] { item.Horario });
                cambios.Add(new CambioDeAsignacion(TipoDeCambio.Alta, new AsignacionEspacio(), item.Horario, Tramo.TodoElPeriodo));
                continue;
            }

            var actual = comision.Asignaciones.FirstOrDefault(a => a.Id == item.Id)
                ?? throw new NotFoundException("AsignacionEspacio", item.Id);
            if (!editables.Contains(actual))
            {
                throw new ConflictException(
                    $"La asignación #{actual.Id} es anterior y no se modifica desde la lista de la comisión. Actualizá los datos y volvé a intentar.");
            }

            var sinModificar = HorarioDe(actual) == item.Horario;
            if (!sinModificar)
            {
                ValidarHorarios(new[] { item.Horario });
            }
            if (!sinModificar || cambiaPeriodo)
            {
                cambios.Add(new CambioDeAsignacion(TipoDeCambio.Correccion, actual, item.Horario, TramoDe(actual)));
            }
        }

        var conservadas = items.Where(i => i.Id != null).Select(i => i.Id!.Value).ToHashSet();
        cambios.AddRange(editables.Where(a => !conservadas.Contains(a.Id))
            .Select(a => new CambioDeAsignacion(TipoDeCambio.Baja, a, null, TramoDe(a))));
        return cambios;
    }

    /// <summary>
    /// Quitar una reubicación que todavía no empezó la anula: la asignación anterior recupera su vigencia.
    /// Quitar una que ya empezó es corregir un error de carga y no restaura nada.
    /// </summary>
    private static void AgregarAnulaciones(Comision comision, PlanDeAsignaciones plan, DateTime ahoraUtc)
    {
        var quitadas = plan.Cambios.Where(c => c.Tipo == TipoDeCambio.Baja).Select(c => c.Fila.Id).ToHashSet();
        if (quitadas.Count == 0)
        {
            return;
        }

        var hoy = FechasFacultad.DiaLocal(ahoraUtc);
        AsignacionEspacio? SucesoraDe(AsignacionEspacio a) =>
            comision.Asignaciones.FirstOrDefault(x => x.ReemplazaAsignacionId == a.Id);

        // Todavía no rige si empieza más adelante, o si empieza hoy y no arrancó ninguna de las dos clases del día.
        bool NoEmpezo(AsignacionEspacio reubicacion, AsignacionEspacio reemplazada) =>
            reubicacion.VigenteDesde is { } desde &&
            (desde > hoy || (desde == hoy &&
                             !EmpezoLaClaseDeHoy(HorarioDe(reubicacion), hoy, ahoraUtc) &&
                             !EmpezoLaClaseDeHoy(HorarioDe(reemplazada), hoy, ahoraUtc)));

        foreach (var queda in comision.Asignaciones.Where(a => !quitadas.Contains(a.Id)).OrderBy(a => a.Id).ToList())
        {
            var reemplazada = queda;
            var sucesora = SucesoraDe(queda);
            AsignacionEspacio? primeraAnulada = null;
            var hasta = queda.VigenteHasta;
            while (sucesora != null && quitadas.Contains(sucesora.Id) && NoEmpezo(sucesora, reemplazada))
            {
                primeraAnulada ??= sucesora;
                hasta = sucesora.VigenteHasta;
                plan.Anuladas[sucesora.Id] = queda;
                reemplazada = sucesora;
                sucesora = SucesoraDe(sucesora);
            }

            if (primeraAnulada == null)
            {
                continue;
            }

            var tramo = new Tramo(queda.VigenteDesde, hasta);
            var indice = plan.Cambios.FindIndex(c => c.Fila == queda);
            if (indice >= 0)
            {
                plan.Cambios[indice] = plan.Cambios[indice] with { Tramo = tramo, RecuperaDesde = primeraAnulada.VigenteDesde };
            }
            else
            {
                plan.Cambios.Add(new CambioDeAsignacion(TipoDeCambio.Restauracion, queda, HorarioDe(queda), tramo)
                {
                    RecuperaDesde = primeraAnulada.VigenteDesde
                });
            }

            if (sucesora != null && !quitadas.Contains(sucesora.Id))
            {
                plan.Enlaces.Add((sucesora, queda));
            }
        }
    }

    /// <summary>
    /// Una comisión no puede tener dos clases a la vez. Solo se informan los casos en los que algún cambio
    /// amplía lo que ocupa; dos horarios en tramos de fechas distintos no se superponen.
    /// </summary>
    private static void ValidarSinSuperposicionPropia(
        Comision comision, PeriodoLectivo periodo, IReadOnlyList<CambioDeAsignacion> cambios, DateOnly hoy, bool esListaDeComision)
    {
        var finales = new List<(ClaseSemanal Clase, bool Amplia, bool Recupera, bool Anterior)>();
        foreach (var fila in comision.Asignaciones)
        {
            var cambio = cambios.FirstOrDefault(c => c.Actual == fila);
            if (cambio == null)
            {
                finales.Add((ClaseEn(periodo, HorarioDe(fila), TramoDe(fila)), false, false, EsAnterior(fila, periodo, hoy)));
            }
            else if (cambio.Tipo != TipoDeCambio.Baja)
            {
                finales.Add((ClaseEn(periodo, cambio.Nuevo ?? HorarioDe(fila), cambio.Tramo),
                    cambio.AmpliaOcupacion, cambio.Recupera, false));
            }
        }
        finales.AddRange(cambios.Where(c => c.Actual == null)
            .Select(c => (ClaseEn(periodo, c.Nuevo!, c.Tramo), true, false, false)));

        for (var i = 0; i < finales.Count; i++)
        {
            for (var j = i + 1; j < finales.Count; j++)
            {
                var (a, b) = (finales[i], finales[j]);
                if (!(a.Amplia || b.Amplia) || !a.Clase.SeCruzaCon(b.Clase))
                {
                    continue;
                }

                if (a.Recupera || b.Recupera)
                {
                    throw new ConflictException(
                        "No se puede anular la reubicación porque el horario que se recupera se superpone con otro de la comisión.");
                }
                if (a.Anterior || b.Anterior)
                {
                    var anterior = a.Anterior ? a.Clase : b.Clase;
                    throw new ConflictException(
                        $"El horario se superpone con una asignación anterior de la comisión, que rigió del {anterior.Desde:yyyy-MM-dd} al {anterior.Hasta:yyyy-MM-dd}.");
                }
                if (esListaDeComision)
                {
                    throw new ValidationException("asignaciones", "Una comisión no puede tener dos horarios superpuestos.");
                }
                throw new ConflictException("La comisión ya tiene otro horario que se superpone ese día.");
            }
        }
    }

    /// <summary>Toma el bloqueo de cada espacio en orden de id y devuelve su estado ya bloqueado.</summary>
    private async Task<Dictionary<int, Espacio>> BloquearEspaciosAsync(IEnumerable<int> espacioIds, CancellationToken ct)
    {
        var ids = espacioIds.Distinct().OrderBy(x => x).ToList();
        foreach (var espacioId in ids)
        {
            await _context.AcquireAdvisoryXactLockAsync(espacioId, ct);
        }

        return await _context.Espacios.AsNoTracking().Where(e => ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);
    }

    private async Task<Dictionary<int, Espacio>> BloquearYValidarCambiosAsync(
        Comision comision, PeriodoLectivo periodo, IReadOnlyList<CambioDeAsignacion> cambios, CancellationToken ct)
    {
        var espacios = await BloquearEspaciosAsync(
            cambios.SelectMany(c => new[] { c.Actual?.EspacioId, c.Nuevo?.EspacioId }).Where(x => x != null).Select(x => x!.Value),
            ct);

        // Primero los permisos de todo el pedido: sobre el aula actual y sobre la nueva.
        foreach (var cambio in cambios)
        {
            if (cambio.Actual != null)
            {
                await ValidarPuedeUsarAulaAsync(espacios[cambio.Actual.EspacioId], ct);
            }
            if (cambio.Nuevo != null)
            {
                if (!espacios.TryGetValue(cambio.Nuevo.EspacioId, out var destino) || destino.FechaBaja != null)
                {
                    if (cambio.Recupera && destino != null)
                    {
                        throw new ConflictException(
                            $"No se puede anular la reubicación porque el aula anterior {destino.Codigo} está dada de baja.");
                    }
                    throw new NotFoundException("Espacio", cambio.Nuevo.EspacioId);
                }
                await ValidarPuedeUsarAulaAsync(destino, ct);
            }
        }

        var propias = comision.Asignaciones.Select(a => a.Id).ToList();
        var ahora = _reloj.AhoraUtc();
        foreach (var cambio in cambios.Where(c => c.Nuevo != null))
        {
            var nuevo = cambio.Nuevo!;
            var espacio = espacios[nuevo.EspacioId];
            if (espacio.Estado != EstadoEspacio.Disponible)
            {
                throw new ConflictException(cambio.Recupera
                    ? $"No se puede anular la reubicación porque el aula anterior {espacio.Codigo} no está disponible."
                    : "No se puede asignar un espacio que no está disponible.");
            }

            // La capacidad se exige al asignar o cambiar de aula. Corregir el horario no la revalida, y anular
            // una reubicación tampoco: vuelve a lo que había, y si no alcanza la comisión queda marcada.
            var aulaPrevia = cambio.Reemplazada?.EspacioId ?? cambio.Actual?.EspacioId;
            var requerida = CursantesDeComision.CapacidadRequerida(comision, FechasFacultad.DiaLocal(ahora));
            if (aulaPrevia != nuevo.EspacioId && espacio.CapacidadMaxima < requerida)
            {
                throw new ConflictException(
                    $"El aula {espacio.Codigo} tiene capacidad para {espacio.CapacidadMaxima} personas y la comisión requiere {requerida}.");
            }

            // Los cruces se buscan solo en las fechas que el cambio pasa a ocupar.
            var clase = ClaseEn(periodo, nuevo, cambio.Tramo);
            if (cambio.Tipo == TipoDeCambio.Restauracion && cambio.RecuperaDesde > clase.Desde)
            {
                clase = clase with { Desde = cambio.RecuperaDesde.Value };
            }
            var cruce = await OcupacionAcademica.BuscarCruceAsync(_context, espacio.Id, clase, propias, ahora, ct);
            if (cruce != null)
            {
                throw new ConflictException(cambio.Recupera ? $"No se puede anular la reubicación. {cruce}" : cruce);
            }
        }

        return espacios;
    }

    /// <summary>
    /// Persiste un plan ya validado y audita quién asignó, cambió, reubicó o quitó cada aula. Se guarda en tres
    /// pasos porque dos filas no pueden figurar, ni por un instante, como reemplazo de la misma asignación.
    /// </summary>
    private async Task AplicarCambiosAsync(
        int comisionId, PeriodoLectivo periodo, PlanDeAsignaciones plan,
        IReadOnlyDictionary<int, Espacio> espacios, CancellationToken ct)
    {
        string Describir(AsignacionEspacio a) => DescribirAsignacion(espacios[a.EspacioId], HorarioDe(a));
        var anteriores = plan.Cambios.Where(c => c.Actual != null).ToDictionary(c => c.Actual!.Id, c => Describir(c.Actual!));
        var reemplazadas = plan.Cambios.Where(c => c.Reemplazada != null)
            .ToDictionary(c => c.Reemplazada!.Id, c => Describir(c.Reemplazada!));

        // 1. Liberar los enlaces que van a cambiar y borrar las filas quitadas.
        foreach (var (fila, _) in plan.Enlaces)
        {
            fila.ReemplazaAsignacionId = null;
        }
        _context.AsignacionesEspacio.RemoveRange(plan.Cambios.Where(c => c.Tipo == TipoDeCambio.Baja).Select(c => c.Fila));
        await _context.SaveChangesAsync(ct);

        // 2. Aplicar horarios y vigencias.
        foreach (var cambio in plan.Cambios.Where(c => c.Tipo != TipoDeCambio.Baja))
        {
            var fila = cambio.Fila;
            if (cambio.Nuevo != null)
            {
                fila.EspacioId = cambio.Nuevo.EspacioId;
                fila.DiaSemana = cambio.Nuevo.DiaSemana;
                fila.HoraInicio = cambio.Nuevo.HoraInicio;
                fila.HoraFin = cambio.Nuevo.HoraFin;
            }
            fila.VigenteDesde = cambio.Tramo.Desde;
            fila.VigenteHasta = cambio.Tramo.Hasta;
            if (cambio.Actual == null)
            {
                fila.ComisionId = comisionId;
                fila.ReemplazaAsignacionId = cambio.Reemplazada?.Id;
                _context.AsignacionesEspacio.Add(fila);
            }
        }
        await _context.SaveChangesAsync(ct);

        // 3. Rearmar la cadena de reemplazos.
        foreach (var (fila, predecesora) in plan.Enlaces)
        {
            fila.ReemplazaAsignacionId = predecesora.Id;
        }

        foreach (var cambio in plan.Cambios)
        {
            var fila = cambio.Fila;
            switch (cambio.Tipo)
            {
                case TipoDeCambio.Alta:
                    AuditarAsignacion("AsignarEspacioComision", comisionId, fila.Id, $"asignada: {Describir(fila)}");
                    break;
                case TipoDeCambio.Correccion when anteriores[fila.Id] != Describir(fila):
                    AuditarAsignacion("ReasignarEspacioComision", comisionId, fila.Id,
                        $"antes: {anteriores[fila.Id]}; ahora: {Describir(fila)}");
                    break;
                case TipoDeCambio.Reubicacion:
                    var vieja = cambio.Reemplazada!.Id;
                    AuditarAsignacion("ReubicarEspacioComision", comisionId, fila.Id,
                        $"reubica desde {cambio.Tramo.Desde:yyyy-MM-dd} la asignación #{vieja}: antes: {reemplazadas[vieja]}; ahora: {Describir(fila)}");
                    break;
                case TipoDeCambio.Baja when plan.Anuladas.TryGetValue(fila.Id, out var vuelve):
                    AuditarAsignacion("AnularReubicacionComision", comisionId, fila.Id,
                        $"anulada la reubicación desde {cambio.Tramo.Desde:yyyy-MM-dd}: se quita {anteriores[fila.Id]}; " +
                        $"la asignación #{vuelve.Id} vuelve a regir hasta {vuelve.VigenciaEfectiva(periodo).Hasta:yyyy-MM-dd}");
                    break;
                case TipoDeCambio.Baja:
                    AuditarAsignacion("QuitarEspacioComision", comisionId, fila.Id, $"quitada: {anteriores[fila.Id]}");
                    break;
            }
        }
        await _context.SaveChangesAsync(ct);
    }
}
