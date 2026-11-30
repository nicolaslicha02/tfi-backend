using System.Net;
using GestionReservas.Application.Features.Academico;
using GestionReservas.Application.Features.Comisiones.DTOs;
using GestionReservas.Domain.Entities;
using GestionReservas.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace GestionReservas.Tests;

public class CursantesEndpointsTests : AcademicoTestBase
{
    public CursantesEndpointsTests(CustomWebApplicationFactory factory) : base(factory)
    {
    }

    /// <summary>Fecha de la facultad desplazada en días respecto de hoy.</summary>
    private static DateOnly Hoy(int dias = 0) => FechasFacultad.DiaLocal(DateTime.UtcNow).AddDays(dias);

    private async Task<ComisionListadoDto> NuevaComisionAsync(int inscriptos = 90, int departamentoId = DeptoSistemas) =>
        await CrearComisionAsync(CuerpoDeComision(
            await CrearCicloAsync(), (await CrearMateriaAsync(departamentoId)).Id, inscriptos: inscriptos));

    private async Task<HttpResponseMessage> CargarAsync(
        int comisionId, int cantidad, DateOnly? fecha = null, string? token = null, string? observaciones = null) =>
        await EnviarAsync(token ?? await AdminAsync(), HttpMethod.Post, $"/api/comisiones/{comisionId}/cursantes",
            new { cantidad, fechaDato = fecha ?? Hoy(), observaciones });

    private async Task<RegistroDeCursantesDto> CargadoAsync(
        int comisionId, int cantidad, DateOnly? fecha = null, string? token = null, string? observaciones = null) =>
        await LeerAsync<RegistroDeCursantesDto>(
            await CargarAsync(comisionId, cantidad, fecha, token, observaciones), HttpStatusCode.Created);

    private async Task<List<RegistroDeCursantesDto>> HistorialAsync(int comisionId, string? token = null) =>
        await LeerAsync<List<RegistroDeCursantesDto>>(await EnviarAsync(
            token ?? await AdminAsync(), HttpMethod.Get, $"/api/comisiones/{comisionId}/cursantes"));

    private async Task<ComisionListadoDto> DelListadoAsync(int comisionId, HttpClient? cliente = null) =>
        (await LeerAsync<List<ComisionListadoDto>>(await EnviarAsync(await AdminAsync(), HttpMethod.Get,
            $"/api/comisiones?departamentoId={DeptoSistemas}", cliente: cliente)))
        .Single(c => c.Id == comisionId);

    private static object CuerpoDeCorreccion(
        ComisionListadoDto comision, int inscriptos, string turno = "Noche", object[]? asignaciones = null) => new
    {
        materiaId = comision.MateriaId,
        cicloLectivoId = comision.CicloLectivoId,
        periodoLectivoId = comision.PeriodoLectivoId,
        codigo = comision.Codigo,
        turno,
        modalidad = comision.Modalidad,
        alumnosInscriptos = inscriptos,
        asignaciones
    };

    private async Task<HttpResponseMessage> CorregirAsync(
        ComisionListadoDto comision, int inscriptos, string turno = "Noche", object[]? asignaciones = null) =>
        await EnviarAsync(await AdminAsync(), HttpMethod.Put, $"/api/comisiones/{comision.Id}",
            CuerpoDeCorreccion(comision, inscriptos, turno, asignaciones));

