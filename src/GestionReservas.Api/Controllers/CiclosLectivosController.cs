using GestionReservas.Application.Features.Academico;
using GestionReservas.Application.Features.Academico.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GestionReservas.Api.Controllers;

/// <summary>
/// Ciclos lectivos y sus períodos. Consultan Administrador, Secretaría Académica y Responsable;
/// solo el Administrador modifica. El rol se valida en el servicio.
/// </summary>
[ApiController]
[Route("api/ciclos-lectivos")]
[Authorize]
public sealed class CiclosLectivosController : ControllerBase
{
    private readonly ICiclosLectivosService _service;

    public CiclosLectivosController(ICiclosLectivosService service) => _service = service;

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<CicloLectivoDto>>> Listar(CancellationToken ct)
        => Ok(await _service.ListarAsync(ct));

    [HttpGet("{id:int}")]
    public async Task<ActionResult<CicloLectivoDto>> Obtener(int id, CancellationToken ct)
        => Ok(await _service.ObtenerAsync(id, ct));

    [HttpPost]
    public async Task<ActionResult<CicloLectivoDto>> Crear([FromBody] GuardarCicloLectivoRequest request, CancellationToken ct)
    {
        var ciclo = await _service.CrearAsync(request, ct);
        return CreatedAtAction(nameof(Obtener), new { id = ciclo.Id }, ciclo);
    }

    [HttpPut("{id:int}")]
    public async Task<ActionResult<CicloLectivoDto>> Actualizar(int id, [FromBody] GuardarCicloLectivoRequest request, CancellationToken ct)
        => Ok(await _service.ActualizarAsync(id, request, ct));

    [HttpPost("{id:int}/activar")]
    public async Task<ActionResult<CicloLectivoDto>> Activar(int id, CancellationToken ct)
        => Ok(await _service.ActivarAsync(id, ct));

    [HttpPost("{id:int}/desactivar")]
    public async Task<ActionResult<CicloLectivoDto>> Desactivar(int id, CancellationToken ct)
        => Ok(await _service.DesactivarAsync(id, ct));
}
