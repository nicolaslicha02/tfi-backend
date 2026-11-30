using GestionReservas.Domain.Enums;

namespace GestionReservas.Application.Features.Academico.DTOs;

public sealed record CicloLectivoDto(
    int Id,
    int Anio,
    string Nombre,
    DateOnly FechaInicio,
    DateOnly FechaFin,
    bool Activo,
    IReadOnlyList<PeriodoLectivoDto> Periodos);

public sealed record PeriodoLectivoDto(
    int Id,
    TipoPeriodo Tipo,
    string Nombre,
    DateOnly FechaInicio,
    DateOnly FechaFin);

// Los campos son anulables para distinguir un dato ausente de su valor por defecto y responder 400.
public sealed record GuardarCicloLectivoRequest(
    int? Anio,
    string? Nombre,
    DateOnly? FechaInicio,
    DateOnly? FechaFin,
    IReadOnlyList<GuardarPeriodoRequest?>? Periodos);

public sealed record GuardarPeriodoRequest(
    TipoPeriodo? Tipo,
    DateOnly? FechaInicio,
    DateOnly? FechaFin);