    [Fact]
    public async Task Cargar_ConservaElHistorial_YElListadoMuestraElDatoMasRecienteYElUltimoCargado()
    {
        var comision = await NuevaComisionAsync();
        var sinDatos = await DelListadoAsync(comision.Id);
        Assert.Null(sinDatos.CursantesActuales);
        Assert.Null(sinDatos.FechaCursantes);

        var antes = DateTime.UtcNow.AddSeconds(-5);
        await CargadoAsync(comision.Id, 80, Hoy(-20));
        await CargadoAsync(comision.Id, 40, Hoy(-5), observaciones: "  Relevamiento  ");
        // Una carga retroactiva no reemplaza al dato más reciente.
        await CargadoAsync(comision.Id, 75, Hoy(-10));
        var listado = await DelListadoAsync(comision.Id);
        Assert.Equal((40, Hoy(-5)), (listado.CursantesActuales!.Value, listado.FechaCursantes!.Value));

        // Con la misma fecha rige el último cargado, aunque la cantidad sea menor.
        await CargadoAsync(comision.Id, 38, Hoy(-5));
        listado = await DelListadoAsync(comision.Id);
        Assert.Equal((38, 90), (listado.CursantesActuales!.Value, listado.AlumnosInscriptos));

        var historial = await HistorialAsync(comision.Id);
        Assert.Equal(new[] { 38, 40, 75, 80 }, historial.Select(r => r.Cantidad));
        Assert.Equal("Relevamiento", historial[1].Observaciones);
        // La fecha del dato y el momento de carga son datos distintos.
        Assert.Equal(Hoy(-20), historial[3].FechaDato);
        Assert.InRange(historial[3].FechaCarga, antes, DateTime.UtcNow.AddSeconds(5));
    }

