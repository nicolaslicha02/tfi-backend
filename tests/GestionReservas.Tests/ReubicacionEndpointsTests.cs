using System.Net;
using GestionReservas.Application.Common.Helpers;
using GestionReservas.Application.Features.Calendario.DTOs;
using GestionReservas.Application.Features.Comisiones.DTOs;
using GestionReservas.Application.Features.Espacios.DTOs;
using GestionReservas.Application.Features.Reservas.DTOs;
using GestionReservas.Domain.Entities;
using GestionReservas.Domain.Enums;
using GestionReservas.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace GestionReservas.Tests;

/// <summary>Reubicación con vigencia, anulación, corrección y efecto de la vigencia en el resto del sistema.</summary>
public class ReubicacionEndpointsTests : AcademicoTestBase
{
    public ReubicacionEndpointsTests(CustomWebApplicationFactory factory) : base(factory)
    {
    }

    /// <summary>
    /// Comisión del 1er cuatrimestre (1/3 al 9/7) los lunes de 18 a 21 en el aula vieja.
    /// El corte es un lunes de mediados de mayo.
    /// </summary>
    private sealed record Caso(CicloDePrueba Ciclo, Espacio Vieja, Espacio Nueva, ComisionListadoDto Comision)
    {
        public int Id => Comision.Id;
        public int Original => Comision.Asignaciones[0].Id;
        public DateOnly Corte => Ciclo.Fecha(5, 15);
        public DateOnly Semana(int semanas) => Corte.AddDays(7 * semanas);
        public DateOnly FinDelPeriodo => new(Ciclo.Anio, 7, 9);

        /// <summary>Reloj al mediodía de la facultad en un día relativo al corte.</summary>
        public DateTimeOffset Mediodia(int dias = 0) => A(Corte.AddDays(dias), 15);

        /// <summary>Reloj a las 19:00 de la facultad: la clase de las 18:00 ya empezó.</summary>
        public DateTimeOffset Tarde(int dias = 0) => A(Corte.AddDays(dias), 22);

        private static DateTimeOffset A(DateOnly dia, int horaUtc) => new(dia.Year, dia.Month, dia.Day, horaUtc, 0, 0, TimeSpan.Zero);
    }

    private async Task<Caso> PrepararAsync(int inscriptos = 30, int capacidad = 100)
    {
        var ciclo = await CrearCicloAsync();
        var vieja = await CrearAulaAsync(capacidad: capacidad);
        var nueva = await CrearAulaAsync(capacidad: capacidad);
        var comision = await CrearComisionAsync(CuerpoDeComision(ciclo, (await CrearMateriaAsync()).Id,
            inscriptos: inscriptos, asignaciones: new[] { Horario(vieja.Id) }));
        return new Caso(ciclo, vieja, nueva, comision);
    }

    private static string UrlDeAsignacion(int comisionId, int asignacionId) =>
        $"/api/comisiones/{comisionId}/asignaciones/{asignacionId}";

    private async Task<HttpResponseMessage> PedirReubicacionAsync(
        Caso caso, int asignacionId, DateOnly desde, int espacioId, string? dia = null, string? inicio = null,
        string? fin = null, string? token = null, HttpClient? cliente = null) =>
        await EnviarAsync(token ?? await SecretariaAsync(), HttpMethod.Post,
            $"{UrlDeAsignacion(caso.Id, asignacionId)}/reubicaciones",
            new { vigenteDesde = desde, espacioId, diaSemana = dia, horaInicio = inicio, horaFin = fin }, cliente);

    private async Task<ReubicacionDto> ReubicarAsync(
        Caso caso, int asignacionId, DateOnly desde, int espacioId, string? dia = null, string? inicio = null,
        string? fin = null, HttpClient? cliente = null) =>
        await LeerAsync<ReubicacionDto>(
            await PedirReubicacionAsync(caso, asignacionId, desde, espacioId, dia, inicio, fin, cliente: cliente),
            HttpStatusCode.Created);

    private async Task<HttpResponseMessage> QuitarAsync(Caso caso, int asignacionId, HttpClient? cliente = null, string? token = null) =>
        await EnviarAsync(token ?? await AdminAsync(), HttpMethod.Delete, UrlDeAsignacion(caso.Id, asignacionId), cliente: cliente);

    private async Task<ComisionListadoDto> ListadoAsync(Caso caso, HttpClient? cliente = null) =>
        (await LeerAsync<List<ComisionListadoDto>>(await EnviarAsync(await AdminAsync(), HttpMethod.Get,
            $"/api/comisiones?departamentoId={DeptoSistemas}", cliente: cliente)))
        .Single(c => c.Id == caso.Id);

    /// <summary>Filas guardadas, ordenadas por inicio de vigencia.</summary>
    private Task<List<AsignacionEspacio>> FilasAsync(Caso caso) => ConDbAsync(db => db.AsignacionesEspacio.AsNoTracking()
        .Where(a => a.ComisionId == caso.Id)
        .OrderBy(a => a.VigenteDesde != null).ThenBy(a => a.VigenteDesde).ThenBy(a => a.Id)
        .ToListAsync());

    private static (int, DateOnly?, DateOnly?, int?) Resumen(AsignacionEspacio a) =>
        (a.EspacioId, a.VigenteDesde, a.VigenteHasta, a.ReemplazaAsignacionId);

    private async Task AssertSinCambiosAsync(Caso caso) =>
        Assert.Equal((caso.Vieja.Id, (DateOnly?)null, (DateOnly?)null, (int?)null), Resumen(Assert.Single(await FilasAsync(caso))));

    private async Task ActivarAsync(Caso caso) => await LeerAsync<object>(
        await EnviarAsync(await AdminAsync(), HttpMethod.Post, $"/api/ciclos-lectivos/{caso.Ciclo.Id}/activar"));

