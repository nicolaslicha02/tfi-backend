using Microsoft.AspNetCore.Mvc;

namespace GestionReservas.Api.Middlewares;

/// <summary>
/// Respuesta 400 para pedidos que no se pueden interpretar (JSON inválido o tipos incorrectos).
/// </summary>
public static class InvalidRequestResponse
{
    public static IActionResult Create(ActionContext context)
    {
        var problem = new ValidationProblemDetails(context.ModelState)
        {
            Type = "https://httpstatuses.com/400",
            Title = "Error de validación",
            Status = StatusCodes.Status400BadRequest,
            Instance = context.HttpContext.Request.Path
        };

        var fields = problem.Errors.Keys
            .Select(key => key.StartsWith("$.", StringComparison.Ordinal) ? key[2..] : key)
            .Where(key => key is not ("" or "$" or "request"))
            .Distinct()
            .ToList();
        problem.Detail = fields.Count > 0
            ? $"La solicitud tiene datos faltantes o con formato inválido. Revisá: {string.Join(", ", fields)}."
            : "La solicitud está vacía o tiene un formato inválido.";

        var result = new BadRequestObjectResult(problem);
        result.ContentTypes.Add("application/problem+json");
        return result;
    }
}