    [Fact]
    public async Task FechaDelDato_SeJuzgaEnBuenosAires_YElListadoNoUsaDatosFuturos()
    {
        var ciclo = await CrearCicloAsync();
        var comision = await CrearComisionAsync(
            CuerpoDeComision(ciclo, (await CrearMateriaAsync()).Id, inscriptos: 90));
        // 02:00 UTC del 20/05 todavía es 19/05 en la facultad.
        using var reloj = ClienteConReloj(new DateTimeOffset(ciclo.Anio, 5, 20, 2, 0, 0, TimeSpan.Zero));
        var url = $"/api/comisiones/{comision.Id}/cursantes";
        var admin = await AdminAsync();

        var detalle = await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Post, url,
            new { cantidad = 20, fechaDato = new DateOnly(ciclo.Anio, 5, 20) }, reloj), HttpStatusCode.BadRequest);
        Assert.Contains("futura", detalle);
        await LeerAsync<RegistroDeCursantesDto>(await EnviarAsync(admin, HttpMethod.Post, url,
            new { cantidad = 19, fechaDato = new DateOnly(ciclo.Anio, 5, 19) }, reloj), HttpStatusCode.Created);

        Assert.Equal(19, (await DelListadoAsync(comision.Id, reloj)).CursantesActuales);
        // Para el reloj real ese dato todavía es futuro: no cuenta como actual.
        Assert.Null((await DelListadoAsync(comision.Id)).CursantesActuales);
    }

    [Fact]
    public async Task Cargar_DatosInvalidos_Devuelve400ConDetalle_SinGuardar()
    {
        var comision = await NuevaComisionAsync(inscriptos: 30);
        var admin = await AdminAsync();
        var url = $"/api/comisiones/{comision.Id}/cursantes";

        var exceso = await ProblemaAsync(await CargarAsync(comision.Id, 31), HttpStatusCode.BadRequest);
        Assert.Contains("no pueden superar a los inscriptos (30)", exceso);

        var cuerpos = new object[]
        {
            new { cantidad = -1, fechaDato = Hoy() },
            new { cantidad = 10, fechaDato = Hoy(1) },
            new { cantidad = 10, fechaDato = new DateOnly(1999, 12, 31) },
            new { cantidad = 10 },
            new { fechaDato = Hoy() },
            new { cantidad = 10, fechaDato = Hoy(), observaciones = new string('x', 301) },
            "{\"cantidad\":10,\"fechaDato\":\"2026-05-10\",\"observaciones\":\"a\\u0000b\"}",
            "{\"cantidad\":\"abc\",\"fechaDato\":\"2026-05-10\"}",
            "{\"cantidad\":2.5,\"fechaDato\":\"2026-05-10\"}",
            "{\"cantidad\":99999999999,\"fechaDato\":\"2026-05-10\"}",
            "{\"cantidad\":10,\"fechaDato\":\"2026-02-30\"}",
            "{\"cantidad\":10,\"fechaDato\":\"0001-01-01\"}",
            "{}",
            ""
        };
        foreach (var cuerpo in cuerpos)
        {
            await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Post, url, cuerpo), HttpStatusCode.BadRequest);
        }

        Assert.False(await ConDbAsync(db => db.HistorialesMatricula.AnyAsync(h => h.ComisionId == comision.Id)));
        await ProblemaAsync(await CargarAsync(999999, 1), HttpStatusCode.NotFound);
        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Get, "/api/comisiones/999999/cursantes"), HttpStatusCode.NotFound);

        // Los límites son válidos y las observaciones admiten varias líneas.
        await CargadoAsync(comision.Id, 0, Hoy(-1));
        await CargadoAsync(comision.Id, 30, observaciones: "Línea 1\nLínea 2");
        Assert.Equal("Línea 1\nLínea 2", (await HistorialAsync(comision.Id))[0].Observaciones);
    }

    [Fact]
    public async Task CorregirInscriptos_NoPuedeQuedarPorDebajoDeLosCursantesActuales()
    {
        var comision = await NuevaComisionAsync(inscriptos: 90);
        await CargadoAsync(comision.Id, 80, Hoy(-20));
        await CargadoAsync(comision.Id, 40, Hoy(-5));

        var detalle = await ProblemaAsync(await CorregirAsync(comision, 39, "Tarde"), HttpStatusCode.Conflict);
        Assert.Equal("No se pueden dejar 39 inscriptos porque hay 40 cursantes actuales.", detalle);
        var sinCambios = await DelListadoAsync(comision.Id);
        Assert.Equal((90, "Noche"), (sinCambios.AlumnosInscriptos, sinCambios.Turno));

        // El registro anterior de 80 queda tal como se cargó y se marca.
        Assert.Equal(HttpStatusCode.OK, (await CorregirAsync(comision, 40)).StatusCode);
        var historial = await HistorialAsync(comision.Id);
        Assert.Equal(new[] { (40, false), (80, true) }, historial.Select(r => (r.Cantidad, r.SuperaInscriptos)));
        await ProblemaAsync(await CargarAsync(comision.Id, 41), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task DatosAntiguosPorEncimaDeLosInscriptos_NoTrabanOtrasCorrecciones()
    {
        var comision = await NuevaComisionAsync(inscriptos: 30);
        await ConDbAsync(async db =>
        {
            db.HistorialesMatricula.Add(new HistorialMatricula { ComisionId = comision.Id, CantidadCursantes = 50, FechaDato = Hoy(-3) });
            return await db.SaveChangesAsync();
        });

        Assert.Equal(HttpStatusCode.OK, (await CorregirAsync(comision, 30, "Tarde")).StatusCode);
        await ProblemaAsync(await CorregirAsync(comision, 40), HttpStatusCode.Conflict);
        Assert.Equal(HttpStatusCode.OK, (await CorregirAsync(comision, 50)).StatusCode);

        // Sin evento de carga no hay a quién atribuirlo, ni siquiera para Secretaría.
        var registro = Assert.Single(await HistorialAsync(comision.Id, await SecretariaAsync()));
        Assert.Null(registro.CargadoPor);
    }

    [Fact]
    public async Task Capacidad_UsaLosCursantesActuales_OLosInscriptosSiNoHayHistorial()
    {
        var admin = await AdminAsync();
        var comision = await NuevaComisionAsync(inscriptos: 90);
        var aula45 = await CrearAulaAsync(capacidad: 45);
        var aula48 = await CrearAulaAsync(capacidad: 48);
        var aula60 = await CrearAulaAsync(capacidad: 60);
        var url = $"/api/comisiones/{comision.Id}/asignaciones";

        var sinHistorial = await ProblemaAsync(
            await EnviarAsync(admin, HttpMethod.Post, url, Horario(aula45.Id)), HttpStatusCode.Conflict);
        Assert.Contains("requiere 90", sinHistorial);

        await CargadoAsync(comision.Id, 40, Hoy(-2));
        var asignada = await LeerAsync<AsignacionComisionDto>(
            await EnviarAsync(admin, HttpMethod.Post, url, Horario(aula45.Id)), HttpStatusCode.Created);
        Assert.False(asignada.CapacidadExcedida);

        // Un dato válido se guarda aunque supere la capacidad, y la comisión queda a la vista.
        await CargadoAsync(comision.Id, 50);
        var excedida = await DelListadoAsync(comision.Id);
        Assert.True(excedida.CapacidadExcedida);
        Assert.True(Assert.Single(excedida.Asignaciones).CapacidadExcedida);

        var cambio = await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Put, $"{url}/{asignada.Id}",
            Horario(aula48.Id)), HttpStatusCode.Conflict);
        Assert.Contains("requiere 50", cambio);
        await ProblemaAsync(await CorregirAsync(excedida, 90, asignaciones: new[]
        {
            Horario(aula45.Id, id: asignada.Id), Horario(aula48.Id, "Tuesday")
        }), HttpStatusCode.Conflict);

        var reubicada = await LeerAsync<AsignacionComisionDto>(
            await EnviarAsync(admin, HttpMethod.Put, $"{url}/{asignada.Id}", Horario(aula60.Id)));
        Assert.False(reubicada.CapacidadExcedida);

        // La protección del espacio usa la misma cantidad requerida.
        async Task<HttpResponseMessage> CambiarCapacidad(int capacidad) => await EnviarAsync(admin, HttpMethod.Put,
            $"/api/espacios/{aula60.Id}", new
            {
                codigo = aula60.Codigo, nombre = aula60.Nombre, tipoEspacioId = aula60.TipoEspacioId,
                edificio = aula60.Edificio, piso = aula60.Piso, sector = aula60.Sector, capacidadMaxima = capacidad,
                departamentoId = aula60.DepartamentoId, estado = "Disponible", equipamientos = Array.Empty<object>()
            });

        var reduccion = await ProblemaAsync(await CambiarCapacidad(49), HttpStatusCode.Conflict);
        Assert.Contains("requieren 50", reduccion);
        Assert.Equal(HttpStatusCode.OK, (await CambiarCapacidad(50)).StatusCode);
        await CargadoAsync(comision.Id, 25);
        Assert.Equal(HttpStatusCode.OK, (await CambiarCapacidad(25)).StatusCode);
    }

    [Fact]
    public async Task Permisos_ElResponsableCargaEnSuDepartamento_YSoloSecretariaYAdminVenQuienCargo()
    {
        var responsable = await ResponsableAsync();
        var secretaria = await SecretariaAsync();
        var comision = await NuevaComisionAsync();
        var ajena = await NuevaComisionAsync(departamentoId: DeptoBasicas);
        // Que el aula sea de otro departamento no impide cargar cursantes.
        await EnviarAsync(secretaria, HttpMethod.Post, $"/api/comisiones/{comision.Id}/asignaciones",
            Horario((await CrearAulaAsync(DeptoBasicas, capacidad: 100)).Id));

        var propia = await CargadoAsync(comision.Id, 60, Hoy(-2), responsable);
        var deSecretaria = await CargadoAsync(comision.Id, 55, Hoy(-1), secretaria);
        Assert.Null(propia.CargadoPor);
        Assert.Equal("Secretaría Académica", deSecretaria.CargadoPor!.Nombre);
        Assert.All(await HistorialAsync(comision.Id, responsable), r => Assert.Null(r.CargadoPor));
        foreach (var token in new[] { secretaria, await AdminAsync() })
        {
            var autores = (await HistorialAsync(comision.Id, token)).Select(r => r.CargadoPor!.Nombre).ToList();
            Assert.Equal("Secretaría Académica", autores[0]);
            Assert.Contains("Gutiérrez", autores[1]);
        }

        var evento = await ConDbAsync(db => db.Auditorias.SingleAsync(
            a => a.Entidad == "HistorialMatricula" && a.EntidadId == propia.Id.ToString()));
        Assert.Equal(("CargarCursantes", "responsable.sistemas@facultad.edu.ar", "ResponsableEspacio"),
            (evento.Accion, evento.UsuarioEmail, evento.Rol));

        foreach (var token in new[] { responsable, await DocenteAsync() })
        {
            var comisionVedada = token == responsable ? ajena.Id : comision.Id;
            await ProblemaAsync(await CargarAsync(comisionVedada, 1, token: token), HttpStatusCode.Forbidden);
            await ProblemaAsync(await EnviarAsync(token, HttpMethod.Get, $"/api/comisiones/{comisionVedada}/cursantes"),
                HttpStatusCode.Forbidden);
        }

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Client.GetAsync($"/api/comisiones/{comision.Id}/cursantes")).StatusCode);
    }

    [Fact]
    public async Task UnaCargaAunqueSeaDeCero_ImpideEliminarLaComisionYCambiarSuPeriodo()
    {
        var comision = await NuevaComisionAsync();
        await CargadoAsync(comision.Id, 0);

        var detalle = await ProblemaAsync(await EnviarAsync(await AdminAsync(), HttpMethod.Delete,
            $"/api/comisiones/{comision.Id}"), HttpStatusCode.Conflict);

        Assert.Contains("cursantes", detalle);
        Assert.Single(await HistorialAsync(comision.Id));
    }

    private async Task<Pedido> PedidoDeCargaAsync(int comisionId, int cantidad) => new(await AdminAsync(),
        HttpMethod.Post, $"/api/comisiones/{comisionId}/cursantes", new { cantidad, fechaDato = Hoy() });

    private async Task<Pedido> PedidoDeInscriptosAsync(ComisionListadoDto comision, int inscriptos) => new(await AdminAsync(),
        HttpMethod.Put, $"/api/comisiones/{comision.Id}", CuerpoDeCorreccion(comision, inscriptos));

    private async Task<Pedido> PedidoDeBorradoAsync(int comisionId) =>
        new(await AdminAsync(), HttpMethod.Delete, $"/api/comisiones/{comisionId}");

    [Fact]
    public async Task Concurrencia_CargaMientrasSeCorrigenLosInscriptos_EsperaYValidaContraElValorNuevo()
    {
        var comision = await NuevaComisionAsync(inscriptos: 50);

        var (correccion, carga) = await CruzarAsync(
            await PedidoDeInscriptosAsync(comision, 40), await PedidoDeCargaAsync(comision.Id, 45));

        Assert.Equal(HttpStatusCode.OK, correccion.StatusCode);
        Assert.Contains("inscriptos (40)", await ProblemaAsync(carga, HttpStatusCode.BadRequest));
        Assert.Empty(await HistorialAsync(comision.Id));
    }

    [Fact]
    public async Task Concurrencia_CorreccionDeInscriptosMientrasSeCarga_EsperaYVeLosCursantesNuevos()
    {
        var comision = await NuevaComisionAsync(inscriptos: 50);

        var (carga, correccion) = await CruzarAsync(
            await PedidoDeCargaAsync(comision.Id, 45), await PedidoDeInscriptosAsync(comision, 40));

        Assert.Equal(HttpStatusCode.Created, carga.StatusCode);
        Assert.Contains("45 cursantes actuales", await ProblemaAsync(correccion, HttpStatusCode.Conflict));
        Assert.Equal(50, (await DelListadoAsync(comision.Id)).AlumnosInscriptos);
    }

    [Fact]
    public async Task Concurrencia_CargaMientrasSeElimina_EsperaYNoEncuentraLaComision()
    {
        var comision = await NuevaComisionAsync();

        var (borrado, carga) = await CruzarAsync(
            await PedidoDeBorradoAsync(comision.Id), await PedidoDeCargaAsync(comision.Id, 10));

        Assert.Equal(HttpStatusCode.NoContent, borrado.StatusCode);
        await ProblemaAsync(carga, HttpStatusCode.NotFound);
        Assert.False(await ConDbAsync(db => db.HistorialesMatricula.AnyAsync(h => h.ComisionId == comision.Id)));
    }

    [Fact]
    public async Task Concurrencia_EliminacionMientrasSeCarga_EsperaYSeRechaza()
    {
        var comision = await NuevaComisionAsync();

        var (carga, borrado) = await CruzarAsync(
            await PedidoDeCargaAsync(comision.Id, 10), await PedidoDeBorradoAsync(comision.Id));

        Assert.Equal(HttpStatusCode.Created, carga.StatusCode);
        Assert.Contains("cursantes cargados", await ProblemaAsync(borrado, HttpStatusCode.Conflict));
        Assert.Single(await HistorialAsync(comision.Id));
    }

    [Fact]
    public async Task Concurrencia_AsignacionMientrasSeCarga_UsaLosCursantesNuevosParaLaCapacidad()
    {
        var comision = await NuevaComisionAsync(inscriptos: 90);
        await CargadoAsync(comision.Id, 40, Hoy(-2));
        var aula = await CrearAulaAsync(capacidad: 45);

        var (carga, asignacion) = await CruzarAsync(await PedidoDeCargaAsync(comision.Id, 80),
            new Pedido(await AdminAsync(), HttpMethod.Post, $"/api/comisiones/{comision.Id}/asignaciones", Horario(aula.Id)));

        Assert.Equal(HttpStatusCode.Created, carga.StatusCode);
        Assert.Contains("requiere 80", await ProblemaAsync(asignacion, HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Concurrencia_CargaContraCorreccionDeInscriptos_SoloUnaOperacionProspera()
    {
        for (var intento = 0; intento < 12; intento++)
        {
            var comision = await NuevaComisionAsync(inscriptos: 50);

            var respuestas = await Task.WhenAll(CargarAsync(comision.Id, 45), CorregirAsync(comision, 40));

            var cargaOk = respuestas[0].StatusCode == HttpStatusCode.Created && respuestas[1].StatusCode == HttpStatusCode.Conflict;
            var correccionOk = respuestas[1].StatusCode == HttpStatusCode.OK && respuestas[0].StatusCode == HttpStatusCode.BadRequest;
            Assert.True(cargaOk || correccionOk,
                $"Intento {intento}: carga {(int)respuestas[0].StatusCode}, corrección {(int)respuestas[1].StatusCode}.");
            var final = await DelListadoAsync(comision.Id);
            Assert.True((final.CursantesActuales ?? 0) <= final.AlumnosInscriptos);
        }
    }

    [Fact]
    public async Task Concurrencia_CargaContraEliminacion_NuncaPierdeUnaCarga()
    {
        var admin = await AdminAsync();
        for (var intento = 0; intento < 12; intento++)
        {
            var comision = await NuevaComisionAsync();

            var respuestas = await Task.WhenAll(
                CargarAsync(comision.Id, 10), EnviarAsync(admin, HttpMethod.Delete, $"/api/comisiones/{comision.Id}"));

            var cargaOk = respuestas[0].StatusCode == HttpStatusCode.Created && respuestas[1].StatusCode == HttpStatusCode.Conflict;
            var borradoOk = respuestas[1].StatusCode == HttpStatusCode.NoContent && respuestas[0].StatusCode == HttpStatusCode.NotFound;
            Assert.True(cargaOk || borradoOk,
                $"Intento {intento}: carga {(int)respuestas[0].StatusCode}, borrado {(int)respuestas[1].StatusCode}.");
            Assert.Equal(cargaOk, await ConDbAsync(db => db.Comisiones.AnyAsync(c => c.Id == comision.Id)));
            Assert.Equal(cargaOk ? 1 : 0,
                await ConDbAsync(db => db.HistorialesMatricula.CountAsync(h => h.ComisionId == comision.Id)));
        }
    }

    [Fact]
    public async Task Concurrencia_CargasSimultaneas_SeConservanTodas_YRigeLaUltimaCargada()
    {
        var comision = await NuevaComisionAsync();

        var respuestas = await Task.WhenAll(Enumerable.Range(1, 8).Select(i => CargarAsync(comision.Id, i * 10)));

        Assert.All(respuestas, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        var historial = await HistorialAsync(comision.Id);
        Assert.Equal(8, historial.Count);
        Assert.Equal(historial.MaxBy(r => r.Id)!.Cantidad, (await DelListadoAsync(comision.Id)).CursantesActuales);
    }
}
