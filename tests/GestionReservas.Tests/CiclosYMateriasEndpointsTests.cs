using System.Net;
using GestionReservas.Application.Features.Academico.DTOs;
using GestionReservas.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace GestionReservas.Tests;

public class CiclosYMateriasEndpointsTests : AcademicoTestBase
{
    public CiclosYMateriasEndpointsTests(CustomWebApplicationFactory factory) : base(factory)
    {
    }

    [Fact]
    public async Task Gestion_SoloAdministrador_SecretariaYResponsableReciben403ConDetalle()
    {
        var ciclo = await CrearCicloAsync();
        var materia = await CrearMateriaAsync();
        var materiaNueva = new { codigo = $"MT-{Sufijo()}", nombre = "No autorizada", departamentoId = DeptoSistemas };

        foreach (var token in new[] { await SecretariaAsync(), await ResponsableAsync(), await DocenteAsync() })
        {
            var pedidos = new (HttpMethod Metodo, string Url, object? Cuerpo)[]
            {
                (HttpMethod.Post, "/api/ciclos-lectivos", CuerpoDeCiclo(await AnioLibreAsync())),
                (HttpMethod.Put, $"/api/ciclos-lectivos/{ciclo.Id}", CuerpoDeCiclo(ciclo.Anio, nombre: "Cambio")),
                (HttpMethod.Post, $"/api/ciclos-lectivos/{ciclo.Id}/activar", null),
                (HttpMethod.Post, $"/api/ciclos-lectivos/{ciclo.Id}/desactivar", null),
                (HttpMethod.Post, "/api/materias", materiaNueva),
                (HttpMethod.Put, $"/api/materias/{materia.Id}", materiaNueva)
            };

            foreach (var (metodo, url, cuerpo) in pedidos)
            {
                var detalle = await ProblemaAsync(await EnviarAsync(token, metodo, url, cuerpo), HttpStatusCode.Forbidden);
                Assert.Contains("Solo el Administrador", detalle);
            }
        }
    }

    [Fact]
    public async Task Consulta_AdministradorSecretariaYResponsable_PuedenVer_SolicitanteNo()
    {
        var ciclo = await CrearCicloAsync();
        var urls = new[] { "/api/ciclos-lectivos", $"/api/ciclos-lectivos/{ciclo.Id}", "/api/materias", $"/api/materias?departamentoId={DeptoBasicas}" };

        foreach (var url in urls)
        {
            foreach (var token in new[] { await AdminAsync(), await SecretariaAsync(), await ResponsableAsync() })
            {
                Assert.Equal(HttpStatusCode.OK, (await EnviarAsync(token, HttpMethod.Get, url)).StatusCode);
            }

            await ProblemaAsync(await EnviarAsync(await DocenteAsync(), HttpMethod.Get, url), HttpStatusCode.Forbidden);
        }

        var deBasicas = await LeerAsync<List<MateriaDto>>(
            await EnviarAsync(await ResponsableAsync(), HttpMethod.Get, $"/api/materias?departamentoId={DeptoBasicas}"));
        Assert.All(deBasicas, m => Assert.Equal(DeptoBasicas, m.DepartamentoId));
    }

    [Fact]
    public async Task CicloNuevo_QuedaEnPreparacion_ConSusTresPeriodos()
    {
        var ciclo = await CrearCicloAsync();

        var guardado = await LeerAsync<CicloLectivoDto>(
            await EnviarAsync(await AdminAsync(), HttpMethod.Get, $"/api/ciclos-lectivos/{ciclo.Id}"));

        Assert.False(guardado.Activo);
        Assert.Equal(3, guardado.Periodos.Count);
        Assert.Equal(new DateOnly(ciclo.Anio, 7, 9), guardado.Periodos[0].FechaFin);
        Assert.False(await ConDbAsync(db => db.CiclosLectivos.Where(c => c.Id == ciclo.Id).Select(c => c.Activo).SingleAsync()));
    }

