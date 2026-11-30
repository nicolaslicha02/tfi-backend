using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace GestionReservas.Tests.Infrastructure;

/// <summary>
/// Detiene el pedido que lo solicite justo antes de confirmar su transacción: ya hizo todas sus validaciones
/// y escrituras, conserva sus bloqueos y nada de eso es visible para los demás. Sirve para forzar un cruce
/// entre dos operaciones en vez de esperar que ocurra por casualidad. Solo existe en las pruebas y solo
/// afecta a los pedidos que envían la cabecera.
/// </summary>
public sealed class PausaAntesDeConfirmar : DbTransactionInterceptor
{
    public const string Cabecera = "X-Prueba-Pausa";

    private readonly IHttpContextAccessor _http;
    private readonly ConcurrentDictionary<string, Pausa> _pausas = new();

    public PausaAntesDeConfirmar(IHttpContextAccessor http) => _http = http;

    public Pausa Crear()
    {
        var pausa = new Pausa(Guid.NewGuid().ToString("N"));
        _pausas[pausa.Id] = pausa;
        return pausa;
    }

    public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction, TransactionEventData eventData, InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        var id = _http.HttpContext?.Request.Headers[Cabecera].ToString();
        if (!string.IsNullOrEmpty(id) && _pausas.TryRemove(id, out var pausa))
        {
            pausa.Llegar(((NpgsqlConnection)transaction.Connection!).ProcessID);
            await pausa.Liberada.WaitAsync(TimeSpan.FromSeconds(60), cancellationToken);
        }

        return result;
    }

    public sealed class Pausa
    {
        private readonly TaskCompletionSource<int> _detenida = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _liberada = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Pausa(string id) => Id = id;

        public string Id { get; }

        /// <summary>Se completa con el id del proceso de PostgreSQL cuando el pedido queda detenido.</summary>
        public Task<int> Detenida => _detenida.Task;

        internal Task Liberada => _liberada.Task;

        internal void Llegar(int procesoDePostgres) => _detenida.TrySetResult(procesoDePostgres);

        public void Liberar() => _liberada.TrySetResult();
    }
}
