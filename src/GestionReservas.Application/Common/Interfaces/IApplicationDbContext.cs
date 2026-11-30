using GestionReservas.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace GestionReservas.Application.Common.Interfaces;

/// <summary>Tablas académicas cuyas filas pueden bloquearse.</summary>
public enum FilaAcademica
{
    CicloLectivo,
    Materia,
    Cursada,
    Comision
}

/// <summary>
/// Contrato para el contexto de persistencia accesible desde la capa de aplicación.
/// </summary>
public interface IApplicationDbContext
{
    DatabaseFacade Database { get; }

    DbSet<Usuario> Usuarios { get; }
    DbSet<Rol> Roles { get; }
    DbSet<Permiso> Permisos { get; }
    DbSet<UsuarioRol> UsuarioRoles { get; }
    DbSet<RolPermiso> RolPermisos { get; }
    DbSet<Departamento> Departamentos { get; }
    DbSet<TipoEspacio> TiposEspacio { get; }
    DbSet<Espacio> Espacios { get; }
    DbSet<Equipamiento> Equipamientos { get; }
    DbSet<EspacioEquipamiento> EspaciosEquipamiento { get; }
    DbSet<Reserva> Reservas { get; }
    DbSet<ReservaEquipamiento> ReservasEquipamiento { get; }
    DbSet<Bloqueo> Bloqueos { get; }
    DbSet<Notificacion> Notificaciones { get; }
    DbSet<Auditoria> Auditorias { get; }
    DbSet<CicloLectivo> CiclosLectivos { get; }
    DbSet<Materia> Materias { get; }
    DbSet<Cursada> Cursadas { get; }
    DbSet<Comision> Comisiones { get; }
    DbSet<AsignacionEspacio> AsignacionesEspacio { get; }
    DbSet<HistorialMatricula> HistorialesMatricula { get; }
    DbSet<PeriodoLectivo> PeriodosLectivos { get; }

    /// <summary>Adquiere un advisory lock transaccional (pg_advisory_xact_lock) para serializar operaciones por clave.</summary>
    Task AcquireAdvisoryXactLockAsync(long key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Bloquea una fila hasta el final de la transacción en curso. Orden obligatorio para evitar interbloqueos:
    /// ciclo, materia, cursada, comisión y por último los espacios (advisory lock) en orden de id.
    /// </summary>
    Task BloquearFilaAsync(FilaAcademica fila, int id, bool compartido = false, CancellationToken cancellationToken = default);

    /// <summary>Crea la cursada de la materia en el período si no existe. Es segura ante pedidos simultáneos.</summary>
    Task AsegurarCursadaAsync(int materiaId, int cicloLectivoId, int periodoLectivoId, string periodo, CancellationToken cancellationToken = default);

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

