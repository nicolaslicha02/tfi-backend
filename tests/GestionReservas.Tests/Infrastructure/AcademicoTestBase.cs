using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using GestionReservas.Application.Common.Helpers;
using GestionReservas.Application.Features.Academico.DTOs;
using GestionReservas.Application.Features.Auth.DTOs;
using GestionReservas.Application.Features.Calendario.DTOs;
using GestionReservas.Application.Features.Comisiones.DTOs;
using GestionReservas.Domain.Entities;
using GestionReservas.Domain.Enums;
using GestionReservas.Infrastructure.Persistence;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GestionReservas.Tests.Infrastructure;

/// <summary>Reloj detenido en un instante, para probar reglas de antes y después del inicio de un período.</summary>
public sealed class RelojFijo : TimeProvider
{
    private readonly DateTimeOffset _ahora;

    public RelojFijo(DateTimeOffset ahora) => _ahora = ahora;

    public override DateTimeOffset GetUtcNow() => _ahora;
}

/// <summary>
/// Utilidades de las pruebas académicas. Cada prueba usa su propio ciclo (un año lejano), materias y aulas,
/// por lo que no depende de la fecha real ni de los datos que dejan otras pruebas.
/// </summary>
public abstract class AcademicoTestBase : IClassFixture<CustomWebApplicationFactory>
{
    protected const int DeptoSistemas = 1;
    protected const int DeptoBasicas = 2;

    private static int _siguienteAnio = Random.Shared.Next(3000, 8000);

    protected static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    protected readonly CustomWebApplicationFactory Factory;
    protected readonly HttpClient Client;
    private readonly Dictionary<string, string> _tokens = new();

    protected AcademicoTestBase(CustomWebApplicationFactory factory)
    {
        Factory = factory;
        Client = factory.CreateClient();
    }

