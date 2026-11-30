namespace GestionReservas.Application.Features.Comisiones.DTOs;

// Los campos son anulables para distinguir un dato ausente de su valor por defecto y responder 400.
public sealed record RegistrarCursantesRequest(
    int? Cantidad,
    DateOnly? FechaDato,
    string? Observaciones);

/// <param name="FechaDato">Día al que corresponde el dato.</param>
/// <param name="FechaCarga">Momento (UTC) en que se cargó.</param>
/// <param name="SuperaInscriptos">El registro supera a los inscriptos vigentes, porque estos se corrigieron después.</param>
/// <param name="CargadoPor">Solo se informa a Administrador y Secretaría Académica.</param>
public sealed record RegistroDeCursantesDto(
    int Id,
    int Cantidad,
    DateOnly FechaDato,
    string? Observaciones,
    DateTime FechaCarga,
    bool SuperaInscriptos,
    CargadoPorDto? CargadoPor);

public sealed record CargadoPorDto(
    int? UsuarioId,
    string? Nombre);
