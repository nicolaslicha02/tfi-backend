using System.Net;
using GestionReservas.Application.Features.Comisiones.DTOs;
using GestionReservas.Domain.Entities;
using GestionReservas.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace GestionReservas.Tests;

public class ComisionesEndpointsTests : AcademicoTestBase
{
    public ComisionesEndpointsTests(CustomWebApplicationFactory factory) : base(factory)
    {
    }

    [Fact]
    public async Task Crear_SinAula_QuedaSinAsignar_NormalizaYNoRegistraQuienLaCreo()
    {
        var ciclo = await CrearCicloAsync();
        var materia = await CrearMateriaAsync();
        var codigo = $"k-{Sufijo()}";

        var creada = await CrearComisionAsync(
            CuerpoDeComision(ciclo, materia.Id, codigo: $" {codigo} ", turno: "noche", modalidad: "híbrida"),
            await ResponsableAsync());

        Assert.Equal(codigo.ToUpperInvariant(), creada.Codigo);
        Assert.Equal(("Noche", "Híbrida", "SinAsignar", "1er Cuatrimestre"),
            (creada.Turno, creada.Modalidad, creada.EstadoAsignacion, creada.Periodo));
        Assert.Equal((materia.Id, ciclo.Id, ciclo.Primero, false),
            (creada.MateriaId, creada.CicloLectivoId, creada.PeriodoLectivoId, creada.CicloActivo));
        Assert.Equal(new DateOnly(ciclo.Anio, 7, 9), creada.PeriodoFechaFin);
        Assert.Equal(new DateOnly(ciclo.Anio, 11, 30), creada.CicloFechaFin);
        var eventos = await ConDbAsync(db => db.Auditorias.CountAsync(
            a => a.Entidad == "Comision" && a.EntidadId == creada.Id.ToString()));
        Assert.Equal(0, eventos);

        var listado = await LeerAsync<List<ComisionListadoDto>>(
            await EnviarAsync(await SecretariaAsync(), HttpMethod.Get, $"/api/comisiones?departamentoId={DeptoSistemas}"));
        Assert.Contains(listado, c => c.Id == creada.Id);
    }