    private async Task<HttpStatusCode> ReservarAsync(int espacioId, DateOnly fecha) =>
        (await EnviarAsync(await AdminAsync(), HttpMethod.Post, "/api/reservas", CuerpoDeReserva(espacioId, fecha))).StatusCode;

    private async Task<HttpStatusCode> BloquearAsync(int espacioId, DateOnly fecha) =>
        (await EnviarAsync(await AdminAsync(), HttpMethod.Post, "/api/bloqueos", CuerpoDeBloqueo(espacioId, fecha))).StatusCode;

    private async Task<bool> EstaDisponibleAsync(int espacioId, DateOnly fecha) => (await LeerAsync<List<EspacioListadoDto>>(
            await EnviarAsync(await AdminAsync(), HttpMethod.Get,
                $"/api/espacios/disponibles?fecha={fecha:yyyy-MM-dd}&horaInicio=19:00&horaFin=20:00")))
        .Any(e => e.Id == espacioId);

    private async Task<List<HistorialAsignacionDto>> HistorialDeAsignacionesAsync(Caso caso) =>
        await LeerAsync<List<HistorialAsignacionDto>>(await EnviarAsync(await SecretariaAsync(), HttpMethod.Get,
            $"/api/comisiones/{caso.Id}/historial-asignaciones"));

    private object CuerpoDeEdicion(Caso caso, object[]? asignaciones, int? periodoId = null, string? codigo = null) =>
        CuerpoDeComision(caso.Ciclo, caso.Comision.MateriaId, periodoId, codigo ?? caso.Comision.Codigo,
            asignaciones: asignaciones);

    private async Task<HttpResponseMessage> EditarAsync(Caso caso, object cuerpo, HttpClient? cliente = null) =>
        await EnviarAsync(await AdminAsync(), HttpMethod.Put, $"/api/comisiones/{caso.Id}", cuerpo, cliente);

    // ---------------- Reubicar ----------------

    [Fact]
    public async Task Reubicar_ConservaLaAnterior_YElCalendarioCambiaDesdeElCorte()
    {
        var caso = await PrepararAsync();
        await ActivarAsync(caso);

        var resultado = await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id);

        Assert.Equal((caso.Original, caso.Vieja.Id, caso.Corte.AddDays(-1), (int?)null),
            (resultado.Anterior.Id, resultado.Anterior.EspacioId, resultado.Anterior.VigenteHasta, resultado.Anterior.ReemplazaAsignacionId));
        Assert.Equal((caso.Nueva.Id, caso.Corte, caso.FinDelPeriodo, (int?)caso.Original),
            (resultado.Nueva.EspacioId, resultado.Nueva.VigenteDesde, resultado.Nueva.VigenteHasta, resultado.Nueva.ReemplazaAsignacionId));
        Assert.Equal((DayOfWeek.Monday, TimeSpan.FromHours(18)), (resultado.Nueva.DiaSemana, resultado.Nueva.HoraInicio));

        async Task<(int EnVieja, int EnNueva)> Calendario(int semana) => (
            (await CursadasDelDiaAsync(caso.Vieja.Id, caso.Semana(semana))).Count,
            (await CursadasDelDiaAsync(caso.Nueva.Id, caso.Semana(semana))).Count);
        Assert.Equal((1, 0), await Calendario(-1));
        Assert.Equal((0, 1), await Calendario(0));
        Assert.Equal((0, 1), await Calendario(1));

