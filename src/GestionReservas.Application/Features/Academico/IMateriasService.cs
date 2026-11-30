using GestionReservas.Application.Features.Academico.DTOs;

namespace GestionReservas.Application.Features.Academico;

public interface IMateriasService
{
    Task<IReadOnlyList<MateriaDto>> ListarAsync(int? departamentoId, CancellationToken cancellationToken = default);
    Task<MateriaDto> CrearAsync(GuardarMateriaRequest request, CancellationToken cancellationToken = default);
    Task<MateriaDto> ActualizarAsync(int id, GuardarMateriaRequest request, CancellationToken cancellationToken = default);
}
