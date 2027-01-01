using System.Text.Json;
using backend.Infrastructure.Models;
using backend.Infrastructure.Providers.FlightApi.Models;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace backend.Infrastructure.Caching;

public sealed class RedisProviderResponseCache(
    IConnectionMultiplexer connectionMultiplexer,
    IOptions<RedisOptions> options) : IProviderResponseCache
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly IDatabase _database = connectionMultiplexer.GetDatabase();
    private readonly TimeSpan _fareTtl = TimeSpan.FromMinutes(options.Value.FlightApiOneWayTtlMinutes);
    private readonly TimeSpan _airportTtl = TimeSpan.FromMinutes(options.Value.AirportDataTtlMinutes);

    public async Task<T?> GetAsync<T>(string cacheKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var cachedValue = await _database.StringGetAsync(cacheKey).WaitAsync(cancellationToken);
        if (cachedValue.IsNullOrEmpty)
        {
            return default;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return JsonSerializer.Deserialize<T>(cachedValue.ToString(), SerializerOptions);
    }

    public async Task SetAsync<T>(string cacheKey, T response, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var payload = JsonSerializer.Serialize(response, SerializerOptions);
        var ttl = response is FlightApiCodeLookupResponse ? _airportTtl : _fareTtl;
        await _database.StringSetAsync(cacheKey, payload, ttl).WaitAsync(cancellationToken);
    }
}
