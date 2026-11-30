using GestionReservas.Application.Features.Academico;
using GestionReservas.Application.Features.Academico.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GestionReservas.Api.Controllers;

/// <summary>
/// Materias. Consultan Administrador, Secretaría Académica y Responsable; solo el Administrador modifica.
/// El rol se valida en el servicio.
/// </summary>
[ApiController]
[Route("api/materias")]
[Authorize]
public sealed class MateriasController : ControllerBase
{
    private readonly IMateriasService _service;

    public MateriasController(IMateriasService service) => _service = service;

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<MateriaDto>>> Listar([FromQuery] int? departamentoId, CancellationToken ct)
        => Ok(await _service.ListarAsync(departamentoId, ct));

    [HttpPost]
    public async Task<ActionResult<MateriaDto>> Crear([FromBody] GuardarMateriaRequest request, CancellationToken ct)
    {
        var materia = await _service.CrearAsync(request, ct);
        return Created($"/api/materias/{materia.Id}", materia);
    }

    [HttpPut("{id:int}")]
    public async Task<ActionResult<MateriaDto>> Actualizar(int id, [FromBody] GuardarMateriaRequest request, CancellationToken ct)
        => Ok(await _service.ActualizarAsync(id, request, ct));
}
