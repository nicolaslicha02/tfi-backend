using GestionReservas.Application.Features.Comisiones;
using GestionReservas.Application.Features.Comisiones.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GestionReservas.Api.Controllers;

/// <summary>
/// Comisiones y sus aulas, días y horarios. El permiso (espacios.ver para consultar, espacios.editar para
/// escribir), el rol y el departamento se validan en el servicio para que el 403 incluya un detalle.
/// </summary>
[ApiController]
[Route("api/comisiones")]
[Authorize]
public sealed class ComisionesController : ControllerBase
{
    private readonly IComisionesService _service;

    public ComisionesController(IComisionesService service) => _service = service;

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ComisionListadoDto>>> Listar([FromQuery] int departamentoId, CancellationToken ct)
        => Ok(await _service.ListarAsync(departamentoId, ct));

    [HttpPost]
    public async Task<ActionResult<ComisionListadoDto>> Crear([FromBody] GuardarComisionRequest request, CancellationToken ct)
    {
        var comision = await _service.CrearAsync(request, ct);
        return Created($"/api/comisiones/{comision.Id}", comision);
    }

    [HttpPut("{id:int}")]
    public async Task<ActionResult<ComisionListadoDto>> Actualizar(int id, [FromBody] GuardarComisionRequest request, CancellationToken ct)
        => Ok(await _service.ActualizarAsync(id, request, ct));

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Eliminar(int id, CancellationToken ct)
    {
        await _service.EliminarAsync(id, ct);
        return NoContent();
    }

    [HttpGet("{id:int}/historial-asignaciones")]
    public async Task<ActionResult<IReadOnlyList<HistorialAsignacionDto>>> HistorialAsignaciones(int id, CancellationToken ct)
        => Ok(await _service.ObtenerHistorialAsignacionesAsync(id, ct));

    [HttpGet("{id:int}/cursantes")]
    public async Task<ActionResult<IReadOnlyList<RegistroDeCursantesDto>>> Cursantes(int id, CancellationToken ct)
        => Ok(await _service.ObtenerCursantesAsync(id, ct));

    [HttpPost("{id:int}/cursantes")]
    public async Task<ActionResult<RegistroDeCursantesDto>> RegistrarCursantes(int id, [FromBody] RegistrarCursantesRequest request, CancellationToken ct)
    {
        var registro = await _service.RegistrarCursantesAsync(id, request, ct);
        return Created($"/api/comisiones/{id}/cursantes", registro);
    }

    [HttpPost("{id:int}/asignaciones")]
    public async Task<ActionResult<AsignacionComisionDto>> Asignar(int id, [FromBody] GuardarAsignacionComisionRequest request, CancellationToken ct)
    {
        var result = await _service.AsignarAsync(id, request, ct);
        return Created($"/api/comisiones/{id}/asignaciones/{result.Id}", result);
    }

    [HttpPut("{id:int}/asignaciones/{asignacionId:int}")]
    public async Task<ActionResult<AsignacionComisionDto>> Reasignar(int id, int asignacionId, [FromBody] GuardarAsignacionComisionRequest request, CancellationToken ct)
        => Ok(await _service.ReasignarAsync(id, asignacionId, request, ct));

    /// <summary>
    /// Cambia el aula (y opcionalmente el día u horario) desde una fecha, conservando lo anterior.
    /// Para corregir un error de carga se usa el PUT de la asignación.
    /// </summary>
    [HttpPost("{id:int}/asignaciones/{asignacionId:int}/reubicaciones")]
    public async Task<ActionResult<ReubicacionDto>> Reubicar(int id, int asignacionId, [FromBody] ReubicarAsignacionRequest request, CancellationToken ct)
    {
        var result = await _service.ReubicarAsync(id, asignacionId, request, ct);
        return Created($"/api/comisiones/{id}/asignaciones/{result.Nueva.Id}", result);
    }

    [HttpDelete("{id:int}/asignaciones/{asignacionId:int}")]
    public async Task<IActionResult> Quitar(int id, int asignacionId, CancellationToken ct)
    {
        await _service.QuitarAsync(id, asignacionId, ct);
        return NoContent();
    }
}
