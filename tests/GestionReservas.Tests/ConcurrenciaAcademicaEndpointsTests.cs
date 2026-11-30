using System.Net;
using GestionReservas.Application.Features.Comisiones.DTOs;
using GestionReservas.Domain.Entities;
using GestionReservas.Domain.Enums;
using GestionReservas.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace GestionReservas.Tests;

/// <summary>
/// Cruces forzados entre operaciones académicas. En cada prueba la primera operación queda detenida antes de
/// confirmar y la segunda tiene que esperarla; después se verifica que el resultado equivalga a ejecutarlas
/// una detrás de la otra. Se prueban en los dos órdenes cuando el resultado depende del orden.
/// </summary>
public class ConcurrenciaAcademicaEndpointsTests : AcademicoTestBase
{
    public ConcurrenciaAcademicaEndpointsTests(CustomWebApplicationFactory factory) : base(factory)
    {
    }

    private sealed record Escenario(CicloDePrueba Ciclo, Espacio Aula, int MateriaId)
    {
        /// <summary>Un lunes del 1er cuatrimestre.</summary>
        public DateOnly Lunes => Ciclo.Fecha(5, 10);
    }

    private async Task<Escenario> PrepararAsync(int capacidad = 60) =>
        new(await CrearCicloAsync(), await CrearAulaAsync(capacidad: capacidad), (await CrearMateriaAsync()).Id);

    private async Task<ComisionListadoDto> ComisionSinAulaAsync(Escenario e) =>
        await CrearComisionAsync(CuerpoDeComision(e.Ciclo, e.MateriaId));

    private async Task<Pedido> AdminPide(HttpMethod metodo, string url, object? cuerpo = null) =>
        new(await AdminAsync(), metodo, url, cuerpo);

    private Task<Pedido> Alta(Escenario e, int materiaId, string? codigo = null, params object[] asignaciones) =>
        AdminPide(HttpMethod.Post, "/api/comisiones",
            CuerpoDeComision(e.Ciclo, materiaId, codigo: codigo, asignaciones: asignaciones));

    private Task<Pedido> Asignar(int comisionId, int espacioId) =>
        AdminPide(HttpMethod.Post, $"/api/comisiones/{comisionId}/asignaciones", Horario(espacioId));

    private Task<Pedido> Reservar(Escenario e) =>
        AdminPide(HttpMethod.Post, "/api/reservas", CuerpoDeReserva(e.Aula.Id, e.Lunes));

    private Task<Pedido> Bloquear(Escenario e) =>
        AdminPide(HttpMethod.Post, "/api/bloqueos", CuerpoDeBloqueo(e.Aula.Id, e.Lunes));

    private Task<Pedido> Aprobar(int reservaId) =>
        AdminPide(HttpMethod.Patch, $"/api/reservas/{reservaId}", new { accion = "aprobar" });

    private Task<Pedido> CambiarAula(Escenario e, int capacidad, string estado = "Disponible") =>
        AdminPide(HttpMethod.Put, $"/api/espacios/{e.Aula.Id}", CuerpoDeEspacio(e.Aula, capacidad, estado));

    private Task<Pedido> DarDeBaja(Escenario e) => AdminPide(HttpMethod.Delete, $"/api/espacios/{e.Aula.Id}");

    private Task<Pedido> AmpliarPrimerCuatrimestre(Escenario e) => AdminPide(HttpMethod.Put,
        $"/api/ciclos-lectivos/{e.Ciclo.Id}", CuerpoDeCiclo(e.Ciclo.Anio, finPrimero: new DateOnly(e.Ciclo.Anio, 7, 30)));

    private Task<int> AsignacionesDelAulaAsync(int espacioId) =>
        ConDbAsync(db => db.AsignacionesEspacio.CountAsync(a => a.EspacioId == espacioId));

    private static void AssertEstado(HttpStatusCode esperado, HttpResponseMessage respuesta) =>
        Assert.Equal(esperado, respuesta.StatusCode);

    // ---------------- Cursada y comisión ----------------

    [Fact]
    public async Task AltasSimultaneasEnUnaCursadaNueva_LaSegundaEsperaYLaReutiliza()
    {
        var e = await PrepararAsync();

        var (primera, segunda) = await CruzarAsync(await Alta(e, e.MateriaId), await Alta(e, e.MateriaId));

        AssertEstado(HttpStatusCode.Created, primera);
        AssertEstado(HttpStatusCode.Created, segunda);
        Assert.Equal(1, await ConDbAsync(db => db.Cursadas.CountAsync(c => c.MateriaId == e.MateriaId)));
    }

