namespace GestionReservas.Application.Features.Comisiones.DTOs;

public sealed record ComisionListadoDto(
    int Id,
    string Codigo,
    string MateriaCodigo,
    string MateriaNombre,
    int DepartamentoId,
    string DepartamentoNombre,
    int AnioCursada,
    string Periodo,
    string Turno,
    string Modalidad,
    int AlumnosInscriptos,
    string EstadoAsignacion,
    IReadOnlyList<AsignacionComisionDto> Asignaciones,
    int MateriaId,
    int CicloLectivoId,
    int PeriodoLectivoId,
    DateOnly CicloFechaInicio,
    DateOnly CicloFechaFin,
    DateOnly PeriodoFechaInicio,
    DateOnly PeriodoFechaFin,
    bool CicloActivo,
    bool CapacidadExcedida,
    int? CursantesActuales,
    DateOnly? FechaCursantes,
    IReadOnlyList<AsignacionComisionDto> AsignacionesAnteriores);

/// <summary>Situación de una asignación respecto del día de hoy.</summary>
public enum EstadoVigencia
{
    Actual,
    Programada,
    Anterior
}

/// <param name="VigenteDesde">Primer día en que rige, ya recortado por las fechas del período.</param>
/// <param name="VigenteHasta">Último día en que rige, ya recortado por las fechas del período.</param>
/// <param name="ReemplazaAsignacionId">Asignación que reemplazó mediante una reubicación.</param>
public sealed record AsignacionComisionDto(
    int Id,
    int EspacioId,
    string EspacioCodigo,
    string EspacioNombre,
    DayOfWeek DiaSemana,
    TimeSpan HoraInicio,
    TimeSpan HoraFin,
    int CapacidadMaxima,
    bool CapacidadExcedida,
    DateOnly VigenteDesde,
    DateOnly VigenteHasta,
    EstadoVigencia EstadoVigencia,
    int? ReemplazaAsignacionId);

// El aula es obligatoria: dejar una comisión sin aula desde una fecha no está contemplado.
public sealed record ReubicarAsignacionRequest(
    DateOnly? VigenteDesde,
    int? EspacioId,
    DayOfWeek? DiaSemana,
    TimeSpan? HoraInicio,
    TimeSpan? HoraFin);

public sealed record ReubicacionDto(
    AsignacionComisionDto Anterior,
    AsignacionComisionDto Nueva);

public sealed record GuardarAsignacionComisionRequest(
    int EspacioId,
    DayOfWeek DiaSemana,
    TimeSpan HoraInicio,
    TimeSpan HoraFin);

// Los campos son anulables para distinguir un dato ausente de su valor por defecto y responder 400.
public sealed record GuardarComisionRequest(
    int? MateriaId,
    int? CicloLectivoId,
    int? PeriodoLectivoId,
    string? Codigo,
    string? Turno,
    string? Modalidad,
    int? AlumnosInscriptos,
    IReadOnlyList<AsignacionDeComisionRequest?>? Asignaciones);

/// <summary>Elemento de la lista de asignaciones. Con Id corrige una existente; sin Id crea una nueva.</summary>
public sealed record AsignacionDeComisionRequest(
    int? Id,
    int? EspacioId,
    DayOfWeek? DiaSemana,
    TimeSpan? HoraInicio,
    TimeSpan? HoraFin);

public sealed record HistorialAsignacionDto(
    DateTime FechaHora,
    string Accion,
    int? UsuarioId,
    string? UsuarioNombre,
    string? Rol,
    string? Detalle);
