using System.Globalization;
using System.Text.Json.Serialization;

namespace backend.Infrastructure.Providers.FlightApi.Models;

public record FlightApiPrice
{
    [JsonPropertyName("amount")]
    public decimal Amount { get; init; }

    internal static decimal? FromBookingLink(string? link)
    {
        // FlightApi sends both relative and absolute booking links.
        if (string.IsNullOrWhiteSpace(link)) return null;
        var pathAndQuery = link.Split('#', 2)[0];
        var queryStart = pathAndQuery.IndexOf('?');
        if (queryStart < 0) return null;

        foreach (var pair in pathAndQuery[(queryStart + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length != 2 || !string.Equals(parts[0], "ticket_price", StringComparison.OrdinalIgnoreCase))
                continue;

            var price = Uri.UnescapeDataString(parts[1]).Trim();
            // Invariant parsing otherwise treats a decimal comma as a thousands separator.
            if (price.Split(',') is [var units, { Length: 1 or 2 } fraction])
                price = $"{units.Replace(".", string.Empty)}.{fraction}";

            if (decimal.TryParse(price, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) && amount > 0)
                return amount;
        }

        return null;
    }
}
