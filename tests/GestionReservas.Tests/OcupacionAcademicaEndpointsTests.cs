using System.Net;
using GestionReservas.Application.Common.Helpers;
using GestionReservas.Application.Features.Calendario.DTOs;
using GestionReservas.Application.Features.Espacios.DTOs;
using GestionReservas.Application.Features.Reservas.DTOs;
using GestionReservas.Domain.Entities;
using GestionReservas.Domain.Enums;
using GestionReservas.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace GestionReservas.Tests;

/// <summary>Cómo la carga académica afecta a reservas, bloqueos, disponibilidad, calendario y espacios.</summary>
public class OcupacionAcademicaEndpointsTests : AcademicoTestBase
{
    public OcupacionAcademicaEndpointsTests(CustomWebApplicationFactory factory) : base(factory)
    {
    }

    [Fact]
    public async Task CicloEnPreparacion_OcupaElAulaSinPublicarse_YAlActivarApareceEnElCalendario()
    {
        var admin = await AdminAsync();
        var ciclo = await CrearCicloAsync();
        var aula = await CrearAulaAsync();
        var comision = await CrearComisionAsync(
            CuerpoDeComision(ciclo, (await CrearMateriaAsync()).Id, asignaciones: new[] { Horario(aula.Id) }));
        var lunes = ciclo.Fecha(4, 5);
        var lunesFueraDelPeriodo = ciclo.Fecha(9, 5);

        foreach (var (url, cuerpo) in new[]
        {
            ("/api/reservas", CuerpoDeReserva(aula.Id, lunes)),
            ("/api/bloqueos", CuerpoDeBloqueo(aula.Id, lunes))
        })
        {
            var detalle = await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Post, url, cuerpo), HttpStatusCode.Conflict);
            Assert.Contains("en preparación", detalle);
            Assert.DoesNotContain(comision.Codigo, detalle);
        }

        async Task<bool> Disponible(DateOnly fecha) => (await LeerAsync<List<EspacioListadoDto>>(await EnviarAsync(admin,
                HttpMethod.Get, $"/api/espacios/disponibles?fecha={fecha:yyyy-MM-dd}&horaInicio=19:00&horaFin=20:00")))
            .Any(e => e.Id == aula.Id);
        Assert.False(await Disponible(lunes));
        Assert.True(await Disponible(lunesFueraDelPeriodo));
        Assert.Empty(await CursadasDelDiaAsync(aula.Id, lunes));

        // Una reserva aprobada superpuesta (cargada directo) aparece como conflicto sin revelar la comisión.
        var superpuesta = await InsertarReservaAsync(aula.Id, ciclo.Fecha(6, 1));
        var urlConflictos = $"/api/reservas/conflictos?desde={ciclo.Anio}-06-01&hasta={ciclo.Anio}-06-30";
        async Task<string> Conflicto() => (await LeerAsync<List<ConflictoReservaDto>>(
                await EnviarAsync(admin, HttpMethod.Get, urlConflictos)))
            .Single(c => c.ReservaId == superpuesta.Id && c.Tipo == "Cursada").Detalle;
        Assert.DoesNotContain(comision.Codigo, await Conflicto());
        await ConDbAsync(db => db.Reservas.Where(r => r.Id == superpuesta.Id).ExecuteDeleteAsync());

        Assert.Equal(HttpStatusCode.OK,
            (await EnviarAsync(admin, HttpMethod.Post, $"/api/ciclos-lectivos/{ciclo.Id}/activar")).StatusCode);

        var publicada = Assert.Single(await CursadasDelDiaAsync(aula.Id, lunes));
        Assert.Contains(comision.Codigo, publicada.Titulo);
        Assert.Empty(await CursadasDelDiaAsync(aula.Id, lunesFueraDelPeriodo));
        var oficial = await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Post, "/api/reservas",
            CuerpoDeReserva(aula.Id, lunes)), HttpStatusCode.Conflict);
        Assert.Contains(comision.Codigo, oficial);
        Assert.Equal(HttpStatusCode.Created, (await EnviarAsync(admin, HttpMethod.Post, "/api/reservas",
            CuerpoDeReserva(aula.Id, lunesFueraDelPeriodo))).StatusCode);

        superpuesta = await InsertarReservaAsync(aula.Id, ciclo.Fecha(6, 8));
        Assert.Contains(comision.Codigo, await Conflicto());
    }

    [Fact]
    public async Task ReservaAprobadaYBloqueo_ImpidenAsignar_PeroLaReservaPendienteNo_YNoSePuedeAprobar()
    {
        var admin = await AdminAsync();
        var ciclo = await CrearCicloAsync();
        var conReserva = await CrearAulaAsync();
        var conBloqueo = await CrearAulaAsync();
        var conPendiente = await CrearAulaAsync();
        await InsertarReservaAsync(conReserva.Id, ciclo.Fecha(5, 10));
        Assert.Equal(HttpStatusCode.Created, (await EnviarAsync(admin, HttpMethod.Post, "/api/bloqueos",
            CuerpoDeBloqueo(conBloqueo.Id, ciclo.Fecha(5, 10)))).StatusCode);
        var pendiente = await InsertarReservaAsync(conPendiente.Id, ciclo.Fecha(5, 10), EstadoReserva.PendienteAprobacion);

        async Task<HttpResponseMessage> Cargar(int espacioId) => await EnviarAsync(admin, HttpMethod.Post, "/api/comisiones",
            CuerpoDeComision(ciclo, (await CrearMateriaAsync()).Id, asignaciones: new[] { Horario(espacioId) }));

        await ProblemaAsync(await Cargar(conReserva.Id), HttpStatusCode.Conflict);
        await ProblemaAsync(await Cargar(conBloqueo.Id), HttpStatusCode.Conflict);
        Assert.Equal(HttpStatusCode.Created, (await Cargar(conPendiente.Id)).StatusCode);

        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Patch, $"/api/reservas/{pendiente.Id}",
            new { accion = "aprobar" }), HttpStatusCode.Conflict);
        Assert.Equal(EstadoReserva.PendienteAprobacion,
            await ConDbAsync(db => db.Reservas.Where(r => r.Id == pendiente.Id).Select(r => r.Estado).SingleAsync()));
    }

    [Fact]
    public async Task ConElPeriodoIniciado_LosEventosTerminadosNoImpidenAsignar_YLosFuturosSi()
    {
        var admin = await AdminAsync();
        var ciclo = await CrearCicloAsync();
        var aula = await CrearAulaAsync();
        var otra = await CrearAulaAsync();
        await InsertarReservaAsync(aula.Id, ciclo.Fecha(3, 8));
        await InsertarReservaAsync(otra.Id, ciclo.Fecha(5, 10));
        using var enCurso = ClienteConReloj(ciclo.Reloj(4, 15));

        async Task<HttpResponseMessage> Cargar(int espacioId, HttpClient? cliente) => await EnviarAsync(admin, HttpMethod.Post,
            "/api/comisiones", CuerpoDeComision(ciclo, (await CrearMateriaAsync()).Id,
                asignaciones: new[] { Horario(espacioId) }), cliente);

        await ProblemaAsync(await Cargar(aula.Id, null), HttpStatusCode.Conflict);
        Assert.Equal(HttpStatusCode.Created, (await Cargar(aula.Id, enCurso)).StatusCode);
        await ProblemaAsync(await Cargar(otra.Id, enCurso), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task ProteccionDeEspacios_ConComisionesPendientes_Devuelve409_YConSoloPasadasPermite()
    {
        var admin = await AdminAsync();
        var ciclo = await CrearCicloAsync();
        var aula = await CrearAulaAsync(capacidad: 60);
        await CrearComisionAsync(CuerpoDeComision(ciclo, (await CrearMateriaAsync()).Id, inscriptos: 40,
            asignaciones: new[] { Horario(aula.Id) }));
        var url = $"/api/espacios/{aula.Id}";

        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Delete, url), HttpStatusCode.Conflict);
        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Put, url, CuerpoDeEspacio(aula, 60, "FueraDeServicio")),
            HttpStatusCode.Conflict);
        var capacidad = await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Put, url, CuerpoDeEspacio(aula, 39)),
            HttpStatusCode.Conflict);
        Assert.Contains("40", capacidad);
        Assert.Equal(HttpStatusCode.OK,
            (await EnviarAsync(admin, HttpMethod.Put, url, CuerpoDeEspacio(aula, 40, nombre: "Aula renombrada"))).StatusCode);

        using var terminado = ClienteConReloj(ciclo.Reloj(12, 15));
        Assert.Equal(HttpStatusCode.NoContent, (await EnviarAsync(admin, HttpMethod.Delete, url, cliente: terminado)).StatusCode);
    }

    [Fact]
    public async Task Calendario_ConUnaFilaAntiguaQueTerminaALas24_Responde200()
    {
        var ciclo = await CrearCicloAsync();
        var aula = await CrearAulaAsync();
        var comision = await CrearComisionAsync(CuerpoDeComision(ciclo, (await CrearMateriaAsync()).Id));
        await EnviarAsync(await AdminAsync(), HttpMethod.Post, $"/api/ciclos-lectivos/{ciclo.Id}/activar");
        await ConDbAsync(async db =>
        {
            db.AsignacionesEspacio.Add(new AsignacionEspacio
            {
                ComisionId = comision.Id,
                EspacioId = aula.Id,
                DiaSemana = DayOfWeek.Monday,
                HoraInicio = TimeSpan.FromHours(22),
                HoraFin = TimeSpan.FromHours(24)
            });
            return await db.SaveChangesAsync();
        });

        var cursada = Assert.Single(await CursadasDelDiaAsync(aula.Id, ciclo.Fecha(4, 5)));

        Assert.Equal(TimeSpan.FromHours(2), cursada.Fin - cursada.Inicio);
    }
}
