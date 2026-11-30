namespace GestionReservas.Application.Features.Academico.DTOs;

public sealed record MateriaDto(
    int Id,
    string Codigo,
    string Nombre,
    int DepartamentoId,
    string DepartamentoNombre);

public sealed record GuardarMateriaRequest(
    string? Codigo,
    string? Nombre,
    int? DepartamentoId);
