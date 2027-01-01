namespace backend.Features.Search.Models;

public record SearchResultsQuery
{
    private const int DefaultPageSize = 100;
    private const int MaxPageSize = 200;

    public bool? Direct { get; init; }

    public bool? OneStop { get; init; }

    public bool? TwoPlusStop { get; init; }

    public int? ExactStops { get; init; }

    public string? Providers { get; init; }

    public string? Airlines { get; init; }

    public string? DepartureAirports { get; init; }

    public string? ArrivalAirports { get; init; }

    public int? MaxDuration { get; init; }

    public string? DepartureTime { get; init; }

    public string? ArrivalTime { get; init; }

    public string? ReturnDepartureTime { get; init; }

    public string? ReturnArrivalTime { get; init; }

    public string? OutboundLegId { get; init; }

    public string? OutboundPriceOptionId { get; init; }

    public string? ReturnLegId { get; init; }

    public string? Ranking { get; init; }

    public int? Page { get; init; }

    public int? PageSize { get; init; }

    public bool HasStopFilter => Direct.HasValue || OneStop.HasValue || TwoPlusStop.HasValue || ExactStops.HasValue;

    public bool IsPaginationRequested => Page.HasValue || PageSize.HasValue;

    public int GetPage() => Math.Max(Page ?? 1, 1);

    public int GetPageSize() => Math.Clamp(PageSize ?? DefaultPageSize, 1, MaxPageSize);

    public List<string> GetProviders() => ParseStringList(Providers);

    public List<string> GetAirlines() => ParseStringList(Airlines);

    public List<string> GetDepartureAirports() => ParseStringList(DepartureAirports)
        .Select(value => value.ToUpperInvariant())
        .ToList();

    public List<string> GetArrivalAirports() => ParseStringList(ArrivalAirports)
        .Select(value => value.ToUpperInvariant())
        .ToList();

    public (int Min, int Max)? GetDepartureTimeRange() => ParseIntRange(DepartureTime);

    public (int Min, int Max)? GetArrivalTimeRange() => ParseIntRange(ArrivalTime);

    public (int Min, int Max)? GetReturnDepartureTimeRange() => ParseIntRange(ReturnDepartureTime);

    public (int Min, int Max)? GetReturnArrivalTimeRange() => ParseIntRange(ReturnArrivalTime);

    public string? GetOutboundLegId() => NormalizeString(OutboundLegId);

    public string? GetReturnLegId() => NormalizeString(ReturnLegId);

    private static List<string> ParseStringList(string? value) =>
        (value ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(item => item.Replace("%2C", ",").Replace("%25", "%"))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static (int Min, int Max)? ParseIntRange(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var parts = value.Split('-', 2, StringSplitOptions.TrimEntries);
        if (parts.Length != 2 ||
            !int.TryParse(parts[0], out var min) ||
            !int.TryParse(parts[1], out var max))
        {
            return null;
        }

        return (Math.Min(min, max), Math.Max(min, max));
    }

    private static string? NormalizeString(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim();
    }
}
