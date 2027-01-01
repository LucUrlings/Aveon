using System.Text.Json.Serialization;

namespace backend.Infrastructure.Providers.FlightApi.Models;

public record FlightApiLeg
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("origin_place_id")]
    public int OriginPlaceId { get; init; }

    [JsonPropertyName("destination_place_id")]
    public int DestinationPlaceId { get; init; }

    [JsonPropertyName("departure")]
    public DateTime Departure { get; init; }

    [JsonPropertyName("arrival")]
    public DateTime Arrival { get; init; }

    [JsonPropertyName("segment_ids")]
    public List<string> SegmentIds { get; init; } = [];

    [JsonPropertyName("duration")]
    public int Duration { get; init; }

    internal bool HasUsableSchedule(IReadOnlyDictionary<string, FlightApiSegment> segments) =>
        SegmentIds.Count > 0 && SegmentIds.All(segments.ContainsKey) &&
        GetDeparture(segments) != default && GetArrival(segments) != default;

    internal DateTime GetDeparture(IReadOnlyDictionary<string, FlightApiSegment> segments) =>
        Departure == default ? segments[SegmentIds[0]].Departure : Departure;

    internal DateTime GetArrival(IReadOnlyDictionary<string, FlightApiSegment> segments) =>
        Arrival == default ? segments[SegmentIds[^1]].Arrival : Arrival;
}
