using System.Text.Json.Serialization;

namespace backend.Infrastructure.Providers.FlightApi.Models;

public record FlightApiOneWayResponse
{
    [JsonRequired, JsonPropertyName("itineraries")]
    public List<FlightApiItinerary> Itineraries { get; init; } = [];

    [JsonPropertyName("legs")]
    public List<FlightApiLeg> Legs { get; init; } = [];

    [JsonPropertyName("segments")]
    public List<FlightApiSegment> Segments { get; init; } = [];

    [JsonPropertyName("places")]
    public List<FlightApiPlace> Places { get; init; } = [];

    [JsonPropertyName("carriers")]
    public List<FlightApiCarrier> Carriers { get; init; } = [];

    [JsonPropertyName("agents")]
    public List<FlightApiAgent> Agents { get; init; } = [];

    internal Dictionary<string, FlightApiSegment> GetSegmentsById() =>
        Segments.GroupBy(segment => segment.Id).ToDictionary(
            group => group.Key,
            group => group.OrderByDescending(segment => segment.Departure != default && segment.Arrival != default)
                .ThenByDescending(segment => segment.Duration > 0)
                .ThenByDescending(segment => segment.MarketingCarrierId.HasValue && !string.IsNullOrWhiteSpace(segment.MarketingFlightNumber))
                .First());

    internal Dictionary<string, FlightApiLeg> GetLegsById(IReadOnlyDictionary<string, FlightApiSegment> segments) =>
        Legs.Where(leg => leg.HasUsableSchedule(segments)).GroupBy(leg => leg.Id).ToDictionary(
            group => group.Key,
            group => group.FirstOrDefault(leg => leg.Duration > 0) ?? group.First());
}
