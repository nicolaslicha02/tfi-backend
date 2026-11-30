using ValidationException = GestionReservas.Application.Common.Exceptions.ValidationException;

namespace GestionReservas.Application.Features.Academico;

/// <summary>
/// Acumula los errores de una solicitud para informarlos juntos en un único 400.
/// </summary>
public sealed class ErroresDeEntrada
{
    private readonly Dictionary<string, List<string>> _errores = new();

    public void Agregar(string campo, string mensaje)
    {
        if (!_errores.TryGetValue(campo, out var mensajes))
        {
            _errores[campo] = mensajes = new List<string>();
        }

        mensajes.Add(mensaje);
    }

    /// <summary>Valida un texto obligatorio. Devuelve el valor sin espacios laterales.</summary>
    public string Texto(string campo, string? valor, int maximo, string nombre)
    {
        var limpio = valor?.Trim() ?? string.Empty;
        if (limpio.Length == 0)
        {
            Agregar(campo, $"Debe indicar {nombre}.");
        }
        else if (limpio.Length > maximo)
        {
            Agregar(campo, $"El texto de {nombre} no puede superar los {maximo} caracteres.");
        }
        else if (limpio.Any(char.IsControl))
        {
            // PostgreSQL rechaza algunos caracteres de control y el pedido terminaría en 500.
            Agregar(campo, $"El texto de {nombre} contiene caracteres no permitidos.");
        }

        return limpio;
    }

    /// <summary>
    /// Valida un texto libre opcional, que admite saltos de línea. Devuelve null si está vacío.
    /// </summary>
    public string? TextoOpcional(string campo, string? valor, int maximo, string nombre)
    {
        var limpio = valor?.Trim();
        if (string.IsNullOrEmpty(limpio))
        {
            return null;
        }
        if (limpio.Length > maximo)
        {
            Agregar(campo, $"El texto de {nombre} no puede superar los {maximo} caracteres.");
        }
        else if (limpio.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
        {
            Agregar(campo, $"El texto de {nombre} contiene caracteres no permitidos.");
        }

        return limpio;
    }

    public int IdObligatorio(string campo, int? valor, string nombre)
    {
        if (valor is not > 0)
        {
            Agregar(campo, $"Debe indicar {nombre}.");
        }

        return valor ?? 0;
    }

    public void LanzarSiHay()
    {
        if (_errores.Count > 0)
        {
            throw new ValidationException(_errores.ToDictionary(e => e.Key, e => e.Value.ToArray()));
        }
    }
}
