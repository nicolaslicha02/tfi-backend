using FluentValidation.Results;

namespace GestionReservas.Application.Common.Exceptions;

/// <summary>
/// Excepción lanzada ante fallos en las validaciones de negocio o DTOs (HTTP 400).
/// </summary>
public class ValidationException : Exception
{
    public IDictionary<string, string[]> Errors { get; }

    public ValidationException()
        : base("Se produjeron uno o más errores de validación.")
    {
        Errors = new Dictionary<string, string[]>();
    }

    public ValidationException(IEnumerable<ValidationFailure> failures)
        : this()
    {
        Errors = failures
            .GroupBy(e => e.PropertyName, e => e.ErrorMessage)
            .ToDictionary(failureGroup => failureGroup.Key, failureGroup => failureGroup.ToArray());
    }

    public ValidationException(IDictionary<string, string[]> errors)
        : this()
    {
        Errors = errors;
    }

    /// <summary>Mensajes concretos para el campo "detail", que los clientes muestran tal cual.</summary>
    public string Detalle
    {
        get
        {
            var mensajes = Errors.Values.SelectMany(v => v).Where(m => !string.IsNullOrWhiteSpace(m)).Distinct().ToList();
            return mensajes.Count > 0 ? string.Join(" ", mensajes) : Message;
        }
    }

    public ValidationException(string propertyName, string errorMessage)
        : this()
    {
        Errors = new Dictionary<string, string[]>
        {
            { propertyName, new[] { errorMessage } }
        };
    }
}
