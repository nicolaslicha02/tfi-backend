using GestionReservas.Application.Common.Exceptions;
using GestionReservas.Application.Common.Interfaces;
using GestionReservas.Application.Features.Academico.DTOs;
using GestionReservas.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using ValidationException = GestionReservas.Application.Common.Exceptions.ValidationException;

namespace GestionReservas.Application.Features.Academico.Services;

/// <summary>
/// Consulta de materias por departamento. Solo el Administrador las crea o modifica.
/// </summary>
public sealed class MateriasService : IMateriasService
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly TimeProvider _reloj;

    public MateriasService(IApplicationDbContext context, ICurrentUserService currentUser, TimeProvider reloj)
    {
        _context = context;
        _currentUser = currentUser;
        _reloj = reloj;
    }

    public async Task<IReadOnlyList<MateriaDto>> ListarAsync(int? departamentoId, CancellationToken cancellationToken = default)
    {
        _currentUser.ValidarPuedeConsultar();
        if (departamentoId is <= 0)
        {
            throw new ValidationException("departamentoId", "departamentoId debe ser mayor que cero.");
        }

        return await _context.Materias.AsNoTracking()
            .Where(m => departamentoId == null || m.DepartamentoId == departamentoId)
            .OrderBy(m => m.Codigo)
            .Select(m => new MateriaDto(m.Id, m.Codigo, m.Nombre, m.DepartamentoId, m.Departamento.Nombre))
            .ToListAsync(cancellationToken);
    }

    public async Task<MateriaDto> CrearAsync(GuardarMateriaRequest request, CancellationToken cancellationToken = default)
    {
        _currentUser.ValidarEsAdministrador("materias");
        var datos = LeerDatos(request);
        var departamento = await ObtenerDepartamentoAsync(datos.DepartamentoId, cancellationToken);
        await ValidarCodigoLibreAsync(datos.Codigo, null, cancellationToken);

        var materia = new Materia { Codigo = datos.Codigo, Nombre = datos.Nombre, DepartamentoId = departamento.Id };
        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        _context.Materias.Add(materia);
        await _context.SaveChangesAsync(cancellationToken);
        await AuditarAsync("CrearMateria", materia, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new MateriaDto(materia.Id, materia.Codigo, materia.Nombre, departamento.Id, departamento.Nombre);
    }

    public async Task<MateriaDto> ActualizarAsync(int id, GuardarMateriaRequest request, CancellationToken cancellationToken = default)
    {
        _currentUser.ValidarEsAdministrador("materias");
        var datos = LeerDatos(request);

        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        // El bloqueo exclusivo evita que se cargue una comisión mientras se cambia el departamento.
        await _context.BloquearFilaAsync(FilaAcademica.Materia, id, cancellationToken: cancellationToken);
        var materia = await _context.Materias.FirstOrDefaultAsync(m => m.Id == id, cancellationToken)
            ?? throw new NotFoundException("No se encontró la materia indicada.");
        var departamento = await ObtenerDepartamentoAsync(datos.DepartamentoId, cancellationToken);
        await ValidarCodigoLibreAsync(datos.Codigo, id, cancellationToken);

        if (materia.DepartamentoId != departamento.Id &&
            await _context.Comisiones.AnyAsync(c => c.Cursada.MateriaId == id, cancellationToken))
        {
            throw new ConflictException("No se puede cambiar el departamento de una materia que tiene comisiones.");
        }

        materia.Codigo = datos.Codigo;
        materia.Nombre = datos.Nombre;
        materia.DepartamentoId = departamento.Id;
        await AuditarAsync("ModificarMateria", materia, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new MateriaDto(materia.Id, materia.Codigo, materia.Nombre, departamento.Id, departamento.Nombre);
    }

    private static (string Codigo, string Nombre, int DepartamentoId) LeerDatos(GuardarMateriaRequest request)
    {
        var errores = new ErroresDeEntrada();
        var codigo = errores.Texto("codigo", request.Codigo, 50, "el código de la materia").ToUpperInvariant();
        var nombre = errores.Texto("nombre", request.Nombre, 150, "el nombre de la materia");
        var departamentoId = errores.IdObligatorio("departamentoId", request.DepartamentoId, "el departamento");
        errores.LanzarSiHay();
        return (codigo, nombre, departamentoId);
    }

    private async Task<Departamento> ObtenerDepartamentoAsync(int id, CancellationToken ct) =>
        await _context.Departamentos.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct)
        ?? throw new NotFoundException("No se encontró el departamento indicado.");

    private async Task ValidarCodigoLibreAsync(string codigo, int? excluirId, CancellationToken ct)
    {
        if (await _context.Materias.AnyAsync(m => m.Codigo.ToUpper() == codigo && m.Id != excluirId, ct))
        {
            throw new ConflictException($"Ya existe una materia con el código '{codigo}'.");
        }
    }

    private async Task AuditarAsync(string accion, Materia materia, CancellationToken ct)
    {
        _context.RegistrarAuditoria(_currentUser, _reloj.AhoraUtc(), accion, "Materia", materia.Id,
            "Gestión de materias",
            $"Materia {materia.Codigo} - {materia.Nombre}; departamento #{materia.DepartamentoId}.");
        await _context.SaveChangesAsync(ct);
    }
}