    [Fact]
    public async Task AltasSimultaneasConElMismoCodigo_LaSegundaEsperaYRecibeElMensajeDeDuplicado()
    {
        var e = await PrepararAsync();
        await ComisionSinAulaAsync(e); // La cursada ya existe antes del cruce.
        var codigo = $"K-{Sufijo()}";

        var (primera, segunda) = await CruzarAsync(await Alta(e, e.MateriaId, codigo), await Alta(e, e.MateriaId, codigo));

        AssertEstado(HttpStatusCode.Created, primera);
        // No alcanza con el 409 genérico del índice único: el detalle debe decir qué está repetido.
        Assert.Equal($"Ya existe la comisión '{codigo}' en esa materia y período.",
            await ProblemaAsync(segunda, HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task HorariosSuperpuestosEnLaMismaComision_ElSegundoEsperaYSeRechaza()
    {
        var e = await PrepararAsync();
        var otraAula = await CrearAulaAsync();
        var comision = await ComisionSinAulaAsync(e);

        // Son aulas distintas: el bloqueo por espacio no alcanza para serializarlas.
        var (primera, segunda) = await CruzarAsync(await Asignar(comision.Id, e.Aula.Id), await Asignar(comision.Id, otraAula.Id));

        AssertEstado(HttpStatusCode.Created, primera);
        Assert.Contains("otro horario", await ProblemaAsync(segunda, HttpStatusCode.Conflict));
        Assert.Equal(1, await ConDbAsync(db => db.AsignacionesEspacio.CountAsync(a => a.ComisionId == comision.Id)));
    }

    [Fact]
    public async Task EliminarMientrasSeAsigna_Espera_YTambienRegistraElAulaRecienAsignada()
    {
        var e = await PrepararAsync();
        var comision = await ComisionSinAulaAsync(e);

        var (asignacion, borrado) = await CruzarAsync(await Asignar(comision.Id, e.Aula.Id),
            await AdminPide(HttpMethod.Delete, $"/api/comisiones/{comision.Id}"));

        AssertEstado(HttpStatusCode.Created, asignacion);
        AssertEstado(HttpStatusCode.NoContent, borrado);
        Assert.Equal(0, await AsignacionesDelAulaAsync(e.Aula.Id));
        var historial = await LeerAsync<List<HistorialAsignacionDto>>(await EnviarAsync(await AdminAsync(),
            HttpMethod.Get, $"/api/comisiones/{comision.Id}/historial-asignaciones"));
        Assert.Equal(new[] { "AsignarEspacioComision", "QuitarEspacioComision" }, historial.Select(h => h.Accion));
    }

    [Fact]
    public async Task AsignarMientrasSeElimina_Espera_YNoEncuentraLaComision()
    {
        var e = await PrepararAsync();
        var comision = await ComisionSinAulaAsync(e);

        var (borrado, asignacion) = await CruzarAsync(
            await AdminPide(HttpMethod.Delete, $"/api/comisiones/{comision.Id}"), await Asignar(comision.Id, e.Aula.Id));

        AssertEstado(HttpStatusCode.NoContent, borrado);
        await ProblemaAsync(asignacion, HttpStatusCode.NotFound);
        Assert.Equal(0, await AsignacionesDelAulaAsync(e.Aula.Id));
    }

    [Fact]
    public async Task AsignarMientrasLaComisionCambiaDeCiclo_Espera_YPideReintentar()
    {
        var e = await PrepararAsync();
        var comision = await ComisionSinAulaAsync(e);
        var destino = await CrearCicloAsync();

        var (cambio, asignacion) = await CruzarAsync(
            await AdminPide(HttpMethod.Put, $"/api/comisiones/{comision.Id}",
                CuerpoDeComision(destino, e.MateriaId, codigo: comision.Codigo)),
            await Asignar(comision.Id, e.Aula.Id));

        AssertEstado(HttpStatusCode.OK, cambio);
        Assert.Contains("cambió mientras se procesaba", await ProblemaAsync(asignacion, HttpStatusCode.Conflict));
        Assert.Equal(0, await AsignacionesDelAulaAsync(e.Aula.Id));
    }

    // ---------------- Permisos sobre el aula actual ----------------

    private async Task<(Pedido Traslado, Pedido Edicion, int ComisionId, int AulaAjenaId)> PrepararTrasladoAsync()
    {
        var e = await PrepararAsync();
        var ajena = await CrearAulaAsync(DeptoBasicas);
        var comision = await CrearComisionAsync(
            CuerpoDeComision(e.Ciclo, e.MateriaId, asignaciones: new[] { Horario(e.Aula.Id) }));
        var url = $"/api/comisiones/{comision.Id}/asignaciones/{comision.Asignaciones[0].Id}";
        return (
            new Pedido(await SecretariaAsync(), HttpMethod.Put, url, Horario(ajena.Id)),
            new Pedido(await ResponsableAsync(), HttpMethod.Put, url, Horario(e.Aula.Id, "Tuesday")),
            comision.Id, ajena.Id);
    }

    private Task<int> AulaDeAsync(int comisionId) => ConDbAsync(db => db.AsignacionesEspacio
        .Where(a => a.ComisionId == comisionId).Select(a => a.EspacioId).SingleAsync());

    [Fact]
    public async Task ElResponsableEditaMientrasSecretariaTrasladaElAula_Espera_YPierdeElPermiso()
    {
        var (traslado, edicion, comisionId, aulaAjena) = await PrepararTrasladoAsync();

        var (deSecretaria, delResponsable) = await CruzarAsync(traslado, edicion);

        AssertEstado(HttpStatusCode.OK, deSecretaria);
        Assert.Contains("otro departamento", await ProblemaAsync(delResponsable, HttpStatusCode.Forbidden));
        Assert.Equal(aulaAjena, await AulaDeAsync(comisionId));
    }

    [Fact]
    public async Task SecretariaTrasladaMientrasElResponsableEdita_Espera_YPrevaleceElTraslado()
    {
        var (traslado, edicion, comisionId, aulaAjena) = await PrepararTrasladoAsync();

        var (delResponsable, deSecretaria) = await CruzarAsync(edicion, traslado);

        AssertEstado(HttpStatusCode.OK, delResponsable);
        AssertEstado(HttpStatusCode.OK, deSecretaria);
        Assert.Equal(aulaAjena, await AulaDeAsync(comisionId));
    }

    // ---------------- Un mismo espacio ----------------

    [Fact]
    public async Task DosComisionesEnLaMismaAula_LaSegundaEsperaYSeRechaza()
    {
        var e = await PrepararAsync();
        var otraMateria = (await CrearMateriaAsync()).Id;

        var (primera, segunda) = await CruzarAsync(
            await Alta(e, e.MateriaId, null, Horario(e.Aula.Id)), await Alta(e, otraMateria, null, Horario(e.Aula.Id)));

        AssertEstado(HttpStatusCode.Created, primera);
        Assert.Contains("ya tiene una comisión", await ProblemaAsync(segunda, HttpStatusCode.Conflict));
        Assert.Equal(1, await AsignacionesDelAulaAsync(e.Aula.Id));
    }

    [Fact]
    public async Task ReservarMientrasSeAsigna_EsperaYSeRechaza()
    {
        var e = await PrepararAsync();
        var comision = await ComisionSinAulaAsync(e);

        var (asignacion, reserva) = await CruzarAsync(await Asignar(comision.Id, e.Aula.Id), await Reservar(e));

        AssertEstado(HttpStatusCode.Created, asignacion);
        Assert.Contains("en preparación", await ProblemaAsync(reserva, HttpStatusCode.Conflict));
        Assert.False(await ConDbAsync(db => db.Reservas.AnyAsync(r => r.EspacioId == e.Aula.Id)));
    }

    [Fact]
    public async Task AsignarMientrasSeReserva_EsperaYSeRechaza()
    {
        var e = await PrepararAsync();
        var comision = await ComisionSinAulaAsync(e);

        var (reserva, asignacion) = await CruzarAsync(await Reservar(e), await Asignar(comision.Id, e.Aula.Id));

        AssertEstado(HttpStatusCode.Created, reserva);
        Assert.Contains("reserva o bloqueo", await ProblemaAsync(asignacion, HttpStatusCode.Conflict));
        Assert.Equal(0, await AsignacionesDelAulaAsync(e.Aula.Id));
    }

    [Fact]
    public async Task BloquearMientrasSeAsigna_EsperaYSeRechaza()
    {
        var e = await PrepararAsync();
        var comision = await ComisionSinAulaAsync(e);

        var (asignacion, bloqueo) = await CruzarAsync(await Asignar(comision.Id, e.Aula.Id), await Bloquear(e));

        AssertEstado(HttpStatusCode.Created, asignacion);
        Assert.Contains("en preparación", await ProblemaAsync(bloqueo, HttpStatusCode.Conflict));
        Assert.False(await ConDbAsync(db => db.Bloqueos.AnyAsync(b => b.EspacioId == e.Aula.Id)));
    }

    [Fact]
    public async Task AsignarMientrasSeBloquea_EsperaYSeRechaza()
    {
        var e = await PrepararAsync();
        var comision = await ComisionSinAulaAsync(e);

        var (bloqueo, asignacion) = await CruzarAsync(await Bloquear(e), await Asignar(comision.Id, e.Aula.Id));

        AssertEstado(HttpStatusCode.Created, bloqueo);
        Assert.Contains("reserva o bloqueo", await ProblemaAsync(asignacion, HttpStatusCode.Conflict));
        Assert.Equal(0, await AsignacionesDelAulaAsync(e.Aula.Id));
    }

    [Fact]
    public async Task AprobarUnaReservaPendienteMientrasSeAsigna_EsperaYSeRechaza()
    {
        var e = await PrepararAsync();
        var comision = await ComisionSinAulaAsync(e);
        var pendiente = await InsertarReservaAsync(e.Aula.Id, e.Lunes, EstadoReserva.PendienteAprobacion);

        var (asignacion, aprobacion) = await CruzarAsync(await Asignar(comision.Id, e.Aula.Id), await Aprobar(pendiente.Id));

        AssertEstado(HttpStatusCode.Created, asignacion);
        Assert.Contains("en preparación", await ProblemaAsync(aprobacion, HttpStatusCode.Conflict));
        Assert.Equal(EstadoReserva.PendienteAprobacion,
            await ConDbAsync(db => db.Reservas.Where(r => r.Id == pendiente.Id).Select(r => r.Estado).SingleAsync()));
    }

    [Fact]
    public async Task AsignarMientrasSeApruebaUnaReserva_EsperaYSeRechaza()
    {
        var e = await PrepararAsync();
        var comision = await ComisionSinAulaAsync(e);
        var pendiente = await InsertarReservaAsync(e.Aula.Id, e.Lunes, EstadoReserva.PendienteAprobacion);

        var (aprobacion, asignacion) = await CruzarAsync(await Aprobar(pendiente.Id), await Asignar(comision.Id, e.Aula.Id));

        AssertEstado(HttpStatusCode.OK, aprobacion);
        Assert.Contains("reserva o bloqueo", await ProblemaAsync(asignacion, HttpStatusCode.Conflict));
        Assert.Equal(0, await AsignacionesDelAulaAsync(e.Aula.Id));
    }

    // ---------------- Protección del espacio ----------------

    private Task<bool> EstaDeBajaAsync(int espacioId) =>
        ConDbAsync(db => db.Espacios.AnyAsync(x => x.Id == espacioId && x.FechaBaja != null));

    [Fact]
    public async Task DarDeBajaMientrasSeAsigna_EsperaYSeRechaza()
    {
        var e = await PrepararAsync();
        var comision = await ComisionSinAulaAsync(e);

        var (asignacion, baja) = await CruzarAsync(await Asignar(comision.Id, e.Aula.Id), await DarDeBaja(e));

        AssertEstado(HttpStatusCode.Created, asignacion);
        Assert.Contains("comisiones con clases", await ProblemaAsync(baja, HttpStatusCode.Conflict));
        Assert.False(await EstaDeBajaAsync(e.Aula.Id));
    }

    [Fact]
    public async Task AsignarMientrasSeDaDeBaja_EsperaYNoEncuentraElEspacio()
    {
        var e = await PrepararAsync();
        var comision = await ComisionSinAulaAsync(e);

        var (baja, asignacion) = await CruzarAsync(await DarDeBaja(e), await Asignar(comision.Id, e.Aula.Id));

        AssertEstado(HttpStatusCode.NoContent, baja);
        await ProblemaAsync(asignacion, HttpStatusCode.NotFound);
        Assert.Equal(0, await AsignacionesDelAulaAsync(e.Aula.Id));
    }

    [Fact]
    public async Task ReducirCapacidadMientrasSeAsigna_EsperaYSeRechaza()
    {
        var e = await PrepararAsync(capacidad: 60);
        var comision = await ComisionSinAulaAsync(e); // 30 inscriptos

        var (asignacion, reduccion) = await CruzarAsync(await Asignar(comision.Id, e.Aula.Id), await CambiarAula(e, 20));

        AssertEstado(HttpStatusCode.Created, asignacion);
        Assert.Contains("requieren 30", await ProblemaAsync(reduccion, HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task AsignarMientrasSeReduceLaCapacidad_EsperaYSeRechaza()
    {
        var e = await PrepararAsync(capacidad: 60);
        var comision = await ComisionSinAulaAsync(e);

        var (reduccion, asignacion) = await CruzarAsync(await CambiarAula(e, 20), await Asignar(comision.Id, e.Aula.Id));

        AssertEstado(HttpStatusCode.OK, reduccion);
        Assert.Contains("capacidad para 20", await ProblemaAsync(asignacion, HttpStatusCode.Conflict));
        Assert.Equal(0, await AsignacionesDelAulaAsync(e.Aula.Id));
    }

    [Fact]
    public async Task PonerFueraDeServicioMientrasSeAsigna_EsperaYSeRechaza()
    {
        var e = await PrepararAsync();
        var comision = await ComisionSinAulaAsync(e);

        var (asignacion, cambio) = await CruzarAsync(
            await Asignar(comision.Id, e.Aula.Id), await CambiarAula(e, 60, "FueraDeServicio"));

        AssertEstado(HttpStatusCode.Created, asignacion);
        Assert.Contains("Fuera de Servicio", await ProblemaAsync(cambio, HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task AsignarMientrasPasaAFueraDeServicio_EsperaYSeRechaza()
    {
        var e = await PrepararAsync();
        var comision = await ComisionSinAulaAsync(e);

        var (cambio, asignacion) = await CruzarAsync(
            await CambiarAula(e, 60, "FueraDeServicio"), await Asignar(comision.Id, e.Aula.Id));

        AssertEstado(HttpStatusCode.OK, cambio);
        Assert.Contains("no está disponible", await ProblemaAsync(asignacion, HttpStatusCode.Conflict));
        Assert.Equal(0, await AsignacionesDelAulaAsync(e.Aula.Id));
    }

    // ---------------- Reubicación y anulación ----------------

    /// <summary>Comisión asignada al aula del escenario, más un aula de destino. El corte es el lunes del escenario.</summary>
    private async Task<(Escenario E, ComisionListadoDto Comision, Espacio Destino)> PrepararReubicacionAsync()
    {
        var e = await PrepararAsync();
        var comision = await CrearComisionAsync(
            CuerpoDeComision(e.Ciclo, e.MateriaId, asignaciones: new[] { Horario(e.Aula.Id) }));
        return (e, comision, await CrearAulaAsync());
    }

    private Task<Pedido> Reubicar(Escenario e, ComisionListadoDto comision, int destinoId) => AdminPide(HttpMethod.Post,
        $"/api/comisiones/{comision.Id}/asignaciones/{comision.Asignaciones[0].Id}/reubicaciones",
        new { vigenteDesde = e.Lunes, espacioId = destinoId });

    private Task<Pedido> ReservarEn(int espacioId, DateOnly fecha) =>
        AdminPide(HttpMethod.Post, "/api/reservas", CuerpoDeReserva(espacioId, fecha));

    private Task<int> FilasDeComisionAsync(int comisionId) =>
        ConDbAsync(db => db.AsignacionesEspacio.CountAsync(a => a.ComisionId == comisionId));

    [Fact]
    public async Task ReservarElDestinoMientrasSeReubica_EsperaYSeRechaza()
    {
        var (e, comision, destino) = await PrepararReubicacionAsync();

        var (reubicacion, reserva) = await CruzarAsync(
            await Reubicar(e, comision, destino.Id), await ReservarEn(destino.Id, e.Lunes));

        AssertEstado(HttpStatusCode.Created, reubicacion);
        Assert.Contains("en preparación", await ProblemaAsync(reserva, HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task ReubicarMientrasSeReservaElDestino_EsperaYSeRechaza()
    {
        var (e, comision, destino) = await PrepararReubicacionAsync();

        var (reserva, reubicacion) = await CruzarAsync(
            await ReservarEn(destino.Id, e.Lunes), await Reubicar(e, comision, destino.Id));

        AssertEstado(HttpStatusCode.Created, reserva);
        Assert.Contains("reserva o bloqueo", await ProblemaAsync(reubicacion, HttpStatusCode.Conflict));
        Assert.Equal(1, await FilasDeComisionAsync(comision.Id));
    }

    [Fact]
    public async Task ReservarElAulaQueSeDejaMientrasSeReubica_Espera_YLaEncuentraLibre()
    {
        var (e, comision, destino) = await PrepararReubicacionAsync();

        var (reubicacion, reserva) = await CruzarAsync(
            await Reubicar(e, comision, destino.Id), await ReservarEn(e.Aula.Id, e.Lunes));

        AssertEstado(HttpStatusCode.Created, reubicacion);
        AssertEstado(HttpStatusCode.Created, reserva);
    }

    [Fact]
    public async Task DosReubicacionesDeLaMismaAsignacion_LaSegundaEsperaYSeRechaza()
    {
        var (e, comision, destino) = await PrepararReubicacionAsync();
        var otro = await CrearAulaAsync();

        var (primera, segunda) = await CruzarAsync(
            await Reubicar(e, comision, destino.Id), await Reubicar(e, comision, otro.Id));

        AssertEstado(HttpStatusCode.Created, primera);
        Assert.Contains("rige hasta", await ProblemaAsync(segunda, HttpStatusCode.Conflict));
        Assert.Equal(2, await FilasDeComisionAsync(comision.Id));
    }

    private Task<Pedido> AcortarPrimerCuatrimestreAntesDelCorte(Escenario e) => AdminPide(HttpMethod.Put,
        $"/api/ciclos-lectivos/{e.Ciclo.Id}", CuerpoDeCiclo(e.Ciclo.Anio, finPrimero: e.Lunes.AddDays(-1)));

    [Fact]
    public async Task ReubicarMientrasSeAcortaElPeriodo_Espera_YUsaLasFechasNuevas()
    {
        var (e, comision, destino) = await PrepararReubicacionAsync();

        var (cambio, reubicacion) = await CruzarAsync(
            await AcortarPrimerCuatrimestreAntesDelCorte(e), await Reubicar(e, comision, destino.Id));

        AssertEstado(HttpStatusCode.OK, cambio);
        Assert.Contains("rige hasta", await ProblemaAsync(reubicacion, HttpStatusCode.Conflict));
        Assert.Equal(1, await FilasDeComisionAsync(comision.Id));
    }

    [Fact]
    public async Task AcortarElPeriodoMientrasSeReubica_Espera_YNoDejaElTramoAfuera()
    {
        var (e, comision, destino) = await PrepararReubicacionAsync();

        var (reubicacion, cambio) = await CruzarAsync(
            await Reubicar(e, comision, destino.Id), await AcortarPrimerCuatrimestreAntesDelCorte(e));

        AssertEstado(HttpStatusCode.Created, reubicacion);
        Assert.Contains("reubicación fuera de su período", await ProblemaAsync(cambio, HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task ReubicarMientrasSeCarganCursantes_Espera_YUsaLaCantidadNueva()
    {
        var (e, comision, _) = await PrepararReubicacionAsync();
        var chica = await CrearAulaAsync(capacidad: 20);
        var url = $"/api/comisiones/{comision.Id}/cursantes";
        Assert.Equal(HttpStatusCode.Created, (await EnviarAsync(await AdminAsync(), HttpMethod.Post, url,
            new { cantidad = 15, fechaDato = new DateOnly(2026, 1, 5) })).StatusCode);

        var (carga, reubicacion) = await CruzarAsync(
            await AdminPide(HttpMethod.Post, url, new { cantidad = 25, fechaDato = new DateOnly(2026, 1, 6) }),
            await Reubicar(e, comision, chica.Id));

        AssertEstado(HttpStatusCode.Created, carga);
        Assert.Contains("requiere 25", await ProblemaAsync(reubicacion, HttpStatusCode.Conflict));
    }

    /// <summary>Deja hecha la reubicación y devuelve el pedido que la anula, que recupera el aula del escenario.</summary>
    private async Task<(Escenario E, int ComisionId, Pedido Anulacion)> PrepararAnulacionAsync()
    {
        var (e, comision, destino) = await PrepararReubicacionAsync();
        var pedido = await Reubicar(e, comision, destino.Id);
        var resultado = await LeerAsync<ReubicacionDto>(
            await EnviarAsync(pedido.Token, pedido.Metodo, pedido.Url, pedido.Cuerpo), HttpStatusCode.Created);
        return (e, comision.Id, await AdminPide(HttpMethod.Delete,
            $"/api/comisiones/{comision.Id}/asignaciones/{resultado.Nueva.Id}"));
    }

    [Fact]
    public async Task ReservarElAulaAnteriorMientrasSeAnula_EsperaYSeRechaza()
    {
        var (e, _, anulacion) = await PrepararAnulacionAsync();

        var (anulada, reserva) = await CruzarAsync(anulacion, await ReservarEn(e.Aula.Id, e.Lunes));

        AssertEstado(HttpStatusCode.NoContent, anulada);
        Assert.Contains("en preparación", await ProblemaAsync(reserva, HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task AnularMientrasSeReservaElAulaAnterior_EsperaYSeRechaza()
    {
        var (e, comisionId, anulacion) = await PrepararAnulacionAsync();

        var (reserva, anulada) = await CruzarAsync(await ReservarEn(e.Aula.Id, e.Lunes), anulacion);

        AssertEstado(HttpStatusCode.Created, reserva);
        Assert.Contains("reserva o bloqueo", await ProblemaAsync(anulada, HttpStatusCode.Conflict));
        Assert.Equal(2, await FilasDeComisionAsync(comisionId));
    }

    // ---------------- Ciclo y materia ----------------

    private Task<DateOnly> FinDelPrimerCuatrimestreAsync(Escenario e) =>
        ConDbAsync(db => db.PeriodosLectivos.Where(p => p.Id == e.Ciclo.Primero).Select(p => p.FechaFin).SingleAsync());

    [Fact]
    public async Task AmpliarUnPeriodoMientrasSeAsigna_Espera_YDetectaElCruce()
    {
        var e = await PrepararAsync();
        var comision = await ComisionSinAulaAsync(e);
        // Hoy queda fuera del período, así que la asignación es válida hasta que este se amplíe.
        await InsertarReservaAsync(e.Aula.Id, e.Ciclo.Fecha(7, 15));

        var (asignacion, ampliacion) = await CruzarAsync(
            await Asignar(comision.Id, e.Aula.Id), await AmpliarPrimerCuatrimestre(e));

        AssertEstado(HttpStatusCode.Created, asignacion);
        Assert.Contains("generan cruces", await ProblemaAsync(ampliacion, HttpStatusCode.Conflict));
        Assert.Equal(new DateOnly(e.Ciclo.Anio, 7, 9), await FinDelPrimerCuatrimestreAsync(e));
    }

    [Fact]
    public async Task AsignarMientrasSeAmpliaUnPeriodo_Espera_YUsaLasFechasNuevas()
    {
        var e = await PrepararAsync();
        var comision = await ComisionSinAulaAsync(e);
        await InsertarReservaAsync(e.Aula.Id, e.Ciclo.Fecha(7, 15));

        var (ampliacion, asignacion) = await CruzarAsync(
            await AmpliarPrimerCuatrimestre(e), await Asignar(comision.Id, e.Aula.Id));

        AssertEstado(HttpStatusCode.OK, ampliacion);
        Assert.Contains("reserva o bloqueo", await ProblemaAsync(asignacion, HttpStatusCode.Conflict));
        Assert.Equal(0, await AsignacionesDelAulaAsync(e.Aula.Id));
    }

    [Fact]
    public async Task ReservarMientrasSeAmpliaUnPeriodoConComisiones_Espera_YSeRechaza()
    {
        var e = await PrepararAsync();
        await CrearComisionAsync(CuerpoDeComision(e.Ciclo, e.MateriaId, asignaciones: new[] { Horario(e.Aula.Id) }));
        var fueraDelPeriodo = e.Ciclo.Fecha(7, 15);

        var (ampliacion, reserva) = await CruzarAsync(await AmpliarPrimerCuatrimestre(e),
            await AdminPide(HttpMethod.Post, "/api/reservas", CuerpoDeReserva(e.Aula.Id, fueraDelPeriodo)));

        AssertEstado(HttpStatusCode.OK, ampliacion);
        Assert.Contains("en preparación", await ProblemaAsync(reserva, HttpStatusCode.Conflict));
        Assert.False(await ConDbAsync(db => db.Reservas.AnyAsync(r => r.EspacioId == e.Aula.Id)));
    }

    [Fact]
    public async Task AmpliarUnPeriodoConComisionesMientrasSeReserva_Espera_YDetectaElCruce()
    {
        var e = await PrepararAsync();
        await CrearComisionAsync(CuerpoDeComision(e.Ciclo, e.MateriaId, asignaciones: new[] { Horario(e.Aula.Id) }));

        var (reserva, ampliacion) = await CruzarAsync(
            await AdminPide(HttpMethod.Post, "/api/reservas", CuerpoDeReserva(e.Aula.Id, e.Ciclo.Fecha(7, 15))),
            await AmpliarPrimerCuatrimestre(e));

        AssertEstado(HttpStatusCode.Created, reserva);
        Assert.Contains("generan cruces", await ProblemaAsync(ampliacion, HttpStatusCode.Conflict));
        Assert.Equal(new DateOnly(e.Ciclo.Anio, 7, 9), await FinDelPrimerCuatrimestreAsync(e));
    }

    [Fact]
    public async Task CrearUnaComisionMientrasSeAmpliaSuPeriodo_Espera_YUsaLasFechasNuevas()
    {
        var e = await PrepararAsync();
        await InsertarReservaAsync(e.Aula.Id, e.Ciclo.Fecha(7, 15));

        var (ampliacion, alta) = await CruzarAsync(
            await AmpliarPrimerCuatrimestre(e), await Alta(e, e.MateriaId, null, Horario(e.Aula.Id)));

        AssertEstado(HttpStatusCode.OK, ampliacion);
        Assert.Contains("reserva o bloqueo", await ProblemaAsync(alta, HttpStatusCode.Conflict));
        Assert.Equal(0, await AsignacionesDelAulaAsync(e.Aula.Id));
    }

    [Fact]
    public async Task EditarUnaComisionMientrasSeAmpliaSuPeriodo_Espera_YUsaLasFechasNuevas()
    {
        var e = await PrepararAsync();
        var comision = await ComisionSinAulaAsync(e);
        await InsertarReservaAsync(e.Aula.Id, e.Ciclo.Fecha(7, 15));

        var (ampliacion, edicion) = await CruzarAsync(await AmpliarPrimerCuatrimestre(e),
            await AdminPide(HttpMethod.Put, $"/api/comisiones/{comision.Id}", CuerpoDeComision(
                e.Ciclo, e.MateriaId, codigo: comision.Codigo, asignaciones: new[] { Horario(e.Aula.Id) })));

        AssertEstado(HttpStatusCode.OK, ampliacion);
        Assert.Contains("reserva o bloqueo", await ProblemaAsync(edicion, HttpStatusCode.Conflict));
        Assert.Equal(0, await AsignacionesDelAulaAsync(e.Aula.Id));
    }

    [Fact]
    public async Task EliminarUnaComisionMientrasSeEditaSuCiclo_Espera()
    {
        var e = await PrepararAsync();
        var comision = await ComisionSinAulaAsync(e);

        // La eliminación decide según las fechas del período: no puede leerlas mientras se están cambiando.
        var (edicion, borrado) = await CruzarAsync(await AmpliarPrimerCuatrimestre(e),
            await AdminPide(HttpMethod.Delete, $"/api/comisiones/{comision.Id}"));

        AssertEstado(HttpStatusCode.OK, edicion);
        AssertEstado(HttpStatusCode.NoContent, borrado);
    }

    [Fact]
    public async Task ElResponsableCambiaLaMateriaDeUnaComisionMientrasEsaMateriaCambiaDeDepartamento_Espera_YPierdeElPermiso()
    {
        var e = await PrepararAsync();
        var comision = await ComisionSinAulaAsync(e);
        var destino = (await CrearMateriaAsync()).Id;

        var (cambio, edicion) = await CruzarAsync(await PasarMateriaABasicasAsync(destino),
            new Pedido(await ResponsableAsync(), HttpMethod.Put, $"/api/comisiones/{comision.Id}",
                CuerpoDeComision(e.Ciclo, destino, codigo: comision.Codigo)));

        AssertEstado(HttpStatusCode.OK, cambio);
        await ProblemaAsync(edicion, HttpStatusCode.Forbidden);
        Assert.Equal(e.MateriaId, await ConDbAsync(db => db.Comisiones.Where(c => c.Id == comision.Id)
            .Select(c => c.Cursada.MateriaId).SingleAsync()));
    }

    private async Task<Pedido> PasarMateriaABasicasAsync(int materiaId) => await AdminPide(HttpMethod.Put,
        $"/api/materias/{materiaId}", new { codigo = $"MT-{Sufijo()}", nombre = "Materia movida", departamentoId = DeptoBasicas });

    [Fact]
    public async Task CambiarElDepartamentoDeUnaMateriaMientrasSeCargaUnaComision_EsperaYSeRechaza()
    {
        var e = await PrepararAsync();

        var (alta, cambio) = await CruzarAsync(await Alta(e, e.MateriaId), await PasarMateriaABasicasAsync(e.MateriaId));

        AssertEstado(HttpStatusCode.Created, alta);
        Assert.Contains("tiene comisiones", await ProblemaAsync(cambio, HttpStatusCode.Conflict));
        Assert.Equal(DeptoSistemas,
            await ConDbAsync(db => db.Materias.Where(m => m.Id == e.MateriaId).Select(m => m.DepartamentoId).SingleAsync()));
    }

    [Fact]
    public async Task ElResponsableCargaMientrasLaMateriaCambiaDeDepartamento_Espera_YPierdeElPermiso()
    {
        var e = await PrepararAsync();

        var (cambio, alta) = await CruzarAsync(await PasarMateriaABasicasAsync(e.MateriaId),
            new Pedido(await ResponsableAsync(), HttpMethod.Post, "/api/comisiones", CuerpoDeComision(e.Ciclo, e.MateriaId)));

        AssertEstado(HttpStatusCode.OK, cambio);
        await ProblemaAsync(alta, HttpStatusCode.Forbidden);
        Assert.False(await ConDbAsync(db => db.Comisiones.AnyAsync(c => c.Cursada.MateriaId == e.MateriaId)));
    }
}
