using GestionReservas.Application.Common.Interfaces;
using GestionReservas.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GestionReservas.Infrastructure.Persistence;

/// <summary>
/// Contexto principal de Entity Framework Core para PostgreSQL.
/// </summary>
public class ApplicationDbContext : DbContext, IApplicationDbContext
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
        : base(options)
    {
    }

    public DbSet<Usuario> Usuarios => Set<Usuario>();
    public DbSet<Rol> Roles => Set<Rol>();
    public DbSet<Permiso> Permisos => Set<Permiso>();
    public DbSet<UsuarioRol> UsuarioRoles => Set<UsuarioRol>();
    public DbSet<RolPermiso> RolPermisos => Set<RolPermiso>();
    public DbSet<Departamento> Departamentos => Set<Departamento>();
    public DbSet<TipoEspacio> TiposEspacio => Set<TipoEspacio>();
    public DbSet<Espacio> Espacios => Set<Espacio>();
    public DbSet<Equipamiento> Equipamientos => Set<Equipamiento>();
    public DbSet<EspacioEquipamiento> EspaciosEquipamiento => Set<EspacioEquipamiento>();
    public DbSet<Reserva> Reservas => Set<Reserva>();
    public DbSet<ReservaEquipamiento> ReservasEquipamiento => Set<ReservaEquipamiento>();
    public DbSet<Bloqueo> Bloqueos => Set<Bloqueo>();
    public DbSet<Notificacion> Notificaciones => Set<Notificacion>();
    public DbSet<Auditoria> Auditorias => Set<Auditoria>();
    public DbSet<CicloLectivo> CiclosLectivos => Set<CicloLectivo>();
    public DbSet<Materia> Materias => Set<Materia>();
    public DbSet<Cursada> Cursadas => Set<Cursada>();
    public DbSet<Comision> Comisiones => Set<Comision>();
    public DbSet<AsignacionEspacio> AsignacionesEspacio => Set<AsignacionEspacio>();
    public DbSet<HistorialMatricula> HistorialesMatricula => Set<HistorialMatricula>();
    public DbSet<PeriodoLectivo> PeriodosLectivos => Set<PeriodoLectivo>();

    public async Task BloquearFilaAsync(FilaAcademica fila, int id, bool compartido = false, CancellationToken cancellationToken = default)
    {
        // El nombre de la tabla sale de un conjunto cerrado; el id viaja como parámetro.
        var tabla = fila switch
        {
            FilaAcademica.CicloLectivo => "CiclosLectivos",
            FilaAcademica.Materia => "Materias",
            FilaAcademica.Cursada => "Cursadas",
            FilaAcademica.Comision => "Comisiones",
            _ => throw new ArgumentOutOfRangeException(nameof(fila), fila, null)
        };
        var sql = "SELECT 1 FROM \"" + tabla + "\" WHERE \"Id\" = {0} " + (compartido ? "FOR SHARE" : "FOR UPDATE");
        await Database.ExecuteSqlRawAsync(sql, new object[] { id }, cancellationToken);
    }

    public async Task AsegurarCursadaAsync(int materiaId, int cicloLectivoId, int periodoLectivoId, string periodo, CancellationToken cancellationToken = default)
    {
        await Database.ExecuteSqlInterpolatedAsync(
            $@"INSERT INTO ""Cursadas"" (""MateriaId"", ""CicloLectivoId"", ""PeriodoLectivoId"", ""Periodo"")
               VALUES ({materiaId}, {cicloLectivoId}, {periodoLectivoId}, {periodo})
               ON CONFLICT (""MateriaId"", ""PeriodoLectivoId"") DO NOTHING",
            cancellationToken);
    }

    public async Task AcquireAdvisoryXactLockAsync(long key, CancellationToken cancellationToken = default)
    {
        await Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({key})", cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Aplica todas las configuraciones IEntityTypeConfiguration del ensamblado de Infrastructure
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);
    }
}