    protected HttpClient ClienteConReloj(DateTimeOffset ahora) => Factory
        .WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<TimeProvider>(new RelojFijo(ahora))))
        .CreateClient();

    protected Task<string> AdminAsync() => TokenAsync("admin@facultad.edu.ar", "Admin123!");
    protected Task<string> SecretariaAsync() => TokenAsync("secretaria@facultad.edu.ar", "Secretaria123!");
    protected Task<string> ResponsableAsync() => TokenAsync("responsable.sistemas@facultad.edu.ar", "Responsable123!");
    protected Task<string> DocenteAsync() => TokenAsync("docente.perez@facultad.edu.ar", "Docente123!");

    private async Task<string> TokenAsync(string email, string password)
    {
        if (!_tokens.TryGetValue(email, out var token))
        {
            var response = await Client.PostAsJsonAsync("/api/auth/login", new LoginRequestDto { Email = email, Password = password });
            response.EnsureSuccessStatusCode();
            _tokens[email] = token = (await response.Content.ReadFromJsonAsync<LoginResponseDto>())!.Token;
        }

        return token;
    }

    protected Task<HttpResponseMessage> EnviarAsync(
        string token, HttpMethod metodo, string url, object? cuerpo = null, HttpClient? cliente = null) =>
        (cliente ?? Client).SendAsync(CrearMensaje(new Pedido(token, metodo, url, cuerpo)));

    protected sealed record Pedido(string Token, HttpMethod Metodo, string Url, object? Cuerpo = null);

    private static HttpRequestMessage CrearMensaje(Pedido pedido)
    {
        var mensaje = new HttpRequestMessage(pedido.Metodo, pedido.Url);
        mensaje.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pedido.Token);
        if (pedido.Cuerpo is string crudo)
        {
            mensaje.Content = new StringContent(crudo, System.Text.Encoding.UTF8, "application/json");
        }
        else if (pedido.Cuerpo != null)
        {
            mensaje.Content = JsonContent.Create(pedido.Cuerpo, options: Json);
        }

        return mensaje;
    }

    /// <summary>
    /// Fuerza el cruce de dos operaciones: detiene la primera justo antes de confirmar, lanza la segunda y exige
    /// que PostgreSQL la muestre esperando a la primera. Recién entonces libera la primera. Si falta el bloqueo,
    /// la segunda responde sin esperar y la prueba falla.
    /// </summary>
    protected async Task<(HttpResponseMessage Primera, HttpResponseMessage Segunda)> CruzarAsync(Pedido primero, Pedido segundo)
    {
        var pausa = Factory.Services.GetRequiredService<PausaAntesDeConfirmar>().Crear();
        var mensaje = CrearMensaje(primero);
        mensaje.Headers.Add(PausaAntesDeConfirmar.Cabecera, pausa.Id);
        try
        {
            var primera = Client.SendAsync(mensaje);
            await Task.WhenAny(pausa.Detenida, primera, Task.Delay(TimeSpan.FromSeconds(20)));
            if (!pausa.Detenida.IsCompleted)
            {
                Assert.Fail(primera.IsCompleted
                    ? $"La primera operación terminó sin llegar a confirmar: {await DescribirAsync(await primera)}"
                    : "La primera operación no llegó a confirmar.");
            }

            var proceso = await pausa.Detenida;
            var segunda = Client.SendAsync(CrearMensaje(segundo));
            var limite = DateTime.UtcNow.AddSeconds(20);
            var espero = false;
            while (!espero && !segunda.IsCompleted)
            {
                Assert.True(DateTime.UtcNow < limite, "La segunda operación no terminó ni quedó esperando a la primera.");
                await Task.Delay(20);
                espero = await EstaBloqueandoAAlguienAsync(proceso);
            }

            if (!espero)
            {
                Assert.Fail($"La segunda operación no esperó a la primera y respondió {await DescribirAsync(await segunda)}");
            }

            pausa.Liberar();
            return (await primera, await segunda);
        }
        finally
        {
            pausa.Liberar();
        }
    }

    private Task<bool> EstaBloqueandoAAlguienAsync(int procesoDePostgres) => ConDbAsync(async db => await db.Database
        .SqlQuery<int>($@"SELECT count(*)::int AS ""Value"" FROM pg_stat_activity
            WHERE {procesoDePostgres} = ANY(pg_blocking_pids(pid))")
        .SingleAsync() > 0);

    private static async Task<string> DescribirAsync(HttpResponseMessage response) =>
        $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}";

    protected static async Task<T> LeerAsync<T>(HttpResponseMessage response, HttpStatusCode esperado = HttpStatusCode.OK)
    {
        var contenido = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == esperado, $"Se esperaba {(int)esperado} y llegó {(int)response.StatusCode}: {contenido}");
        return JsonSerializer.Deserialize<T>(contenido, Json)!;
    }

    /// <summary>Verifica el código y que el ProblemDetails traiga un detail. Devuelve ese detail.</summary>
    protected static async Task<string> ProblemaAsync(HttpResponseMessage response, HttpStatusCode esperado)
    {
        var contenido = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == esperado, $"Se esperaba {(int)esperado} y llegó {(int)response.StatusCode}: {contenido}");
        using var documento = JsonDocument.Parse(contenido);
        var detalle = documento.RootElement.GetProperty("detail").GetString();
        Assert.False(string.IsNullOrWhiteSpace(detalle));
        return detalle!;
    }

    protected async Task<T> ConDbAsync<T>(Func<ApplicationDbContext, Task<T>> consulta)
    {
        using var scope = Factory.Services.CreateScope();
        return await consulta(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    protected async Task<int> AnioLibreAsync()
    {
        while (true)
        {
            var anio = Interlocked.Increment(ref _siguienteAnio);
            if (!await ConDbAsync(db => db.CiclosLectivos.AnyAsync(c => c.Anio == anio)))
            {
                return anio;
            }
        }
    }

    protected static object CuerpoDeCiclo(int anio, DateOnly? finPrimero = null, DateOnly? inicioPrimero = null, string? nombre = null) => new
    {
        anio,
        nombre = nombre ?? $"Ciclo {anio}",
        fechaInicio = new DateOnly(anio, 3, 1),
        fechaFin = new DateOnly(anio, 11, 30),
        periodos = new object[]
        {
            new { tipo = "PrimerCuatrimestre", fechaInicio = inicioPrimero ?? new DateOnly(anio, 3, 1), fechaFin = finPrimero ?? new DateOnly(anio, 7, 9) },
            new { tipo = "SegundoCuatrimestre", fechaInicio = new DateOnly(anio, 8, 2), fechaFin = new DateOnly(anio, 11, 30) },
            new { tipo = "Anual", fechaInicio = new DateOnly(anio, 3, 1), fechaFin = new DateOnly(anio, 11, 30) }
        }
    };

    protected sealed record CicloDePrueba(int Id, int Anio, int Primero, int Segundo, int Anual)
    {
        /// <summary>Primer día de la semana indicado a partir del mes y día dados.</summary>
        public DateOnly Fecha(int mes, int dia, DayOfWeek diaSemana = DayOfWeek.Monday)
        {
            var fecha = new DateOnly(Anio, mes, dia);
            return fecha.AddDays(((int)diaSemana - (int)fecha.DayOfWeek + 7) % 7);
        }

        public DateTimeOffset Reloj(int mes, int dia) => new(Anio, mes, dia, 15, 0, 0, TimeSpan.Zero);
    }

    protected async Task<CicloDePrueba> CrearCicloAsync()
    {
        var anio = await AnioLibreAsync();
        var ciclo = await LeerAsync<CicloLectivoDto>(
            await EnviarAsync(await AdminAsync(), HttpMethod.Post, "/api/ciclos-lectivos", CuerpoDeCiclo(anio)),
            HttpStatusCode.Created);
        int Periodo(TipoPeriodo tipo) => ciclo.Periodos.Single(p => p.Tipo == tipo).Id;
        return new CicloDePrueba(ciclo.Id, anio, Periodo(TipoPeriodo.PrimerCuatrimestre),
            Periodo(TipoPeriodo.SegundoCuatrimestre), Periodo(TipoPeriodo.Anual));
    }

    protected static string Sufijo() => Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();

    protected async Task<MateriaDto> CrearMateriaAsync(int departamentoId = DeptoSistemas) => await LeerAsync<MateriaDto>(
        await EnviarAsync(await AdminAsync(), HttpMethod.Post, "/api/materias",
            new { codigo = $"MT-{Sufijo()}", nombre = "Materia de prueba", departamentoId }),
        HttpStatusCode.Created);

    protected Task<Espacio> CrearAulaAsync(int departamentoId = DeptoSistemas, int capacidad = 60) => ConDbAsync(async db =>
    {
        var espacio = new Espacio
        {
            Codigo = $"AC-{Sufijo()}",
            Nombre = "Aula académica de prueba",
            Edificio = "Pruebas académicas",
            Piso = 1,
            Sector = "A",
            CapacidadMaxima = capacidad,
            Estado = EstadoEspacio.Disponible,
            DepartamentoId = departamentoId,
            TipoEspacioId = 1
        };
        db.Espacios.Add(espacio);
        await db.SaveChangesAsync();
        return espacio;
    });

    protected static object Horario(int espacioId, string dia = "Monday", string inicio = "18:00:00", string fin = "21:00:00", int? id = null) =>
        new { id, espacioId, diaSemana = dia, horaInicio = inicio, horaFin = fin };

    protected static object CuerpoDeComision(
        CicloDePrueba ciclo, int materiaId, int? periodoId = null, string? codigo = null, int inscriptos = 30,
        object[]? asignaciones = null, string turno = "Noche", string modalidad = "Presencial") => new
    {
        materiaId,
        cicloLectivoId = ciclo.Id,
        periodoLectivoId = periodoId ?? ciclo.Primero,
        codigo = codigo ?? $"K-{Sufijo()}",
        turno,
        modalidad,
        alumnosInscriptos = inscriptos,
        asignaciones
    };

    protected async Task<ComisionListadoDto> CrearComisionAsync(object cuerpo, string? token = null) =>
        await LeerAsync<ComisionListadoDto>(
            await EnviarAsync(token ?? await AdminAsync(), HttpMethod.Post, "/api/comisiones", cuerpo),
            HttpStatusCode.Created);

    protected async Task<List<EventoCalendarioDto>> CursadasDelDiaAsync(int espacioId, DateOnly fecha)
    {
        var desde = Uri.EscapeDataString(DateTimeZoneHelper.ToUtc(fecha, new TimeOnly(0, 0)).ToString("O"));
        var hasta = Uri.EscapeDataString(DateTimeZoneHelper.ToUtc(fecha, new TimeOnly(23, 59)).ToString("O"));
        var eventos = await LeerAsync<List<EventoCalendarioDto>>(await EnviarAsync(await AdminAsync(), HttpMethod.Get,
            $"/api/calendario?desde={desde}&hasta={hasta}&espacioId={espacioId}"));
        return eventos.Where(e => e.Tipo == "Cursada").ToList();
    }

    protected static object CuerpoDeReserva(int espacioId, DateOnly fecha) => new
    {
        espacioId,
        fechaHoraInicio = DateTimeZoneHelper.ToUtc(fecha, new TimeOnly(19, 0)),
        fechaHoraFin = DateTimeZoneHelper.ToUtc(fecha, new TimeOnly(20, 0)),
        tipoActividad = "Clase",
        asistentesEstimados = 10,
        motivo = "Reserva sobre carga académica"
    };

    protected static object CuerpoDeBloqueo(int espacioId, DateOnly fecha) => new
    {
        espacioId,
        desde = DateTimeZoneHelper.ToUtc(fecha, new TimeOnly(19, 0)),
        hasta = DateTimeZoneHelper.ToUtc(fecha, new TimeOnly(20, 0)),
        motivo = "Bloqueo sobre carga académica"
    };

    protected static object CuerpoDeEspacio(Espacio e, int capacidad, string estado = "Disponible", string? nombre = null) => new
    {
        codigo = e.Codigo,
        nombre = nombre ?? e.Nombre,
        tipoEspacioId = e.TipoEspacioId,
        edificio = e.Edificio,
        piso = e.Piso,
        sector = e.Sector,
        capacidadMaxima = capacidad,
        departamentoId = e.DepartamentoId,
        estado,
        equipamientos = Array.Empty<object>()
    };

    protected Task<Reserva> InsertarReservaAsync(
        int espacioId, DateOnly fecha, EstadoReserva estado = EstadoReserva.Aprobada, int horaInicio = 19, int horaFin = 20) =>
        ConDbAsync(async db =>
        {
            var reserva = new Reserva
            {
                EspacioId = espacioId,
                SolicitanteId = (await db.Usuarios.SingleAsync(u => u.Email == "docente.perez@facultad.edu.ar")).Id,
                FechaHoraInicio = DateTimeZoneHelper.ToUtc(fecha, new TimeOnly(horaInicio, 0)),
                FechaHoraFin = DateTimeZoneHelper.ToUtc(fecha, new TimeOnly(horaFin, 0)),
                TipoActividad = TipoActividad.Clase,
                AsistentesEstimados = 10,
                Motivo = "Evento de prueba académica",
                Estado = estado,
                FechaSolicitud = DateTime.UtcNow
            };
            db.Reservas.Add(reserva);
            await db.SaveChangesAsync();
            return reserva;
        });
}