    [Fact]
    public async Task Ciclo_DatosInvalidos_Devuelven400ConDetalle_YAnioRepetido409()
    {
        var admin = await AdminAsync();
        var anio = await AnioLibreAsync();

        var superpuestos = await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Post, "/api/ciclos-lectivos",
            CuerpoDeCiclo(anio, finPrimero: new DateOnly(anio, 8, 10))), HttpStatusCode.BadRequest);
        Assert.Contains("1er cuatrimestre debe terminar", superpuestos);

        var vacio = await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Post, "/api/ciclos-lectivos", "{}"), HttpStatusCode.BadRequest);
        Assert.Contains("Debe indicar", vacio);

        foreach (var cuerpo in new[]
        {
            "{\"anio\":2999,\"nombre\":\"x\",\"fechaInicio\":\"2999-13-40\"}",
            "{\"periodos\":[null]}",
            "{\"periodos\":[{\"tipo\":\"Trimestre\"}]}",
            "{\"anio\":9999999999}",
            "no es json",
            ""
        })
        {
            await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Post, "/api/ciclos-lectivos", cuerpo), HttpStatusCode.BadRequest);
        }

        Assert.Equal(HttpStatusCode.Created,
            (await EnviarAsync(admin, HttpMethod.Post, "/api/ciclos-lectivos", CuerpoDeCiclo(anio))).StatusCode);
        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Post, "/api/ciclos-lectivos", CuerpoDeCiclo(anio)), HttpStatusCode.Conflict);
        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Get, "/api/ciclos-lectivos/999999"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Activacion_YDesactivacion_RespetanElEstadoYElInicio()
    {
        var admin = await AdminAsync();
        var ciclo = await CrearCicloAsync();
        var url = $"/api/ciclos-lectivos/{ciclo.Id}";

        Assert.True((await LeerAsync<CicloLectivoDto>(await EnviarAsync(admin, HttpMethod.Post, $"{url}/activar"))).Activo);
        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Post, $"{url}/activar"), HttpStatusCode.Conflict);
        Assert.False((await LeerAsync<CicloLectivoDto>(await EnviarAsync(admin, HttpMethod.Post, $"{url}/desactivar"))).Activo);

        await LeerAsync<CicloLectivoDto>(await EnviarAsync(admin, HttpMethod.Post, $"{url}/activar"));
        using var despuesDelInicio = ClienteConReloj(ciclo.Reloj(3, 1));
        var detalle = await ProblemaAsync(
            await EnviarAsync(admin, HttpMethod.Post, $"{url}/desactivar", cliente: despuesDelInicio), HttpStatusCode.Conflict);
        Assert.Contains("ya comenzó", detalle);
    }

    [Fact]
    public async Task EditarFechas_QueGeneranCruces_Devuelve409SinCambios_YAchicarSePermite()
    {
        var admin = await AdminAsync();
        var ciclo = await CrearCicloAsync();
        var materia = await CrearMateriaAsync();
        var aula = await CrearAulaAsync();
        await CrearComisionAsync(CuerpoDeComision(ciclo, materia.Id, asignaciones: new[] { Horario(aula.Id) }));
        // Reserva aprobada un lunes posterior al fin actual del 1er cuatrimestre.
        await InsertarReservaAsync(aula.Id, ciclo.Fecha(7, 15));

        var detalle = await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Put, $"/api/ciclos-lectivos/{ciclo.Id}",
            CuerpoDeCiclo(ciclo.Anio, finPrimero: new DateOnly(ciclo.Anio, 7, 30))), HttpStatusCode.Conflict);

        Assert.Contains("generan cruces", detalle);
        var fin = await ConDbAsync(db => db.PeriodosLectivos.Where(p => p.Id == ciclo.Primero).Select(p => p.FechaFin).SingleAsync());
        Assert.Equal(new DateOnly(ciclo.Anio, 7, 9), fin);
        Assert.Equal(HttpStatusCode.OK, (await EnviarAsync(admin, HttpMethod.Put, $"/api/ciclos-lectivos/{ciclo.Id}",
            CuerpoDeCiclo(ciclo.Anio, finPrimero: new DateOnly(ciclo.Anio, 6, 30)))).StatusCode);
    }

    [Fact]
    public async Task EditarPeriodoIniciadoConComisiones_NoPermiteMoverElInicioNiAcortarAntesDeHoy()
    {
        var admin = await AdminAsync();
        var ciclo = await CrearCicloAsync();
        var materia = await CrearMateriaAsync();
        await CrearComisionAsync(CuerpoDeComision(ciclo, materia.Id));
        using var enCurso = ClienteConReloj(ciclo.Reloj(4, 15));
        var url = $"/api/ciclos-lectivos/{ciclo.Id}";

        var inicio = await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Put, url,
            CuerpoDeCiclo(ciclo.Anio, inicioPrimero: new DateOnly(ciclo.Anio, 5, 1)), enCurso), HttpStatusCode.Conflict);
        Assert.Contains("inicio", inicio);

        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Put, url,
            CuerpoDeCiclo(ciclo.Anio, finPrimero: new DateOnly(ciclo.Anio, 4, 1)), enCurso), HttpStatusCode.Conflict);

        Assert.Equal(HttpStatusCode.OK, (await EnviarAsync(admin, HttpMethod.Put, url,
            CuerpoDeCiclo(ciclo.Anio, finPrimero: new DateOnly(ciclo.Anio, 6, 30), nombre: "Renombrado"), enCurso)).StatusCode);
    }

    [Fact]
    public async Task Materias_CodigoRepetidoYCambioDeDepartamentoConComisiones_Devuelven409()
    {
        var admin = await AdminAsync();
        var materia = await CrearMateriaAsync();

        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Post, "/api/materias",
            new { codigo = $"  {materia.Codigo.ToLowerInvariant()} ", nombre = "Repetida", departamentoId = DeptoSistemas }), HttpStatusCode.Conflict);
        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Post, "/api/materias", "{\"codigo\":\"a\\u0000b\",\"nombre\":\"x\",\"departamentoId\":1}"),
            HttpStatusCode.BadRequest);
        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Post, "/api/materias",
            new { codigo = $"MT-{Sufijo()}", nombre = "Sin depto", departamentoId = 999999 }), HttpStatusCode.NotFound);
        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Get, "/api/materias?departamentoId=0"), HttpStatusCode.BadRequest);

        var mover = new { codigo = materia.Codigo, nombre = materia.Nombre, departamentoId = DeptoBasicas };
        Assert.Equal(HttpStatusCode.OK, (await EnviarAsync(admin, HttpMethod.Put, $"/api/materias/{materia.Id}", mover)).StatusCode);

        await CrearComisionAsync(CuerpoDeComision(await CrearCicloAsync(), materia.Id));
        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Put, $"/api/materias/{materia.Id}",
            new { codigo = materia.Codigo, nombre = materia.Nombre, departamentoId = DeptoSistemas }), HttpStatusCode.Conflict);
    }
}
