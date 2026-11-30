using GestionReservas.Application.Common.Exceptions;
using GestionReservas.Application.Common.Interfaces;
using GestionReservas.Application.Features.Academico.DTOs;
using GestionReservas.Domain.Entities;
using GestionReservas.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GestionReservas.Application.Features.Academico.Services;

/// <summary>
/// Gestión de ciclos lectivos y sus períodos. Solo el Administrador los modifica.
/// </summary>
public sealed class CiclosLectivosService : ICiclosLectivosService
{
    private const int AnioMinimo = 2000;
    private const int AnioMaximo = 9998;
    private const int MaximoDeCrucesInformados = 5;
    private static readonly TipoPeriodo[] TiposRequeridos = Enum.GetValues<TipoPeriodo>();

    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly TimeProvider _reloj;

    public CiclosLectivosService(IApplicationDbContext context, ICurrentUserService currentUser, TimeProvider reloj)
    {
        _context = context;
        _currentUser = currentUser;
        _reloj = reloj;
    }

    public async Task<IReadOnlyList<CicloLectivoDto>> ListarAsync(CancellationToken cancellationToken = default)
    {
        _currentUser.ValidarPuedeConsultar();
        var ciclos = await _context.CiclosLectivos.AsNoTracking().Include(c => c.Periodos)
            .OrderBy(c => c.Anio).ToListAsync(cancellationToken);
        return ciclos.Select(Mapear).ToList();
    }

