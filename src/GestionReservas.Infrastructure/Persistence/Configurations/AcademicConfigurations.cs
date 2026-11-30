using GestionReservas.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GestionReservas.Infrastructure.Persistence.Configurations;

public class CicloLectivoConfiguration : IEntityTypeConfiguration<CicloLectivo>
{
    public void Configure(EntityTypeBuilder<CicloLectivo> builder)
    {
        builder.ToTable("CiclosLectivos");

        builder.HasKey(c => c.Id);

        builder.Property(c => c.Anio)
            .IsRequired();

        builder.HasIndex(c => c.Anio)
            .IsUnique();

        builder.Property(c => c.Nombre)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(c => c.FechaInicio)
            .IsRequired();

        builder.Property(c => c.FechaFin)
            .IsRequired();

        builder.Property(c => c.Activo)
            .IsRequired()
            .HasDefaultValue(true)
            // Sin el sentinel, EF interpretaría false como "sin valor" y la base guardaría true.
            .HasSentinel(true);
    }
}

public class PeriodoLectivoConfiguration : IEntityTypeConfiguration<PeriodoLectivo>
{
    public void Configure(EntityTypeBuilder<PeriodoLectivo> builder)
    {
        builder.ToTable("PeriodosLectivos", t =>
            t.HasCheckConstraint("CK_PeriodoLectivo_FechasOrdenadas", "\"FechaFin\" >= \"FechaInicio\""));

        builder.HasKey(p => p.Id);

        builder.Property(p => p.Tipo).IsRequired();
        builder.Property(p => p.FechaInicio).IsRequired();
        builder.Property(p => p.FechaFin).IsRequired();

        builder.HasIndex(p => new { p.CicloLectivoId, p.Tipo }).IsUnique();

        builder.HasOne(p => p.CicloLectivo)
            .WithMany(c => c.Periodos)
            .HasForeignKey(p => p.CicloLectivoId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public class MateriaConfiguration : IEntityTypeConfiguration<Materia>
{
    public void Configure(EntityTypeBuilder<Materia> builder)
    {
        builder.ToTable("Materias");

        builder.HasKey(m => m.Id);

        builder.Property(m => m.Codigo)
            .IsRequired()
            .HasMaxLength(50);

        builder.HasIndex(m => m.Codigo)
            .IsUnique();

        builder.Property(m => m.Nombre)
            .IsRequired()
            .HasMaxLength(150);

        builder.HasOne(m => m.Departamento)
            .WithMany(d => d.Materias)
            .HasForeignKey(m => m.DepartamentoId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public class CursadaConfiguration : IEntityTypeConfiguration<Cursada>
{
    public void Configure(EntityTypeBuilder<Cursada> builder)
    {
        builder.ToTable("Cursadas");

        builder.HasKey(c => c.Id);

        builder.Property(c => c.Periodo)
            .IsRequired()
            .HasMaxLength(50);

        builder.HasOne(c => c.Materia)
            .WithMany(m => m.Cursadas)
            .HasForeignKey(c => c.MateriaId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(c => c.CicloLectivo)
            .WithMany(cl => cl.Cursadas)
            .HasForeignKey(c => c.CicloLectivoId)
            .OnDelete(DeleteBehavior.Restrict);

        // La clave compuesta impide que el período pertenezca a un ciclo distinto del de la cursada.
        builder.HasOne(c => c.PeriodoLectivo)
            .WithMany(p => p.Cursadas)
            .HasForeignKey(c => new { c.PeriodoLectivoId, c.CicloLectivoId })
            .HasPrincipalKey(p => new { p.Id, p.CicloLectivoId })
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(c => new { c.MateriaId, c.PeriodoLectivoId }).IsUnique();
    }
}

public class ComisionConfiguration : IEntityTypeConfiguration<Comision>
{
    public void Configure(EntityTypeBuilder<Comision> builder)
    {
        // La unicidad del código dentro de la cursada, sin distinguir mayúsculas ni espacios laterales,
        // usa un índice funcional que se crea por SQL en la migración AddPeriodosLectivos.
        builder.ToTable("Comisiones", t =>
            t.HasCheckConstraint("CK_Comision_InscriptosNoNegativos", "\"CantidadInscriptos\" >= 0"));

        builder.HasKey(c => c.Id);

        builder.Property(c => c.Codigo)
            .IsRequired()
            .HasMaxLength(50);

        builder.Property(c => c.Turno)
            .IsRequired()
            .HasMaxLength(50);

        builder.Property(c => c.Modalidad)
            .IsRequired()
            .HasMaxLength(30)
            .HasDefaultValue("Presencial");

        builder.Property(c => c.CantidadInscriptos)
            .IsRequired();

        builder.HasOne(c => c.Cursada)
            .WithMany(cu => cu.Comisiones)
            .HasForeignKey(c => c.CursadaId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class AsignacionEspacioConfiguration : IEntityTypeConfiguration<AsignacionEspacio>
{
    public void Configure(EntityTypeBuilder<AsignacionEspacio> builder)
    {
        builder.ToTable("AsignacionesEspacio", t => t.HasCheckConstraint(
            "CK_AsignacionEspacio_VigenciaOrdenada",
            "\"VigenteDesde\" IS NULL OR \"VigenteHasta\" IS NULL OR \"VigenteHasta\" >= \"VigenteDesde\""));

        builder.HasKey(a => a.Id);

        builder.HasOne<AsignacionEspacio>()
            .WithMany()
            .HasForeignKey(a => a.ReemplazaAsignacionId)
            .OnDelete(DeleteBehavior.SetNull);

        // Cada asignación puede ser reemplazada por una sola: la cadena de reubicaciones no se bifurca.
        builder.HasIndex(a => a.ReemplazaAsignacionId).IsUnique();

        builder.Property(a => a.DiaSemana)
            .IsRequired();

        builder.Property(a => a.HoraInicio)
            .IsRequired();

        builder.Property(a => a.HoraFin)
            .IsRequired();

        builder.HasOne(a => a.Comision)
            .WithMany(c => c.Asignaciones)
            .HasForeignKey(a => a.ComisionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(a => a.Espacio)
            .WithMany(e => e.Asignaciones)
            .HasForeignKey(a => a.EspacioId)
            .OnDelete(DeleteBehavior.Restrict);

        // Índice compuesto para validación de cronograma académico oficial
        builder.HasIndex(a => new { a.EspacioId, a.DiaSemana, a.HoraInicio, a.HoraFin });
    }
}

public class HistorialMatriculaConfiguration : IEntityTypeConfiguration<HistorialMatricula>
{
    public void Configure(EntityTypeBuilder<HistorialMatricula> builder)
    {
        builder.ToTable("HistorialesMatricula", t =>
            t.HasCheckConstraint("CK_HistorialMatricula_CursantesNoNegativos", "\"CantidadCursantes\" >= 0"));

        builder.HasKey(h => h.Id);

        builder.Property(h => h.FechaDato)
            .IsRequired();

        builder.Property(h => h.CantidadCursantes)
            .IsRequired();

        builder.Property(h => h.FechaCarga)
            .IsRequired();

        builder.Property(h => h.Observaciones)
            .HasMaxLength(300);

        // Sin cascada: la base impide borrar una comisión que tiene cursantes cargados.
        builder.HasOne(h => h.Comision)
            .WithMany(c => c.HistorialMatriculas)
            .HasForeignKey(h => h.ComisionId)
            .OnDelete(DeleteBehavior.Restrict);

        // Acompaña la búsqueda del registro actual: fecha del dato y orden de carga.
        builder.HasIndex(h => new { h.ComisionId, h.FechaDato, h.Id });
    }
}
