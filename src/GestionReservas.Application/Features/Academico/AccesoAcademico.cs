using GestionReservas.Application.Common.Exceptions;
using GestionReservas.Application.Common.Interfaces;
using GestionReservas.Domain.Entities;

namespace GestionReservas.Application.Features.Academico;

/// <summary>
/// Controles de rol del módulo académico y registro de auditoría. Se validan en el servicio para que
/// el rechazo llegue como ProblemDetails con un detalle legible.
/// </summary>
public static class AccesoAcademico
{
    public static void ValidarPuedeConsultar(this ICurrentUserService usuario)
    {
        if (!usuario.IsInRole("Administrador") && !usuario.IsInRole("SecretariaAcademica") && !usuario.IsInRole("ResponsableEspacio"))
        {
            throw new ForbiddenException("No posee permisos para consultar la estructura académica.");
        }
    }

    public static void ValidarEsAdministrador(this ICurrentUserService usuario, string recurso)
    {
        if (!usuario.IsInRole("Administrador"))
        {
            throw new ForbiddenException($"Solo el Administrador puede gestionar {recurso}.");
        }
    }

    public static void ValidarPermiso(this ICurrentUserService usuario, string permiso)
    {
        if (!usuario.HasPermission(permiso))
        {
            throw new ForbiddenException($"No posee el permiso '{permiso}' requerido para esta operación.");
        }
    }

    /// <summary>Agrega el evento al contexto con la identidad del actor. No guarda cambios.</summary>
    public static void RegistrarAuditoria(
        this IApplicationDbContext context,
        ICurrentUserService usuario,
        DateTime fechaUtc,
        string accion,
        string entidad,
        int entidadId,
        string motivo,
        string detalle)
    {
        context.Auditorias.Add(new Auditoria
        {
            UsuarioId = usuario.UsuarioId,
            UsuarioNombre = usuario.NombreCompleto,
            UsuarioEmail = usuario.Email,
            Rol = string.Join(", ", usuario.Roles),
            FechaHora = fechaUtc,
            Accion = accion,
            Entidad = entidad,
            EntidadId = entidadId.ToString(),
            Motivo = motivo,
            Detalle = detalle
        });
    }
}
