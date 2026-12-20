using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AgriSage.Infrastructure.Caching;

public sealed class CatalogReadCache(ICatalogCacheBackend backend, AgriSageDbContext context) : ICatalogReadCache
{
    public async Task<T> GetOrCreateAsync<T>(string area, object parameters, Func<Task<T>> load,
        CancellationToken cancellationToken) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Do not read shared cache or publish uncommitted rows from a transaction.
        if (context.Database.CurrentTransaction is not null || System.Transactions.Transaction.Current is not null)
            return await load();
        var generation = await backend.GenerationAsync(cancellationToken);
        if (string.IsNullOrEmpty(generation)) return await load();
        // Cloned databases preserve Store/Product IDs. A shared Redis prefix must never let a
        // different database or rehearsal schema supply this database's catalog/prices.
        // Exclude credentials so password rotation does not change the data identity.
        var connection = new NpgsqlConnectionStringBuilder(context.Database.GetConnectionString() ?? "");
        var source = new { host = connection.Host?.ToLowerInvariant(), connection.Port, connection.Database,
            connection.Username, connection.SearchPath, connection.Options, schema = context.Model.GetDefaultSchema() };
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { source, area, parameters, type = typeof(T).FullName }))));
        var key = generation + ":" + hash;
        var cached = await backend.GetAsync(key, cancellationToken);
        if (cached is not null)
        {
            try
            {
                var value = JsonSerializer.Deserialize<T>(cached);
                if (value is not null) return value;
            }
            catch (JsonException) { /* Old/incompatible payloads are cache misses. */ }
        }
        // DB exceptions propagate normally. A concurrent write changes the generation, so a slow
        // reader can only fill the obsolete namespace (which expires), never resurrect stale rows.
        var result = await load();
        await backend.SetAsync(key, JsonSerializer.Serialize(result), cancellationToken);
        return result;
    }
}
