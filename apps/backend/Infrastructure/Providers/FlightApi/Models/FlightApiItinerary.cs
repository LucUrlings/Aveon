using System.Text.Json.Serialization;

namespace backend.Infrastructure.Providers.FlightApi.Models;

public record FlightApiItinerary
{
    private static readonly Uri BookingBaseUrl = new("https://www.skyscanner.nl/");

    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("leg_ids")]
    public List<string> LegIds { get; init; } = [];

    [JsonPropertyName("pricing_options")]
    public List<FlightApiPricingOption> PricingOptions { get; init; } = [];

    [JsonPropertyName("deepLink")]
    public string? DeepLink { get; init; }

    // Cache validation and search results use the same schedule and ticket coverage rules.
    internal IEnumerable<(FlightApiPricingOption Option, FlightApiPricingItem? Item, decimal Amount, string? BookingUrl)>
        GetFares(int expectedLegCount, IReadOnlyDictionary<string, FlightApiLeg> legs,
            IReadOnlyDictionary<string, FlightApiSegment> segments)
    {
        if (LegIds.Count != expectedLegCount || !LegIds.All(legs.ContainsKey)) yield break;
        if (LegIds.Count == 2 && legs[LegIds[1]].GetDeparture(segments) <= legs[LegIds[0]].GetArrival(segments)) yield break;
        var segmentIds = LegIds.SelectMany(id => legs[id].SegmentIds).ToArray();

        // A seller's total can identify split tickets without being offered to other sellers.
        var link = BookingUrl(DeepLink);
        var itineraryPrice = FlightApiPrice.FromBookingLink(link);
        var checkout = link?.Split('#', 2)[0];
        if (checkout is not null && PricingOptions.SelectMany(option => option.Items)
                .Any(item => BookingUrl(item.Url)?.Split('#', 2)[0] == checkout))
            link = null;

        var needsCheckout = false;
        var matchedCheckout = false;
        foreach (var option in PricingOptions)
        {
            var price = option.Price?.Amount > 0 ? option.Price.Amount : (decimal?)null;
            var items = CompleteTickets(option.Items, segmentIds, price ?? itineraryPrice);
            var onlyOffer = PricingOptions.Count == 1 && items.Count <= 1;

            // With no complete item, only the option as a whole can cover the trip.
            foreach (var item in items.DefaultIfEmpty())
            {
                var amount = TicketPrice(item, option.Items.Count == 1 ? price : null) ?? price;
                if (onlyOffer && link is not null) amount ??= itineraryPrice;
                if (!amount.HasValue)
                {
                    needsCheckout = true;
                    continue;
                }

                // Allow rounding for a lone offer. Competing sellers need an exact match.
                var withinRounding = itineraryPrice.HasValue && Math.Abs(itineraryPrice.Value - amount.Value) <= 0.01m;
                var matches = !itineraryPrice.HasValue || amount == itineraryPrice || (onlyOffer && withinRounding);
                var url = BookingUrl(item?.Url) ?? (matches ? link : null);
                if (item is null && option.Items.Count > 0 && url is null)
                {
                    // A rounded split total can still use the whole-trip price if no seller matches it.
                    needsCheckout |= option.Items.Count > 1 && withinRounding;
                    continue;
                }
                matchedCheckout |= matches;
                yield return (option, item, amount.Value, url);
            }
        }

        // Keep an unmatched whole-trip checkout once, without guessing which seller owns it.
        if (needsCheckout && !matchedCheckout && link is not null && itineraryPrice.HasValue)
            yield return (new FlightApiPricingOption(), null, itineraryPrice.Value, link);
    }

    private static decimal? TicketPrice(FlightApiPricingItem? item, decimal? singleTicketTotal = null) =>
        item?.Price?.Amount > 0 ? item.Price.Amount : singleTicketTotal ?? FlightApiPrice.FromBookingLink(item?.Url);

    private static List<FlightApiPricingItem> CompleteTickets(
        List<FlightApiPricingItem> items, string[] segmentIds, decimal? total)
    {
        if (items.Any(item => item.SegmentIds.Count > 0))
            return items.Where(item => segmentIds.All(item.SegmentIds.Contains)).ToList();

        // Without segment IDs, allow a cent of rounding when matching split tickets to the total.
        if (segmentIds.Length < 2 || items.Count < 2 || total is null) return items;
        decimal sum = 0;
        foreach (var item in items)
        {
            if (TicketPrice(item) is not decimal price) return items;
            sum += price;
        }
        return Math.Abs(sum - total.Value) <= 0.01m ? [] : items;
    }

    private static string? BookingUrl(string? rawLink)
    {
        if (string.IsNullOrWhiteSpace(rawLink)) return null;
        if (!Uri.TryCreate(BookingBaseUrl, rawLink.Trim(), out var uri)) return null;
        // Relative and absolute placeholders can resolve to the same homepage.
        return uri != BookingBaseUrl && uri.Scheme is "http" or "https" ? uri.AbsoluteUri : null;
    }
}
