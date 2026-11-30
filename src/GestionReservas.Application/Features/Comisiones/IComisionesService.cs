using GestionReservas.Application.Features.Comisiones.DTOs;

namespace GestionReservas.Application.Features.Comisiones;

public interface IComisionesService
{
    Task<IReadOnlyList<ComisionListadoDto>> ListarAsync(int departamentoId, CancellationToken cancellationToken = default);
    Task<ComisionListadoDto> CrearAsync(GuardarComisionRequest request, CancellationToken cancellationToken = default);
    Task<ComisionListadoDto> ActualizarAsync(int id, GuardarComisionRequest request, CancellationToken cancellationToken = default);
    Task EliminarAsync(int id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HistorialAsignacionDto>> ObtenerHistorialAsignacionesAsync(int id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RegistroDeCursantesDto>> ObtenerCursantesAsync(int id, CancellationToken cancellationToken = default);
    Task<RegistroDeCursantesDto> RegistrarCursantesAsync(int id, RegistrarCursantesRequest request, CancellationToken cancellationToken = default);
    Task<AsignacionComisionDto> AsignarAsync(int comisionId, GuardarAsignacionComisionRequest request, CancellationToken cancellationToken = default);
    Task<AsignacionComisionDto> ReasignarAsync(int comisionId, int asignacionId, GuardarAsignacionComisionRequest request, CancellationToken cancellationToken = default);
    Task QuitarAsync(int comisionId, int asignacionId, CancellationToken cancellationToken = default);
    Task<ReubicacionDto> ReubicarAsync(int comisionId, int asignacionId, ReubicarAsignacionRequest request, CancellationToken cancellationToken = default);
}