        // Una vista de varios días que cruza el corte: cada fecha aparece una sola vez, en el aula que corresponde.
        var desde = Uri.EscapeDataString(DateTimeZoneHelper.ToUtc(caso.Semana(-2), new TimeOnly(0, 0)).ToString("O"));
        var hasta = Uri.EscapeDataString(DateTimeZoneHelper.ToUtc(caso.Semana(2), new TimeOnly(23, 59)).ToString("O"));
        var eventos = await LeerAsync<List<EventoCalendarioDto>>(await EnviarAsync(await AdminAsync(), HttpMethod.Get,
            $"/api/calendario?desde={desde}&hasta={hasta}&departamentoId={DeptoSistemas}"));
        IEnumerable<DateOnly> Dias(int espacioId) => eventos
            .Where(x => x.Tipo == "Cursada" && x.EspacioId == espacioId)
            .Select(x => DateOnly.FromDateTime(DateTimeZoneHelper.ToFacultadLocal(x.Inicio)));
        Assert.Equal(new[] { caso.Semana(-2), caso.Semana(-1) }, Dias(caso.Vieja.Id));
        Assert.Equal(new[] { caso.Semana(0), caso.Semana(1), caso.Semana(2) }, Dias(caso.Nueva.Id));
    }

    [Fact]
    public async Task ElListado_DistingueProgramadasActualesYAnteriores_SegunElDia()
    {
        var caso = await PrepararAsync();
        var resultado = await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id);
        var nueva = resultado.Nueva.Id;

        static IEnumerable<(int, EstadoVigencia)> Estados(IEnumerable<AsignacionComisionDto> filas) =>
            filas.Select(a => (a.Id, a.EstadoVigencia));

        var antesDelInicio = await ListadoAsync(caso);
        Assert.Equal(new[] { (caso.Original, EstadoVigencia.Programada), (nueva, EstadoVigencia.Programada) },
            Estados(antesDelInicio.Asignaciones));
        Assert.Empty(antesDelInicio.AsignacionesAnteriores);

        using var abril = ClienteConReloj(caso.Mediodia(-30));
        var enCurso = await ListadoAsync(caso, abril);
        Assert.Equal(new[] { (caso.Original, EstadoVigencia.Actual), (nueva, EstadoVigencia.Programada) },
            Estados(enCurso.Asignaciones));

        using var desdeElCorte = ClienteConReloj(caso.Mediodia());
        var cambiada = await ListadoAsync(caso, desdeElCorte);
        Assert.Equal(new[] { (nueva, EstadoVigencia.Actual) }, Estados(cambiada.Asignaciones));
        Assert.Equal(new[] { (caso.Original, EstadoVigencia.Anterior) }, Estados(cambiada.AsignacionesAnteriores));

        // Al terminar el período, la última sigue en la lista principal para que no parezca sin aula.
        using var terminado = ClienteConReloj(caso.Mediodia(100));
        var finalizada = await ListadoAsync(caso, terminado);
        Assert.Equal(new[] { (nueva, EstadoVigencia.Anterior) }, Estados(finalizada.Asignaciones));
        Assert.Equal("Asignada", finalizada.EstadoAsignacion);
        Assert.Single(finalizada.AsignacionesAnteriores);
    }

    [Fact]
    public async Task ElAulaAnteriorSeLiberaSoloDesdeElCorte_EnReservasBloqueosDisponibilidadYConflictos()
    {
        var caso = await PrepararAsync();
        Assert.Equal(HttpStatusCode.Conflict, await ReservarAsync(caso.Vieja.Id, caso.Corte));

        await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id);

        Assert.Equal(HttpStatusCode.Conflict, await ReservarAsync(caso.Vieja.Id, caso.Semana(-1)));
        Assert.Equal(HttpStatusCode.Created, await ReservarAsync(caso.Vieja.Id, caso.Corte));
        Assert.Equal(HttpStatusCode.Created, await ReservarAsync(caso.Nueva.Id, caso.Semana(-1)));
        Assert.Equal(HttpStatusCode.Conflict, await ReservarAsync(caso.Nueva.Id, caso.Corte));

        Assert.Equal(HttpStatusCode.Conflict, await BloquearAsync(caso.Vieja.Id, caso.Semana(-2)));
        Assert.Equal(HttpStatusCode.Created, await BloquearAsync(caso.Vieja.Id, caso.Semana(1)));
        Assert.Equal(HttpStatusCode.Created, await BloquearAsync(caso.Nueva.Id, caso.Semana(-2)));
        Assert.Equal(HttpStatusCode.Conflict, await BloquearAsync(caso.Nueva.Id, caso.Semana(2)));

        Assert.False(await EstaDisponibleAsync(caso.Vieja.Id, caso.Semana(-3)));
        Assert.True(await EstaDisponibleAsync(caso.Vieja.Id, caso.Semana(3)));
        Assert.True(await EstaDisponibleAsync(caso.Nueva.Id, caso.Semana(-3)));
        Assert.False(await EstaDisponibleAsync(caso.Nueva.Id, caso.Semana(3)));

        // Reservas cargadas directo sobre cada aula: solo chocan donde la cursada rige.
        var casos = new List<(Reserva Reserva, bool Choca)>
        {
            (await InsertarReservaAsync(caso.Vieja.Id, caso.Semana(-4)), true),
            (await InsertarReservaAsync(caso.Vieja.Id, caso.Semana(4)), false),
            (await InsertarReservaAsync(caso.Nueva.Id, caso.Semana(-4)), false),
            (await InsertarReservaAsync(caso.Nueva.Id, caso.Semana(4)), true)
        };
        var conflictos = await LeerAsync<List<ConflictoReservaDto>>(await EnviarAsync(await AdminAsync(), HttpMethod.Get,
            $"/api/reservas/conflictos?desde={caso.Semana(-5):yyyy-MM-dd}&hasta={caso.Semana(5):yyyy-MM-dd}"));
        Assert.All(casos, c => Assert.Equal(c.Choca,
            conflictos.Any(x => x.ReservaId == c.Reserva.Id && x.Tipo == "Cursada")));
    }

    [Fact]
    public async Task LosCrucesSeValidanSoloDesdeElCorte()
    {
        var caso = await PrepararAsync();
        // En el destino hay eventos anteriores al corte: no impiden la reubicación.
        await InsertarReservaAsync(caso.Nueva.Id, caso.Semana(-1));
        Assert.Equal(HttpStatusCode.Created, await BloquearAsync(caso.Nueva.Id, caso.Semana(-2)));

        var conReserva = await CrearAulaAsync();
        await InsertarReservaAsync(conReserva.Id, caso.Semana(3));
        var conComision = await CrearAulaAsync();
        await CrearComisionAsync(CuerpoDeComision(caso.Ciclo, (await CrearMateriaAsync()).Id,
            asignaciones: new[] { Horario(conComision.Id) }));

        foreach (var (aula, motivo) in new[] { (conReserva, "reserva o bloqueo"), (conComision, "ya tiene una comisión") })
        {
            var detalle = await ProblemaAsync(
                await PedirReubicacionAsync(caso, caso.Original, caso.Corte, aula.Id), HttpStatusCode.Conflict);
            Assert.Contains(motivo, detalle);
        }
        await AssertSinCambiosAsync(caso);

        await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id);
    }

    [Fact]
    public async Task Reubicar_DatosOFechasNoValidas_SeRechazanConDetalle_SinCambios()
    {
        var caso = await PrepararAsync();
        var secretaria = await SecretariaAsync();
        var url = $"{UrlDeAsignacion(caso.Id, caso.Original)}/reubicaciones";
        var destino = caso.Nueva.Id;
        var inicio = new DateOnly(caso.Ciclo.Anio, 3, 1);

        var invalidos = new object[]
        {
            new { espacioId = destino },
            new { vigenteDesde = caso.Corte },
            new { vigenteDesde = caso.Corte, espacioId = (int?)null },
            new { vigenteDesde = caso.Corte, espacioId = 0 },
            new { vigenteDesde = caso.Corte, espacioId = caso.Vieja.Id },
            new { vigenteDesde = caso.Corte, espacioId = destino, diaSemana = "Funday" },
            new { vigenteDesde = caso.Corte, espacioId = destino, diaSemana = 9 },
            new { vigenteDesde = caso.Corte, espacioId = destino, horaFin = "1.00:00:00" },
            new { vigenteDesde = caso.Corte, espacioId = destino, horaFin = "17:00:00" },
            "{\"vigenteDesde\":\"2027-02-30\",\"espacioId\":1}",
            "{\"vigenteDesde\":\"mañana\"}",
            "{}",
            ""
        };
        foreach (var cuerpo in invalidos)
        {
            await ProblemaAsync(await EnviarAsync(secretaria, HttpMethod.Post, url, cuerpo), HttpStatusCode.BadRequest);
        }

        using var abril = ClienteConReloj(caso.Mediodia(-30));
        var pasada = await ProblemaAsync(await PedirReubicacionAsync(
            caso, caso.Original, caso.Corte.AddDays(-31), destino, cliente: abril), HttpStatusCode.BadRequest);
        Assert.Contains("anterior a hoy", pasada);

        foreach (var (fecha, texto) in new[]
        {
            (inicio, "usá la corrección"),
            (inicio.AddDays(-1), "usá la corrección"),
            (caso.FinDelPeriodo.AddDays(1), "rige hasta"),
            (DateOnly.MaxValue, "rige hasta")
        })
        {
            Assert.Contains(texto, await ProblemaAsync(
                await PedirReubicacionAsync(caso, caso.Original, fecha, destino), HttpStatusCode.Conflict));
        }

        // Entre el 7/7 y el 9/7 no cae el día de la semana del 6/7.
        var sinClase = new DateOnly(caso.Ciclo.Anio, 7, 7);
        var dia = sinClase.AddDays(-1).DayOfWeek.ToString();
        Assert.Contains("No hay ninguna clase", await ProblemaAsync(
            await PedirReubicacionAsync(caso, caso.Original, sinClase, destino, dia), HttpStatusCode.Conflict));

        await ProblemaAsync(await PedirReubicacionAsync(caso, caso.Original, caso.Corte, 999999), HttpStatusCode.NotFound);
        await ProblemaAsync(await PedirReubicacionAsync(caso, 999999, caso.Corte, destino), HttpStatusCode.NotFound);
        await ProblemaAsync(await EnviarAsync(secretaria, HttpMethod.Post,
            $"/api/comisiones/999999/asignaciones/1/reubicaciones", new { vigenteDesde = caso.Corte, espacioId = destino }),
            HttpStatusCode.NotFound);

        await ConDbAsync(db => db.Espacios.Where(e => e.Id == destino)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Estado, EstadoEspacio.FueraDeServicio)));
        Assert.Contains("no está disponible", await ProblemaAsync(
            await PedirReubicacionAsync(caso, caso.Original, caso.Corte, destino), HttpStatusCode.Conflict));

        await AssertSinCambiosAsync(caso);
    }

    [Fact]
    public async Task ReubicarDesdeHoy_SoloSiNoEmpezoNingunaDeLasClasesDeHoy()
    {
        var caso = await PrepararAsync();
        using var tarde = ClienteConReloj(caso.Tarde());
        using var mediodia = ClienteConReloj(caso.Mediodia());

        Assert.Contains("ya empezó", await ProblemaAsync(await PedirReubicacionAsync(
            caso, caso.Original, caso.Corte, caso.Nueva.Id, cliente: tarde), HttpStatusCode.Conflict));
        // La clase vieja todavía no empezó, pero el horario nuevo de hoy ya pasó.
        Assert.Contains("ya empezó", await ProblemaAsync(await PedirReubicacionAsync(caso, caso.Original, caso.Corte,
            caso.Nueva.Id, inicio: "08:00:00", fin: "10:00:00", cliente: mediodia), HttpStatusCode.Conflict));
        await AssertSinCambiosAsync(caso);

        var resultado = await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id, cliente: mediodia);

        Assert.Equal((EstadoVigencia.Anterior, EstadoVigencia.Actual),
            (resultado.Anterior.EstadoVigencia, resultado.Nueva.EstadoVigencia));
    }

    [Fact]
    public async Task Reubicar_ValidaCapacidadConLosCursantesActuales_OLosInscriptos()
    {
        var caso = await PrepararAsync(inscriptos: 90);
        var chica = await CrearAulaAsync(capacidad: 45);

        Assert.Contains("requiere 90", await ProblemaAsync(
            await PedirReubicacionAsync(caso, caso.Original, caso.Corte, chica.Id), HttpStatusCode.Conflict));

        var cargas = $"/api/comisiones/{caso.Id}/cursantes";
        var admin = await AdminAsync();
        Assert.Equal(HttpStatusCode.Created, (await EnviarAsync(admin, HttpMethod.Post, cargas,
            new { cantidad = 40, fechaDato = new DateOnly(2026, 1, 5) })).StatusCode);
        var resultado = await ReubicarAsync(caso, caso.Original, caso.Corte, chica.Id);
        Assert.False(resultado.Nueva.CapacidadExcedida);

        // Excedida por una carga posterior: cambiar solo el día en la misma aula sigue permitido.
        Assert.Equal(HttpStatusCode.Created, (await EnviarAsync(admin, HttpMethod.Post, cargas,
            new { cantidad = 70, fechaDato = new DateOnly(2026, 1, 6) })).StatusCode);
        var mismaAula = await ReubicarAsync(caso, resultado.Nueva.Id, caso.Semana(2), chica.Id, "Tuesday");
        Assert.True(mismaAula.Nueva.CapacidadExcedida);
        Assert.True((await ListadoAsync(caso)).CapacidadExcedida);
    }

    // ---------------- Cadenas y anulación ----------------

    [Fact]
    public async Task ReubicacionesEncadenadas_SeAnulanDeAUna_YCadaAnteriorRecuperaSuVigencia()
    {
        var caso = await PrepararAsync();
        var tercera = await CrearAulaAsync();
        var b = (await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id)).Nueva.Id;
        var c = (await ReubicarAsync(caso, b, caso.Semana(3), tercera.Id)).Nueva.Id;

        Assert.Equal(new (int, DateOnly?, DateOnly?, int?)[]
        {
            (caso.Vieja.Id, null, caso.Corte.AddDays(-1), null),
            (caso.Nueva.Id, caso.Corte, caso.Semana(3).AddDays(-1), caso.Original),
            (tercera.Id, caso.Semana(3), null, b)
        }, (await FilasAsync(caso)).Select(Resumen));

        Assert.Equal(HttpStatusCode.NoContent, (await QuitarAsync(caso, c)).StatusCode);
        Assert.Equal(new (int, DateOnly?, DateOnly?, int?)[]
        {
            (caso.Vieja.Id, null, caso.Corte.AddDays(-1), null),
            (caso.Nueva.Id, caso.Corte, null, caso.Original)
        }, (await FilasAsync(caso)).Select(Resumen));

        Assert.Equal(HttpStatusCode.NoContent, (await QuitarAsync(caso, b)).StatusCode);
        await AssertSinCambiosAsync(caso);
    }

    [Fact]
    public async Task ReubicarEnElMedioDeLaCadena_YAnularElEslabonIntermedio_MantieneLosEnlaces()
    {
        var caso = await PrepararAsync();
        var intermedia = await CrearAulaAsync();
        var posterior = (await ReubicarAsync(caso, caso.Original, caso.Semana(3), caso.Nueva.Id)).Nueva.Id;

        var medio = (await ReubicarAsync(caso, caso.Original, caso.Corte, intermedia.Id)).Nueva;

        Assert.Equal((caso.Corte, caso.Semana(3).AddDays(-1)), (medio.VigenteDesde, medio.VigenteHasta));
        Assert.Equal(new (int, DateOnly?, DateOnly?, int?)[]
        {
            (caso.Vieja.Id, null, caso.Corte.AddDays(-1), null),
            (intermedia.Id, caso.Corte, caso.Semana(3).AddDays(-1), caso.Original),
            (caso.Nueva.Id, caso.Semana(3), null, medio.Id)
        }, (await FilasAsync(caso)).Select(Resumen));

        Assert.Equal(HttpStatusCode.NoContent, (await QuitarAsync(caso, medio.Id)).StatusCode);

        Assert.Equal(new (int, DateOnly?, DateOnly?, int?)[]
        {
            (caso.Vieja.Id, null, caso.Semana(3).AddDays(-1), null),
            (caso.Nueva.Id, caso.Semana(3), null, caso.Original)
        }, (await FilasAsync(caso)).Select(Resumen));
        Assert.Equal(posterior, (await FilasAsync(caso))[1].Id);
    }

    [Fact]
    public async Task Anular_ValidaLosCrucesSoloEnLoQueSeRecupera()
    {
        var caso = await PrepararAsync();
        var nueva = (await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id)).Nueva.Id;
        // Un dato antiguo incoherente en el tramo que nunca se dejó de ocupar no debe impedir anular.
        await InsertarReservaAsync(caso.Vieja.Id, caso.Semana(-1));
        Assert.Equal(HttpStatusCode.Created, await ReservarAsync(caso.Vieja.Id, caso.Semana(1)));

        var detalle = await ProblemaAsync(await QuitarAsync(caso, nueva), HttpStatusCode.Conflict);

        Assert.Contains("reserva o bloqueo", detalle);
        Assert.Equal(2, (await FilasAsync(caso)).Count);
        await ConDbAsync(db => db.Reservas.Where(r => r.EspacioId == caso.Vieja.Id &&
            r.FechaHoraInicio > DateTime.SpecifyKind(caso.Corte.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc)).ExecuteDeleteAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await QuitarAsync(caso, nueva)).StatusCode);
        await AssertSinCambiosAsync(caso);
    }

    [Theory]
    [InlineData(EstadoEspacio.Disponible, true, "dada de baja")]
    [InlineData(EstadoEspacio.FueraDeServicio, false, "no está disponible")]
    public async Task Anular_SeRechazaSiElAulaAnteriorYaNoSePuedeUsar(EstadoEspacio estado, bool deBaja, string texto)
    {
        var caso = await PrepararAsync();
        var nueva = (await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id)).Nueva.Id;
        await ConDbAsync(db => db.Espacios.Where(e => e.Id == caso.Vieja.Id).ExecuteUpdateAsync(s => s
            .SetProperty(e => e.Estado, estado)
            .SetProperty(e => e.FechaBaja, deBaja ? DateTime.UtcNow : (DateTime?)null)));

        var detalle = await ProblemaAsync(await QuitarAsync(caso, nueva), HttpStatusCode.Conflict);

        Assert.Contains("No se puede anular la reubicación", detalle);
        Assert.Contains(texto, detalle);
        Assert.Equal(2, (await FilasAsync(caso)).Count);
    }

    [Fact]
    public async Task Anular_SeRechazaSiElHorarioRecuperadoSePisaConOtroDeLaComision()
    {
        var caso = await PrepararAsync();
        var otra = await CrearAulaAsync();
        var miercoles = await LeerAsync<AsignacionComisionDto>(await EnviarAsync(await AdminAsync(), HttpMethod.Post,
            $"/api/comisiones/{caso.Id}/asignaciones", Horario(otra.Id, "Wednesday")), HttpStatusCode.Created);
        var alMartes = (await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id, "Tuesday")).Nueva.Id;
        // Más adelante, el miércoles pasa al lunes a la misma hora: es posible porque el lunes ya no se usa.
        await ReubicarAsync(caso, miercoles.Id, caso.Semana(3), otra.Id, "Monday");

        var detalle = await ProblemaAsync(await QuitarAsync(caso, alMartes), HttpStatusCode.Conflict);

        Assert.Contains("se superpone con otro de la comisión", detalle);
        Assert.Equal(4, (await FilasAsync(caso)).Count);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(0, true)]
    public async Task QuitarUnaReubicacionYaIniciada_EsUnaCorreccion_YNoRestaura(int diasDespuesDelCorte, bool aLaTarde)
    {
        var caso = await PrepararAsync();
        var nueva = (await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id)).Nueva.Id;
        using var reloj = ClienteConReloj(aLaTarde ? caso.Tarde(diasDespuesDelCorte) : caso.Mediodia(diasDespuesDelCorte));

        Assert.Equal(HttpStatusCode.NoContent, (await QuitarAsync(caso, nueva, reloj)).StatusCode);

        var fila = Assert.Single(await FilasAsync(caso));
        Assert.Equal((caso.Original, (DateOnly?)caso.Corte.AddDays(-1)), (fila.Id, fila.VigenteHasta));
        Assert.Equal("QuitarEspacioComision", (await HistorialDeAsignacionesAsync(caso))[^1].Accion);
    }

    [Fact]
    public async Task QuitarUnaReubicacionQueEmpiezaHoyAntesDeLaClase_LaAnula()
    {
        var caso = await PrepararAsync();
        var nueva = (await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id)).Nueva.Id;
        using var mediodia = ClienteConReloj(caso.Mediodia());

        Assert.Equal(HttpStatusCode.NoContent, (await QuitarAsync(caso, nueva, mediodia)).StatusCode);

        await AssertSinCambiosAsync(caso);
    }

    // ---------------- Corrección frente a reubicación ----------------

    [Fact]
    public async Task Correccion_ReescribeSoloElTramoDeEsaFila_SinCambiarSuVigencia()
    {
        var caso = await PrepararAsync();
        await ActivarAsync(caso);
        var tercera = await CrearAulaAsync();
        var cuarta = await CrearAulaAsync();
        var nueva = (await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id)).Nueva.Id;
        var admin = await AdminAsync();

        var corregida = await LeerAsync<AsignacionComisionDto>(await EnviarAsync(
            admin, HttpMethod.Put, UrlDeAsignacion(caso.Id, nueva), Horario(tercera.Id)));

        Assert.Equal((caso.Corte, caso.FinDelPeriodo, (int?)caso.Original),
            (corregida.VigenteDesde, corregida.VigenteHasta, corregida.ReemplazaAsignacionId));
        Assert.Single(await CursadasDelDiaAsync(tercera.Id, caso.Semana(1)));
        Assert.Empty(await CursadasDelDiaAsync(caso.Nueva.Id, caso.Semana(1)));
        Assert.Single(await CursadasDelDiaAsync(caso.Vieja.Id, caso.Semana(-1)));

        // Corregir la fila anterior sí cambia las fechas previas, y solo esas.
        await LeerAsync<AsignacionComisionDto>(await EnviarAsync(
            admin, HttpMethod.Put, UrlDeAsignacion(caso.Id, caso.Original), Horario(cuarta.Id)));
        Assert.Single(await CursadasDelDiaAsync(cuarta.Id, caso.Semana(-1)));
        Assert.Empty(await CursadasDelDiaAsync(cuarta.Id, caso.Semana(1)));
        Assert.Single(await CursadasDelDiaAsync(tercera.Id, caso.Semana(1)));
    }

    [Fact]
    public async Task ListaDelPutDeComision_NoTocaLasAnteriores()
    {
        var caso = await PrepararAsync();
        var nueva = (await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id)).Nueva.Id;
        using var despues = ClienteConReloj(caso.Mediodia(2));
        var soloLaVigente = CuerpoDeEdicion(caso, new[] { Horario(caso.Nueva.Id, id: nueva) });

        var respuesta = await LeerAsync<ComisionListadoDto>(await EditarAsync(caso, soloLaVigente, despues));
        Assert.Equal((nueva, caso.Original),
            (Assert.Single(respuesta.Asignaciones).Id, Assert.Single(respuesta.AsignacionesAnteriores).Id));

        var conLaAnterior = CuerpoDeEdicion(caso, new[]
        {
            Horario(caso.Vieja.Id, id: caso.Original), Horario(caso.Nueva.Id, id: nueva)
        });
        Assert.Contains("es anterior", await ProblemaAsync(await EditarAsync(caso, conLaAnterior, despues), HttpStatusCode.Conflict));

        // Vaciar la lista quita la vigente (ya iniciada: es una corrección) y conserva la anterior.
        var vacia = await LeerAsync<ComisionListadoDto>(
            await EditarAsync(caso, CuerpoDeEdicion(caso, Array.Empty<object>()), despues));
        Assert.Equal(("SinAsignar", caso.Original), (vacia.EstadoAsignacion, Assert.Single(vacia.AsignacionesAnteriores).Id));
    }

    [Fact]
    public async Task OmitirUnaReubicacionProgramadaEnElPutDeComision_LaAnulaIgualQueElDelete()
    {
        var caso = await PrepararAsync();
        await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id);

        var respuesta = await LeerAsync<ComisionListadoDto>(await EditarAsync(
            caso, CuerpoDeEdicion(caso, new[] { Horario(caso.Vieja.Id, id: caso.Original) })));

        var unica = Assert.Single(respuesta.Asignaciones);
        Assert.Equal((caso.Original, caso.FinDelPeriodo), (unica.Id, unica.VigenteHasta));
        await AssertSinCambiosAsync(caso);
        Assert.Equal("AnularReubicacionComision", (await HistorialDeAsignacionesAsync(caso))[^1].Accion);
    }

    [Fact]
    public async Task EnUnMismoPut_CorregirLaAnteriorYAnularLaProgramada_ValidaTodoElTramoRecuperado()
    {
        var caso = await PrepararAsync();
        await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id);
        var tercera = await CrearAulaAsync();
        var ocupada = await InsertarReservaAsync(tercera.Id, caso.Semana(2));
        var cuerpo = CuerpoDeEdicion(caso, new[] { Horario(tercera.Id, id: caso.Original) });

        // La corrección pasa a ocupar también las fechas que recupera: ahí hay una reserva.
        var detalle = await ProblemaAsync(await EditarAsync(caso, cuerpo), HttpStatusCode.Conflict);
        Assert.Contains("No se puede anular la reubicación", detalle);
        Assert.Equal(2, (await FilasAsync(caso)).Count);

        await ConDbAsync(db => db.Reservas.Where(r => r.Id == ocupada.Id).ExecuteDeleteAsync());
        var respuesta = await LeerAsync<ComisionListadoDto>(await EditarAsync(caso, cuerpo));

        var unica = Assert.Single(respuesta.Asignaciones);
        Assert.Equal((caso.Original, tercera.Id, caso.FinDelPeriodo), (unica.Id, unica.EspacioId, unica.VigenteHasta));
        Assert.Equal((tercera.Id, (DateOnly?)null, (DateOnly?)null, (int?)null),
            Resumen(Assert.Single(await FilasAsync(caso))));
        var acciones = (await HistorialDeAsignacionesAsync(caso)).Select(h => h.Accion).TakeLast(2);
        Assert.Equal(new[] { "AnularReubicacionComision", "ReasignarEspacioComision" }, acciones.OrderBy(x => x));
    }

    [Fact]
    public async Task LaSuperposicionPropiaConsideraLasFechas()
    {
        var caso = await PrepararAsync();
        await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id, "Tuesday");
        var otra = await CrearAulaAsync();
        var url = $"/api/comisiones/{caso.Id}/asignaciones";
        var admin = await AdminAsync();

        // El lunes a la misma hora se pisaría con el tramo anterior.
        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Post, url, Horario(otra.Id)), HttpStatusCode.Conflict);
        using var despues = ClienteConReloj(caso.Mediodia(2));
        Assert.Contains("asignación anterior", await ProblemaAsync(
            await EnviarAsync(admin, HttpMethod.Post, url, Horario(otra.Id), despues), HttpStatusCode.Conflict));
        Assert.Equal(HttpStatusCode.Created,
            (await EnviarAsync(admin, HttpMethod.Post, url, Horario(otra.Id, inicio: "08:00:00", fin: "10:00:00"))).StatusCode);
    }

    // ---------------- Períodos, espacios, permisos y eliminación ----------------

    [Fact]
    public async Task ConReubicaciones_NoSeCambiaElPeriodo_PeroSiOtrosDatos()
    {
        var caso = await PrepararAsync();
        await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id);

        Assert.Contains("tiene reubicaciones", await ProblemaAsync(
            await EditarAsync(caso, CuerpoDeEdicion(caso, null, caso.Ciclo.Segundo)), HttpStatusCode.Conflict));
        Assert.Equal(HttpStatusCode.OK,
            (await EditarAsync(caso, CuerpoDeEdicion(caso, null, codigo: $"K-{Sufijo()}"))).StatusCode);
        Assert.Equal(2, (await FilasAsync(caso)).Count);
    }

    [Fact]
    public async Task EditarFechasDelCiclo_NoPuedeDejarUnaReubicacionFueraDeSuPeriodo()
    {
        var caso = await PrepararAsync();
        await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id);
        var admin = await AdminAsync();
        async Task<HttpResponseMessage> Cambiar(DateOnly? inicio = null, DateOnly? fin = null) => await EnviarAsync(
            admin, HttpMethod.Put, $"/api/ciclos-lectivos/{caso.Ciclo.Id}",
            CuerpoDeCiclo(caso.Ciclo.Anio, finPrimero: fin, inicioPrimero: inicio));

        foreach (var respuesta in new[]
        {
            await Cambiar(fin: caso.Corte.AddDays(-1)),
            await Cambiar(inicio: caso.Corte)
        })
        {
            Assert.Contains("reubicación fuera de su período", await ProblemaAsync(respuesta, HttpStatusCode.Conflict));
        }

        Assert.Equal(HttpStatusCode.OK, (await Cambiar(fin: caso.Corte)).StatusCode);
        var tramos = (await ListadoAsync(caso)).Asignaciones.Select(a => (a.VigenteDesde, a.VigenteHasta));
        Assert.Contains((caso.Corte, caso.Corte), tramos);
    }

    [Fact]
    public async Task ProteccionDeEspacios_RespetaLaVigencia()
    {
        var caso = await PrepararAsync(inscriptos: 40);
        await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id);
        var admin = await AdminAsync();
        using var despues = ClienteConReloj(caso.Mediodia(2));

        // La vieja tiene clases pendientes antes del corte; la nueva, desde el corte.
        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Delete, $"/api/espacios/{caso.Vieja.Id}"), HttpStatusCode.Conflict);
        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Delete, $"/api/espacios/{caso.Nueva.Id}"), HttpStatusCode.Conflict);
        Assert.Contains("requieren 40", await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Put,
            $"/api/espacios/{caso.Nueva.Id}", CuerpoDeEspacio(caso.Nueva, 39)), HttpStatusCode.Conflict));

        Assert.Equal(HttpStatusCode.OK, (await EnviarAsync(admin, HttpMethod.Put,
            $"/api/espacios/{caso.Vieja.Id}", CuerpoDeEspacio(caso.Vieja, 10), despues)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await EnviarAsync(admin, HttpMethod.Delete, $"/api/espacios/{caso.Vieja.Id}", cliente: despues)).StatusCode);
        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Delete, $"/api/espacios/{caso.Nueva.Id}", cliente: despues),
            HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task SoloSecretariaYAdministradorReubican()
    {
        var caso = await PrepararAsync();
        foreach (var token in new[] { await ResponsableAsync(), await DocenteAsync() })
        {
            await ProblemaAsync(await PedirReubicacionAsync(
                caso, caso.Original, caso.Corte, caso.Nueva.Id, token: token), HttpStatusCode.Forbidden);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.PostAsync(
            $"{UrlDeAsignacion(caso.Id, caso.Original)}/reubicaciones", null)).StatusCode);
        await AssertSinCambiosAsync(caso);

        Assert.Equal(HttpStatusCode.Created, (await PedirReubicacionAsync(
            caso, caso.Original, caso.Corte, caso.Nueva.Id, token: await AdminAsync())).StatusCode);
    }

    [Fact]
    public async Task ElResponsablePuedeQuitarUnaReubicacion_SoloSiAmbasAulasSonDeSuDepartamento()
    {
        var responsable = await ResponsableAsync();
        var propio = await PrepararAsync();
        var enAulaPropia = (await ReubicarAsync(propio, propio.Original, propio.Corte, propio.Nueva.Id)).Nueva.Id;
        var trasladado = await PrepararAsync();
        var ajena = await CrearAulaAsync(DeptoBasicas);
        var enAulaAjena = (await ReubicarAsync(trasladado, trasladado.Original, trasladado.Corte, ajena.Id)).Nueva.Id;

        await ProblemaAsync(await QuitarAsync(trasladado, enAulaAjena, token: responsable), HttpStatusCode.Forbidden);
        // Tampoco puede anular si el aula que se recuperaría es de otro departamento.
        await ConDbAsync(db => db.Espacios.Where(e => e.Id == propio.Vieja.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.DepartamentoId, DeptoBasicas)));
        await ProblemaAsync(await QuitarAsync(propio, enAulaPropia, token: responsable), HttpStatusCode.Forbidden);
        await ConDbAsync(db => db.Espacios.Where(e => e.Id == propio.Vieja.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.DepartamentoId, DeptoSistemas)));

        Assert.Equal(HttpStatusCode.NoContent, (await QuitarAsync(propio, enAulaPropia, token: responsable)).StatusCode);
    }

    [Fact]
    public async Task Historial_RegistraQuienReubicoYQuienAnulo()
    {
        var caso = await PrepararAsync();
        var nueva = (await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id)).Nueva.Id;
        Assert.Equal(HttpStatusCode.NoContent, (await QuitarAsync(caso, nueva)).StatusCode);

        var historial = await HistorialDeAsignacionesAsync(caso);

        // La asignación original se cargó junto con la comisión.
        Assert.Equal(new[] { "AsignarEspacioComision", "ReubicarEspacioComision", "AnularReubicacionComision" },
            historial.Select(h => h.Accion));
        Assert.Equal(new[] { "SecretariaAcademica", "Administrador" }, historial.Skip(1).Select(h => h.Rol));
        Assert.Contains($"reubica desde {caso.Corte:yyyy-MM-dd} la asignación #{caso.Original}", historial[1].Detalle);
        Assert.Contains(caso.Vieja.Codigo, historial[1].Detalle);
        Assert.Contains(caso.Nueva.Codigo, historial[1].Detalle);
        Assert.Contains($"#{caso.Original} vuelve a regir hasta {caso.FinDelPeriodo:yyyy-MM-dd}", historial[2].Detalle);
    }

    [Fact]
    public async Task EliminarUnaComisionConReubicacionesAntesDelInicio_BorraTodaLaCadena()
    {
        var caso = await PrepararAsync();
        var tercera = await CrearAulaAsync();
        var b = (await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id)).Nueva.Id;
        await ReubicarAsync(caso, b, caso.Semana(3), tercera.Id);

        Assert.Equal(HttpStatusCode.NoContent,
            (await EnviarAsync(await AdminAsync(), HttpMethod.Delete, $"/api/comisiones/{caso.Id}")).StatusCode);

        Assert.Empty(await FilasAsync(caso));
    }

    [Fact]
    public async Task QuitarLaAsignacionOriginal_ConservaLaReubicacionSinEnlace()
    {
        var caso = await PrepararAsync();
        var nueva = (await ReubicarAsync(caso, caso.Original, caso.Corte, caso.Nueva.Id)).Nueva.Id;

        Assert.Equal(HttpStatusCode.NoContent, (await QuitarAsync(caso, caso.Original)).StatusCode);

        var fila = Assert.Single(await FilasAsync(caso));
        Assert.Equal((nueva, (DateOnly?)caso.Corte, (int?)null), (fila.Id, fila.VigenteDesde, fila.ReemplazaAsignacionId));
        Assert.Equal(HttpStatusCode.NoContent, (await QuitarAsync(caso, nueva)).StatusCode);
        Assert.Empty(await FilasAsync(caso));
    }
}