    [Fact]
    public async Task CrearYCorregir_SiFallaUnaAsignacion_NoGuardanNada()
    {
        var admin = await AdminAsync();
        var ciclo = await CrearCicloAsync();
        var materia = await CrearMateriaAsync();
        var buena = await CrearAulaAsync();
        var chica = await CrearAulaAsync(capacidad: 5);

        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Post, "/api/comisiones",
            CuerpoDeComision(ciclo, materia.Id, asignaciones: new[] { Horario(buena.Id), Horario(chica.Id, "Tuesday") })),
            HttpStatusCode.Conflict);

        Assert.False(await ConDbAsync(db => db.Cursadas.AnyAsync(c => c.MateriaId == materia.Id)));
        Assert.False(await ConDbAsync(db => db.AsignacionesEspacio.AnyAsync(a => a.EspacioId == buena.Id)));

        var comision = await CrearComisionAsync(CuerpoDeComision(ciclo, materia.Id, asignaciones: new[] { Horario(buena.Id) }));
        var asignacionId = comision.Asignaciones[0].Id;
        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Put, $"/api/comisiones/{comision.Id}",
            CuerpoDeComision(ciclo, materia.Id, codigo: comision.Codigo, inscriptos: 31, asignaciones: new[]
            {
                Horario(buena.Id, "Wednesday", id: asignacionId), Horario(chica.Id, "Tuesday")
            })), HttpStatusCode.Conflict);

        var guardada = await ConDbAsync(db => db.Comisiones.Include(c => c.Asignaciones).SingleAsync(c => c.Id == comision.Id));
        Assert.Equal(30, guardada.CantidadInscriptos);
        Assert.Equal(DayOfWeek.Monday, Assert.Single(guardada.Asignaciones).DiaSemana);
    }

    [Fact]
    public async Task Corregir_ListaDeAsignaciones_CreaCorrigeYQuita_YOmitidaNoCambia()
    {
        var admin = await AdminAsync();
        var ciclo = await CrearCicloAsync();
        var materia = await CrearMateriaAsync();
        var aula = await CrearAulaAsync();
        var comision = await CrearComisionAsync(CuerpoDeComision(ciclo, materia.Id,
            asignaciones: new[] { Horario(aula.Id), Horario(aula.Id, "Tuesday") }));
        var lunes = comision.Asignaciones.Single(a => a.DiaSemana == DayOfWeek.Monday);
        var url = $"/api/comisiones/{comision.Id}";

        var sinLista = await LeerAsync<ComisionListadoDto>(await EnviarAsync(admin, HttpMethod.Put, url,
            CuerpoDeComision(ciclo, materia.Id, codigo: comision.Codigo, inscriptos: 25)));
        Assert.Equal((25, 2), (sinLista.AlumnosInscriptos, sinLista.Asignaciones.Count));

        var corregida = await LeerAsync<ComisionListadoDto>(await EnviarAsync(admin, HttpMethod.Put, url,
            CuerpoDeComision(ciclo, materia.Id, codigo: comision.Codigo, asignaciones: new[]
            {
                Horario(aula.Id, "Monday", "08:00:00", "10:00:00", lunes.Id), Horario(aula.Id, "Friday")
            })));
        Assert.Equal(new[] { DayOfWeek.Monday, DayOfWeek.Friday }, corregida.Asignaciones.Select(a => a.DiaSemana));
        Assert.Equal(lunes.Id, corregida.Asignaciones[0].Id);

        var vacia = await LeerAsync<ComisionListadoDto>(await EnviarAsync(admin, HttpMethod.Put, url,
            CuerpoDeComision(ciclo, materia.Id, codigo: comision.Codigo, asignaciones: Array.Empty<object>())));
        Assert.Equal("SinAsignar", vacia.EstadoAsignacion);

        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Put, url,
            CuerpoDeComision(ciclo, materia.Id, codigo: comision.Codigo, asignaciones: new[] { Horario(aula.Id, id: lunes.Id) })),
            HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task EntradaInvalida_Devuelve400ConDetalle_Nunca500()
    {
        var admin = await AdminAsync();
        var ciclo = await CrearCicloAsync();
        var otroCiclo = await CrearCicloAsync();
        var materia = await CrearMateriaAsync();
        var aula = await CrearAulaAsync();

        var cuerpos = new object[]
        {
            CuerpoDeComision(ciclo, materia.Id, turno: "Madrugada"),
            CuerpoDeComision(ciclo, materia.Id, modalidad: "A distancia"),
            CuerpoDeComision(ciclo, materia.Id, inscriptos: 0),
            CuerpoDeComision(ciclo, materia.Id, inscriptos: -4),
            CuerpoDeComision(ciclo, materia.Id, codigo: "   "),
            CuerpoDeComision(ciclo, materia.Id, codigo: new string('K', 51)),
            CuerpoDeComision(ciclo, materia.Id, periodoId: otroCiclo.Primero),
            CuerpoDeComision(ciclo, materia.Id, asignaciones: new[] { Horario(aula.Id, fin: "1.00:00:00") }),
            CuerpoDeComision(ciclo, materia.Id, asignaciones: new[] { Horario(aula.Id, inicio: "21:00:00", fin: "18:00:00") }),
            CuerpoDeComision(ciclo, materia.Id, asignaciones: new[] { Horario(aula.Id, inicio: "-01:00:00") }),
            CuerpoDeComision(ciclo, materia.Id, asignaciones: new[] { Horario(aula.Id, "Funday") }),
            CuerpoDeComision(ciclo, materia.Id, asignaciones: new[] { Horario(aula.Id), Horario(aula.Id, inicio: "20:00:00", fin: "22:00:00") }),
            CuerpoDeComision(ciclo, materia.Id, asignaciones: new[] { Horario(aula.Id, id: 1) }),
            CuerpoDeComision(ciclo, materia.Id, asignaciones: new object[] { new { espacioId = aula.Id } }),
            "{\"asignaciones\":[null]}",
            "{\"materiaId\":\"abc\"}",
            "{}"
        };
        foreach (var cuerpo in cuerpos)
        {
            await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Post, "/api/comisiones", cuerpo), HttpStatusCode.BadRequest);
        }

        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Get, "/api/comisiones?departamentoId=0"), HttpStatusCode.BadRequest);
        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Post, "/api/comisiones",
            CuerpoDeComision(ciclo, 999999)), HttpStatusCode.NotFound);
        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Post, "/api/comisiones",
            CuerpoDeComision(ciclo, materia.Id, asignaciones: new[] { Horario(999999) })), HttpStatusCode.NotFound);

        var comision = await CrearComisionAsync(CuerpoDeComision(ciclo, materia.Id));
        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Post, $"/api/comisiones/{comision.Id}/asignaciones",
            Horario(aula.Id, fin: "1.00:00:00")), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Duplicados_ReutilizanLaCursada_YRechazanElCodigoRepetido()
    {
        var admin = await AdminAsync();
        var ciclo = await CrearCicloAsync();
        var materia = await CrearMateriaAsync();
        var codigo = $"K-{Sufijo()}";
        await CrearComisionAsync(CuerpoDeComision(ciclo, materia.Id, codigo: codigo));
        var otra = await CrearComisionAsync(CuerpoDeComision(ciclo, materia.Id));

        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Post, "/api/comisiones",
            CuerpoDeComision(ciclo, materia.Id, codigo: codigo.ToLowerInvariant())), HttpStatusCode.Conflict);
        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Put, $"/api/comisiones/{otra.Id}",
            CuerpoDeComision(ciclo, materia.Id, codigo: codigo)), HttpStatusCode.Conflict);
        // El mismo código en otro período es válido.
        await CrearComisionAsync(CuerpoDeComision(ciclo, materia.Id, periodoId: ciclo.Segundo, codigo: codigo));

        Assert.Equal(2, await ConDbAsync(db => db.Cursadas.CountAsync(c => c.MateriaId == materia.Id)));
    }

    [Fact]
    public async Task Concurrencia_CreaUnaSolaCursada_YUnSoloCodigo()
    {
        var admin = await AdminAsync();
        var ciclo = await CrearCicloAsync();
        var materia = await CrearMateriaAsync();

        var distintos = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => EnviarAsync(admin, HttpMethod.Post, "/api/comisiones", CuerpoDeComision(ciclo, materia.Id))));
        Assert.All(distintos, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.Equal(1, await ConDbAsync(db => db.Cursadas.CountAsync(c => c.MateriaId == materia.Id)));

        var codigo = $"K-{Sufijo()}";
        var iguales = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => EnviarAsync(admin, HttpMethod.Post,
            "/api/comisiones", CuerpoDeComision(ciclo, materia.Id, periodoId: ciclo.Segundo, codigo: codigo))));
        Assert.Equal(1, iguales.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(7, iguales.Count(r => r.StatusCode == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Concurrencia_MismaAulaYHorario_SoloUnaQuedaAsignada()
    {
        var admin = await AdminAsync();
        var ciclo = await CrearCicloAsync();
        var aula = await CrearAulaAsync();
        var materias = new List<int>();
        for (var i = 0; i < 6; i++)
        {
            materias.Add((await CrearMateriaAsync()).Id);
        }

        var respuestas = await Task.WhenAll(materias.Select(id => EnviarAsync(admin, HttpMethod.Post, "/api/comisiones",
            CuerpoDeComision(ciclo, id, asignaciones: new[] { Horario(aula.Id) }))));

        Assert.Equal(1, respuestas.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(5, respuestas.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1, await ConDbAsync(db => db.AsignacionesEspacio.CountAsync(a => a.EspacioId == aula.Id)));
    }

    [Fact]
    public async Task Cruces_CuatrimestresCompartenAula_YLaAnualOcupaAmbos_EnCicloEnPreparacion()
    {
        var admin = await AdminAsync();
        var ciclo = await CrearCicloAsync();
        var aula = await CrearAulaAsync();
        var otraAula = await CrearAulaAsync();
        async Task<HttpResponseMessage> Cargar(int periodo, int espacioId) => await EnviarAsync(admin, HttpMethod.Post,
            "/api/comisiones", CuerpoDeComision(ciclo, (await CrearMateriaAsync()).Id, periodo, asignaciones: new[] { Horario(espacioId) }));

        Assert.Equal(HttpStatusCode.Created, (await Cargar(ciclo.Primero, aula.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Cargar(ciclo.Segundo, aula.Id)).StatusCode);
        await ProblemaAsync(await Cargar(ciclo.Anual, aula.Id), HttpStatusCode.Conflict);

        Assert.Equal(HttpStatusCode.Created, (await Cargar(ciclo.Anual, otraAula.Id)).StatusCode);
        await ProblemaAsync(await Cargar(ciclo.Primero, otraAula.Id), HttpStatusCode.Conflict);
        await ProblemaAsync(await Cargar(ciclo.Segundo, otraAula.Id), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Capacidad_SeExigeAlAsignar_YElDatoValidoQueLaSuperaQuedaVisible()
    {
        var admin = await AdminAsync();
        var ciclo = await CrearCicloAsync();
        var materia = await CrearMateriaAsync();
        var aula = await CrearAulaAsync(capacidad: 30);
        var chica = await CrearAulaAsync(capacidad: 10);
        var comision = await CrearComisionAsync(CuerpoDeComision(ciclo, materia.Id, asignaciones: new[] { Horario(aula.Id) }));
        var asignacion = comision.Asignaciones[0];

        var excedida = await LeerAsync<ComisionListadoDto>(await EnviarAsync(admin, HttpMethod.Put, $"/api/comisiones/{comision.Id}",
            CuerpoDeComision(ciclo, materia.Id, codigo: comision.Codigo, inscriptos: 45)));
        Assert.True(excedida.CapacidadExcedida);
        Assert.True(excedida.Asignaciones[0].CapacidadExcedida);

        var url = $"/api/comisiones/{comision.Id}/asignaciones/{asignacion.Id}";
        // Corregir el horario en la misma aula se permite aunque esté excedida.
        Assert.Equal(HttpStatusCode.OK, (await EnviarAsync(admin, HttpMethod.Put, url, Horario(aula.Id, "Tuesday"))).StatusCode);
        var detalle = await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Put, url, Horario(chica.Id)), HttpStatusCode.Conflict);
        Assert.Contains("capacidad", detalle);
    }

    [Fact]
    public async Task Responsable_SoloSuDepartamento_YNoTocaAulasDeOtro()
    {
        var responsable = await ResponsableAsync();
        var secretaria = await SecretariaAsync();
        var ciclo = await CrearCicloAsync();
        var propia = await CrearMateriaAsync();
        var ajena = await CrearMateriaAsync(DeptoBasicas);
        var aulaAjena = await CrearAulaAsync(DeptoBasicas);

        await ProblemaAsync(await EnviarAsync(responsable, HttpMethod.Post, "/api/comisiones",
            CuerpoDeComision(ciclo, ajena.Id)), HttpStatusCode.Forbidden);
        await ProblemaAsync(await EnviarAsync(responsable, HttpMethod.Post, "/api/comisiones",
            CuerpoDeComision(ciclo, propia.Id, asignaciones: new[] { Horario(aulaAjena.Id) })), HttpStatusCode.Forbidden);
        await ProblemaAsync(await EnviarAsync(responsable, HttpMethod.Get, $"/api/comisiones?departamentoId={DeptoBasicas}"),
            HttpStatusCode.Forbidden);
        await ProblemaAsync(await EnviarAsync(await DocenteAsync(), HttpMethod.Get, $"/api/comisiones?departamentoId={DeptoSistemas}"),
            HttpStatusCode.Forbidden);
        await ProblemaAsync(await EnviarAsync(await DocenteAsync(), HttpMethod.Post, "/api/comisiones",
            CuerpoDeComision(ciclo, propia.Id)), HttpStatusCode.Forbidden);

        var comision = await CrearComisionAsync(CuerpoDeComision(ciclo, propia.Id), responsable);
        var asignada = await LeerAsync<AsignacionComisionDto>(await EnviarAsync(secretaria, HttpMethod.Post,
            $"/api/comisiones/{comision.Id}/asignaciones", Horario(aulaAjena.Id)), HttpStatusCode.Created);
        var url = $"/api/comisiones/{comision.Id}";

        // Puede corregir datos si la asignación ajena no cambia.
        Assert.Equal(HttpStatusCode.OK, (await EnviarAsync(responsable, HttpMethod.Put, url, CuerpoDeComision(
            ciclo, propia.Id, codigo: comision.Codigo, inscriptos: 20,
            asignaciones: new[] { Horario(aulaAjena.Id, id: asignada.Id) }))).StatusCode);

        var prohibidos = new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Delete, url, null),
            (HttpMethod.Put, url, CuerpoDeComision(ciclo, propia.Id, codigo: comision.Codigo, asignaciones: Array.Empty<object>())),
            (HttpMethod.Put, url, CuerpoDeComision(ciclo, propia.Id, periodoId: ciclo.Segundo, codigo: comision.Codigo)),
            (HttpMethod.Delete, $"{url}/asignaciones/{asignada.Id}", null),
            (HttpMethod.Put, $"{url}/asignaciones/{asignada.Id}", Horario(aulaAjena.Id, "Friday")),
            (HttpMethod.Put, url, CuerpoDeComision(ciclo, ajena.Id, codigo: comision.Codigo)),
            (HttpMethod.Get, $"{url}/historial-asignaciones", null)
        };
        foreach (var (metodo, destino, cuerpo) in prohibidos)
        {
            await ProblemaAsync(await EnviarAsync(responsable, metodo, destino, cuerpo), HttpStatusCode.Forbidden);
        }

        Assert.Equal(1, await ConDbAsync(db => db.AsignacionesEspacio.CountAsync(a => a.ComisionId == comision.Id)));
    }

    [Fact]
    public async Task Eliminar_AntesDelInicio_BorraTodo_YQuedaRegistradoQuienYCuando()
    {
        var secretaria = await SecretariaAsync();
        var ciclo = await CrearCicloAsync();
        var materia = await CrearMateriaAsync();
        var aula = await CrearAulaAsync();
        var comision = await CrearComisionAsync(
            CuerpoDeComision(ciclo, materia.Id, asignaciones: new[] { Horario(aula.Id) }), await ResponsableAsync());

        Assert.Equal(HttpStatusCode.NoContent,
            (await EnviarAsync(secretaria, HttpMethod.Delete, $"/api/comisiones/{comision.Id}")).StatusCode);

        Assert.False(await ConDbAsync(db => db.Comisiones.AnyAsync(c => c.Id == comision.Id)));
        Assert.False(await ConDbAsync(db => db.AsignacionesEspacio.AnyAsync(a => a.ComisionId == comision.Id)));
        var evento = await ConDbAsync(db => db.Auditorias.SingleAsync(
            a => a.Accion == "EliminarComision" && a.EntidadId == comision.Id.ToString()));
        Assert.Equal("secretaria@facultad.edu.ar", evento.UsuarioEmail);
        Assert.Contains(aula.Codigo, evento.Detalle);

        // El historial sigue disponible aunque la comisión y sus asignaciones ya no existan.
        var historial = await LeerAsync<List<HistorialAsignacionDto>>(
            await EnviarAsync(secretaria, HttpMethod.Get, $"/api/comisiones/{comision.Id}/historial-asignaciones"));
        Assert.Equal(new[] { "AsignarEspacioComision", "QuitarEspacioComision" }, historial.Select(h => h.Accion));
        Assert.Equal(("SecretariaAcademica", true), (historial[1].Rol, historial[1].UsuarioNombre != null));
        await ProblemaAsync(await EnviarAsync(secretaria, HttpMethod.Get, "/api/comisiones/999999/historial-asignaciones"),
            HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Eliminar_ConPeriodoIniciadoOConCursantes_Devuelve409SinModificar()
    {
        var admin = await AdminAsync();
        var ciclo = await CrearCicloAsync();
        var materia = await CrearMateriaAsync();
        var aula = await CrearAulaAsync();
        var comision = await CrearComisionAsync(CuerpoDeComision(ciclo, materia.Id, asignaciones: new[] { Horario(aula.Id) }));
        var url = $"/api/comisiones/{comision.Id}";

        using var primerDia = ClienteConReloj(ciclo.Reloj(3, 1));
        var iniciado = await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Delete, url, cliente: primerDia), HttpStatusCode.Conflict);
        Assert.Contains("ya comenzó", iniciado);

        await ConDbAsync(async db =>
        {
            db.HistorialesMatricula.Add(new HistorialMatricula
            {
                ComisionId = comision.Id, CantidadCursantes = 0, FechaDato = new DateOnly(2026, 5, 10)
            });
            return await db.SaveChangesAsync();
        });
        var conCursantes = await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Delete, url), HttpStatusCode.Conflict);
        Assert.Contains("cursantes", conCursantes);
        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Put, url,
            CuerpoDeComision(ciclo, materia.Id, periodoId: ciclo.Segundo, codigo: comision.Codigo)), HttpStatusCode.Conflict);

        Assert.Equal(1, await ConDbAsync(db => db.AsignacionesEspacio.CountAsync(a => a.ComisionId == comision.Id)));
        Assert.Equal(1, await ConDbAsync(db => db.HistorialesMatricula.CountAsync(h => h.ComisionId == comision.Id)));
    }

    [Fact]
    public async Task CambiarPeriodo_AntesDelInicioRevalida_YDespuesDelInicioSeRechaza()
    {
        var admin = await AdminAsync();
        var ciclo = await CrearCicloAsync();
        var materia = await CrearMateriaAsync();
        var aula = await CrearAulaAsync();
        var comision = await CrearComisionAsync(CuerpoDeComision(ciclo, materia.Id, asignaciones: new[] { Horario(aula.Id) }));
        await CrearComisionAsync(CuerpoDeComision(ciclo, (await CrearMateriaAsync()).Id, ciclo.Segundo,
            asignaciones: new[] { Horario(aula.Id) }));
        var url = $"/api/comisiones/{comision.Id}";
        var alAnual = CuerpoDeComision(ciclo, materia.Id, ciclo.Anual, comision.Codigo);

        await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Put, url, alAnual), HttpStatusCode.Conflict);

        using var enCurso = ClienteConReloj(ciclo.Reloj(4, 15));
        var detalle = await ProblemaAsync(await EnviarAsync(admin, HttpMethod.Put, url, alAnual, enCurso), HttpStatusCode.Conflict);
        Assert.Contains("ya comenzó", detalle);
    }

    [Fact]
    public async Task Historial_RegistraQuienAsignoCambioYQuito_ConValoresAnteriores()
    {
        var admin = await AdminAsync();
        var responsable = await ResponsableAsync();
        var ciclo = await CrearCicloAsync();
        var materia = await CrearMateriaAsync();
        var aula = await CrearAulaAsync();
        var segunda = await CrearAulaAsync();
        var comision = await CrearComisionAsync(CuerpoDeComision(ciclo, materia.Id));
        var url = $"/api/comisiones/{comision.Id}/asignaciones";

        var asignada = await LeerAsync<AsignacionComisionDto>(
            await EnviarAsync(responsable, HttpMethod.Post, url, Horario(aula.Id)), HttpStatusCode.Created);
        await LeerAsync<AsignacionComisionDto>(
            await EnviarAsync(admin, HttpMethod.Put, $"{url}/{asignada.Id}", Horario(segunda.Id)));
        Assert.Equal(HttpStatusCode.NoContent,
            (await EnviarAsync(responsable, HttpMethod.Delete, $"{url}/{asignada.Id}")).StatusCode);

        var historial = await LeerAsync<List<HistorialAsignacionDto>>(await EnviarAsync(await SecretariaAsync(),
            HttpMethod.Get, $"/api/comisiones/{comision.Id}/historial-asignaciones"));

        Assert.Equal(new[] { "AsignarEspacioComision", "ReasignarEspacioComision", "QuitarEspacioComision" },
            historial.Select(h => h.Accion));
        Assert.Equal(new[] { "ResponsableEspacio", "Administrador", "ResponsableEspacio" }, historial.Select(h => h.Rol));
        Assert.Contains(aula.Codigo, historial[1].Detalle);
        Assert.Contains(segunda.Codigo, historial[1].Detalle);
    }
}
