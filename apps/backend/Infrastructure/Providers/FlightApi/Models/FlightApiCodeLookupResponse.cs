using System.Text.Json.Serialization;

namespace backend.Infrastructure.Providers.FlightApi.Models;

public record FlightApiCodeLookupResponse
{
    [JsonRequired, JsonPropertyName("data")]
    public List<FlightApiCodeLookupItem> Data { get; init; } = [];
}