    public async Task<CicloLectivoDto> ObtenerAsync(int id, CancellationToken cancellationToken = default)
    {
        _currentUser.ValidarPuedeConsultar();
        var ciclo = await _context.CiclosLectivos.AsNoTracking().Include(c => c.Periodos)
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken)
            ?? throw new NotFoundException("No se encontró el ciclo lectivo indicado.");
        return Mapear(ciclo);
    }

    public async Task<CicloLectivoDto> CrearAsync(GuardarCicloLectivoRequest request, CancellationToken cancellationToken = default)
    {
        _currentUser.ValidarEsAdministrador("ciclos lectivos");
        var datos = LeerDatos(request);
        ValidarCoherenciaDeFechas(datos);
        await ValidarAnioLibreAsync(datos.Anio, null, cancellationToken);

        var ciclo = new CicloLectivo
        {
            Anio = datos.Anio,
            Nombre = datos.Nombre,
            FechaInicio = FechasFacultad.InicioDeCiclo(datos.FechaInicio),
            FechaFin = FechasFacultad.FinDeCiclo(datos.FechaFin),
            Activo = false,
            Periodos = datos.Periodos
                .Select(p => new PeriodoLectivo { Tipo = p.Key, FechaInicio = p.Value.Inicio, FechaFin = p.Value.Fin })
                .ToList()
        };

        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        _context.CiclosLectivos.Add(ciclo);
        await _context.SaveChangesAsync(cancellationToken);
        await AuditarAsync("CrearCicloLectivo", ciclo, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Mapear(ciclo);
    }

    public async Task<CicloLectivoDto> ActualizarAsync(int id, GuardarCicloLectivoRequest request, CancellationToken cancellationToken = default)
    {
        _currentUser.ValidarEsAdministrador("ciclos lectivos");
        var datos = LeerDatos(request);

        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        var ciclo = await BloquearYCargarAsync(id, cancellationToken);
        await ValidarAnioLibreAsync(datos.Anio, id, cancellationToken);

        var cambianFechas = datos.Anio != ciclo.Anio ||
            datos.FechaInicio != FechasFacultad.DiaDeCiclo(ciclo.FechaInicio) ||
            datos.FechaFin != FechasFacultad.DiaDeCiclo(ciclo.FechaFin) ||
            ciclo.Periodos.Count != TiposRequeridos.Length ||
            ciclo.Periodos.Any(p => datos.Periodos[p.Tipo] != (p.FechaInicio, p.FechaFin));

        // Los períodos migrados comparten las fechas del ciclo. Cambiar solo el nombre no obliga a corregirlos.
        if (cambianFechas)
        {
            ValidarCoherenciaDeFechas(datos);
        }

        var hoy = _reloj.Hoy();
        var ampliados = new List<int>();
        var modificados = new List<int>();
        foreach (var periodo in ciclo.Periodos)
        {
            var (inicio, fin) = datos.Periodos[periodo.Tipo];
            if (inicio == periodo.FechaInicio && fin == periodo.FechaFin)
            {
                continue;
            }

            await ValidarCambioDePeriodoIniciadoAsync(periodo, inicio, fin, hoy, cancellationToken);
            modificados.Add(periodo.Id);

            // Achicar un período no puede generar cruces nuevos.
            if (inicio < periodo.FechaInicio || fin > periodo.FechaFin)
            {
                ampliados.Add(periodo.Id);
            }

            periodo.FechaInicio = inicio;
            periodo.FechaFin = fin;
        }

        foreach (var tipo in TiposRequeridos.Where(t => ciclo.Periodos.All(p => p.Tipo != t)).ToList())
        {
            var (inicio, fin) = datos.Periodos[tipo];
            ciclo.Periodos.Add(new PeriodoLectivo { Tipo = tipo, FechaInicio = inicio, FechaFin = fin });
        }

        ciclo.Anio = datos.Anio;
        ciclo.Nombre = datos.Nombre;
        if (datos.FechaInicio != FechasFacultad.DiaDeCiclo(ciclo.FechaInicio))
        {
            ciclo.FechaInicio = FechasFacultad.InicioDeCiclo(datos.FechaInicio);
        }
        if (datos.FechaFin != FechasFacultad.DiaDeCiclo(ciclo.FechaFin))
        {
            ciclo.FechaFin = FechasFacultad.FinDeCiclo(datos.FechaFin);
        }

        // Se guarda antes de validar para que las consultas de cruces vean las fechas nuevas.
        await _context.SaveChangesAsync(cancellationToken);
        if (modificados.Count > 0)
        {
            await ValidarReubicacionesDentroDelPeriodoAsync(modificados, cancellationToken);
        }
        if (ampliados.Count > 0)
        {
            await ValidarCrucesAsync(
                a => ampliados.Contains(a.Comision.Cursada.PeriodoLectivoId),
                "No se pueden cambiar las fechas porque generan cruces.",
                cancellationToken);
        }

        await AuditarAsync("ModificarCicloLectivo", ciclo, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Mapear(ciclo);
    }

    public async Task<CicloLectivoDto> ActivarAsync(int id, CancellationToken cancellationToken = default)
    {
        _currentUser.ValidarEsAdministrador("ciclos lectivos");
        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        var ciclo = await BloquearYCargarAsync(id, cancellationToken);
        if (ciclo.Activo)
        {
            throw new ConflictException("El ciclo lectivo ya está activo.");
        }
        if (ciclo.Periodos.Count != TiposRequeridos.Length)
        {
            throw new ConflictException("No se puede activar el ciclo porque le faltan períodos.");
        }

        await ValidarCrucesAsync(
            a => a.Comision.Cursada.CicloLectivoId == id,
            "No se puede activar el ciclo porque hay cruces pendientes.",
            cancellationToken);

        ciclo.Activo = true;
        await AuditarAsync("ActivarCicloLectivo", ciclo, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Mapear(ciclo);
    }

    public async Task<CicloLectivoDto> DesactivarAsync(int id, CancellationToken cancellationToken = default)
    {
        _currentUser.ValidarEsAdministrador("ciclos lectivos");
        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        var ciclo = await BloquearYCargarAsync(id, cancellationToken);
        if (!ciclo.Activo)
        {
            throw new ConflictException("El ciclo lectivo ya está en preparación.");
        }
        if (FechasFacultad.DiaDeCiclo(ciclo.FechaInicio) <= _reloj.Hoy())
        {
            throw new ConflictException("No se puede desactivar un ciclo lectivo que ya comenzó.");
        }

        ciclo.Activo = false;
        await AuditarAsync("DesactivarCicloLectivo", ciclo, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Mapear(ciclo);
    }

    private async Task<CicloLectivo> BloquearYCargarAsync(int id, CancellationToken ct)
    {
        await _context.BloquearFilaAsync(FilaAcademica.CicloLectivo, id, cancellationToken: ct);
        return await _context.CiclosLectivos.Include(c => c.Periodos).FirstOrDefaultAsync(c => c.Id == id, ct)
            ?? throw new NotFoundException("No se encontró el ciclo lectivo indicado.");
    }

    private async Task ValidarAnioLibreAsync(int anio, int? excluirId, CancellationToken ct)
    {
        if (await _context.CiclosLectivos.AnyAsync(c => c.Anio == anio && c.Id != excluirId, ct))
        {
            throw new ConflictException($"Ya existe un ciclo lectivo para el año {anio}.");
        }
    }

    /// <summary>
    /// En un período iniciado y con comisiones no se puede reescribir el historial
    /// ni volver a habilitar la eliminación de comisiones.
    /// </summary>
    private async Task ValidarCambioDePeriodoIniciadoAsync(
        PeriodoLectivo periodo, DateOnly nuevoInicio, DateOnly nuevoFin, DateOnly hoy, CancellationToken ct)
    {
        if (periodo.FechaInicio > hoy || !await _context.Comisiones.AnyAsync(c => c.Cursada.PeriodoLectivoId == periodo.Id, ct))
        {
            return;
        }

        var nombre = PeriodoLectivo.NombreDe(periodo.Tipo);
        if (nuevoInicio != periodo.FechaInicio)
        {
            throw new ConflictException($"No se puede cambiar el inicio del período '{nombre}' porque ya comenzó y tiene comisiones.");
        }
        if (nuevoFin != periodo.FechaFin && periodo.FechaFin < hoy)
        {
            throw new ConflictException($"No se puede cambiar el fin del período '{nombre}' porque ya terminó y tiene comisiones.");
        }
        if (nuevoFin != periodo.FechaFin && nuevoFin < hoy)
        {
            throw new ConflictException($"No se puede llevar el fin del período '{nombre}' a una fecha anterior a hoy porque tiene comisiones.");
        }
    }

    /// <summary>Un cambio de fechas no puede dejar vacío ningún tramo creado por una reubicación.</summary>
    private async Task ValidarReubicacionesDentroDelPeriodoAsync(List<int> periodoIds, CancellationToken ct)
    {
        var fuera = await _context.AsignacionesEspacio.AsNoTracking()
            .Where(a => periodoIds.Contains(a.Comision.Cursada.PeriodoLectivoId) &&
                        ((a.VigenteDesde != null && a.VigenteDesde > a.Comision.Cursada.PeriodoLectivo.FechaFin) ||
                         (a.VigenteHasta != null && a.VigenteHasta < a.Comision.Cursada.PeriodoLectivo.FechaInicio)))
            .Select(a => a.Comision.Codigo)
            .Distinct()
            .OrderBy(x => x)
            .Take(MaximoDeCrucesInformados)
            .ToListAsync(ct);
        if (fuera.Count > 0)
        {
            throw new ConflictException(
                "No se pueden cambiar las fechas porque dejarían una reubicación fuera de su período. " +
                $"Primero anulá o corregí esas asignaciones. Comisiones: {string.Join(", ", fuera)}.");
        }
    }

    private async Task ValidarCrucesAsync(
        System.Linq.Expressions.Expression<Func<AsignacionEspacio, bool>> filtro, string encabezado, CancellationToken ct)
    {
        // El ciclo está bloqueado en forma exclusiva: sus asignaciones no cambian mientras se validan.
        var asignaciones = await _context.AsignacionesEspacio.AsNoTracking()
            .ConDetalleAcademico().Include(a => a.Espacio)
            .Where(filtro).OrderBy(a => a.Id).ToListAsync(ct);

        foreach (var espacioId in asignaciones.Select(a => a.EspacioId).Distinct().OrderBy(x => x))
        {
            await _context.AcquireAdvisoryXactLockAsync(espacioId, ct);
        }

        var ahora = _reloj.AhoraUtc();
        var cruces = new List<string>();
        foreach (var asignacion in asignaciones)
        {
            var propias = asignaciones.Where(a => a.ComisionId == asignacion.ComisionId).Select(a => a.Id).ToList();
            var cruce = await OcupacionAcademica.BuscarCruceAsync(
                _context, asignacion.EspacioId, OcupacionAcademica.ClaseDe(asignacion), propias, ahora, ct);
            if (cruce != null)
            {
                cruces.Add($"Comisión {asignacion.Comision.Codigo} en {asignacion.Espacio.Codigo}: {cruce}");
                if (cruces.Count == MaximoDeCrucesInformados)
                {
                    break;
                }
            }
        }

        if (cruces.Count > 0)
        {
            throw new ConflictException($"{encabezado} {string.Join(" ", cruces)}");
        }
    }

    private async Task AuditarAsync(string accion, CicloLectivo ciclo, CancellationToken ct)
    {
        var periodos = string.Join("; ", ciclo.Periodos.OrderBy(p => p.Tipo)
            .Select(p => $"{PeriodoLectivo.NombreDe(p.Tipo)} {p.FechaInicio:yyyy-MM-dd} a {p.FechaFin:yyyy-MM-dd}"));
        _context.RegistrarAuditoria(_currentUser, _reloj.AhoraUtc(), accion, "CicloLectivo", ciclo.Id,
            "Gestión de ciclos lectivos",
            $"Ciclo {ciclo.Anio} ({ciclo.FechaInicio:yyyy-MM-dd} a {ciclo.FechaFin:yyyy-MM-dd}), activo: {(ciclo.Activo ? "sí" : "no")}. {periodos}.");
        await _context.SaveChangesAsync(ct);
    }

    private sealed record DatosDeCiclo(
        int Anio, string Nombre, DateOnly FechaInicio, DateOnly FechaFin,
        Dictionary<TipoPeriodo, (DateOnly Inicio, DateOnly Fin)> Periodos);

    private static DatosDeCiclo LeerDatos(GuardarCicloLectivoRequest request)
    {
        var errores = new ErroresDeEntrada();
        var nombre = errores.Texto("nombre", request.Nombre, 100, "el nombre del ciclo");
        if (request.Anio is not (>= AnioMinimo and <= AnioMaximo))
        {
            errores.Agregar("anio", $"El año debe estar entre {AnioMinimo} y {AnioMaximo}.");
        }
        if (request.FechaInicio is null)
        {
            errores.Agregar("fechaInicio", "Debe indicar la fecha de inicio del ciclo.");
        }
        if (request.FechaFin is null)
        {
            errores.Agregar("fechaFin", "Debe indicar la fecha de fin del ciclo.");
        }

        var periodos = new Dictionary<TipoPeriodo, (DateOnly, DateOnly)>();
        var recibidos = request.Periodos ?? Array.Empty<GuardarPeriodoRequest?>();
        var completos = recibidos.Count == TiposRequeridos.Length;
        foreach (var periodo in recibidos)
        {
            if (periodo?.Tipo is not { } tipo || !Enum.IsDefined(tipo) ||
                periodo.FechaInicio is not { } inicio || periodo.FechaFin is not { } fin)
            {
                completos = false;
            }
            else if (!periodos.TryAdd(tipo, (inicio, fin)))
            {
                completos = false;
            }
            else if (fin < inicio)
            {
                errores.Agregar("periodos", $"El período '{PeriodoLectivo.NombreDe(tipo)}' termina antes de empezar.");
            }
        }

        if (!completos)
        {
            errores.Agregar("periodos", "Debe indicar una vez cada período (PrimerCuatrimestre, SegundoCuatrimestre y Anual) con sus fechas.");
        }

        errores.LanzarSiHay();
        return new DatosDeCiclo(request.Anio!.Value, nombre, request.FechaInicio!.Value, request.FechaFin!.Value, periodos);
    }

    private static void ValidarCoherenciaDeFechas(DatosDeCiclo datos)
    {
        var errores = new ErroresDeEntrada();
        if (datos.FechaFin <= datos.FechaInicio)
        {
            errores.Agregar("fechaFin", "La fecha de fin del ciclo debe ser posterior a la de inicio.");
        }
        if (datos.FechaInicio.Year != datos.Anio)
        {
            errores.Agregar("fechaInicio", "El año de la fecha de inicio debe coincidir con el año del ciclo.");
        }
        if (datos.FechaFin > new DateOnly(datos.Anio + 1, 12, 31))
        {
            errores.Agregar("fechaFin", "El ciclo no puede terminar después del año siguiente.");
        }
        if (datos.Periodos.Values.Any(p => p.Inicio < datos.FechaInicio || p.Fin > datos.FechaFin))
        {
            errores.Agregar("periodos", "Todos los períodos deben estar dentro de las fechas del ciclo.");
        }

        var primero = datos.Periodos[TipoPeriodo.PrimerCuatrimestre];
        var segundo = datos.Periodos[TipoPeriodo.SegundoCuatrimestre];
        var anual = datos.Periodos[TipoPeriodo.Anual];
        if (primero.Fin >= segundo.Inicio)
        {
            errores.Agregar("periodos", "El 1er cuatrimestre debe terminar antes de que empiece el 2do.");
        }
        if (anual.Inicio > primero.Inicio || anual.Fin < segundo.Fin)
        {
            errores.Agregar("periodos", "El período anual debe abarcar los dos cuatrimestres.");
        }

        errores.LanzarSiHay();
    }

    private static CicloLectivoDto Mapear(CicloLectivo ciclo) => new(
        ciclo.Id, ciclo.Anio, ciclo.Nombre,
        FechasFacultad.DiaDeCiclo(ciclo.FechaInicio), FechasFacultad.DiaDeCiclo(ciclo.FechaFin), ciclo.Activo,
        ciclo.Periodos.OrderBy(p => p.Tipo)
            .Select(p => new PeriodoLectivoDto(p.Id, p.Tipo, PeriodoLectivo.NombreDe(p.Tipo), p.FechaInicio, p.FechaFin))
            .ToList());
}
