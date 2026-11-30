using GestionReservas.Application.Features.Academico.DTOs;

namespace GestionReservas.Application.Features.Academico;

public interface ICiclosLectivosService
{
    Task<IReadOnlyList<CicloLectivoDto>> ListarAsync(CancellationToken cancellationToken = default);
    Task<CicloLectivoDto> ObtenerAsync(int id, CancellationToken cancellationToken = default);
    Task<CicloLectivoDto> CrearAsync(GuardarCicloLectivoRequest request, CancellationToken cancellationToken = default);
    Task<CicloLectivoDto> ActualizarAsync(int id, GuardarCicloLectivoRequest request, CancellationToken cancellationToken = default);
    Task<CicloLectivoDto> ActivarAsync(int id, CancellationToken cancellationToken = default);
    Task<CicloLectivoDto> DesactivarAsync(int id, CancellationToken cancellationToken = default);
}
