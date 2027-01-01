using backend.Features.Search.Models;
using backend.Infrastructure.Caching;
using backend.Infrastructure.Models;
using backend.Infrastructure.Providers.FlightApi;
using backend.Infrastructure.Providers.FlightApi.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace backend.Features.Search;

public sealed class SearchService(
    IServiceScopeFactory serviceScopeFactory,
    ISearchSessionStore searchSessionStore,
    ILogger<SearchService> logger,
    IOptions<SearchOptions>? options = null,
    IOptions<FlightApiOptions>? flightApiOptions = null) : ISearchService
{
    private const int MaxMaterializedProviderCalls = 10_000;
    private const int MaxStoredFareOptionsPerDirection = 2_000;
    private const string ProviderName = "FlightApi";
    private const string StatusRunning = "running";
    private const string StatusCompleted = "completed";
    private const string StatusFailed = "failed";
    private static readonly SearchResultsQuery EmptyQuery = new();
    private readonly TimeSpan _executionTimeout = TimeSpan.FromMinutes(Math.Max(options?.Value.ExecutionTimeoutMinutes ?? 10, 1));
    private readonly int _maxConcurrentRequests = Math.Max(1, flightApiOptions?.Value.MaxConcurrentRequests ?? 5);
    private readonly string _currency = flightApiOptions?.Value.Currency ?? "EUR";

    public async Task<SearchSessionResponse> StartSearchAsync(
        SearchRequest request,
        SearchLimit searchLimit,
        CancellationToken cancellationToken)
    {
        request = NormalizeRequest(request);
        var plannedProviderCallCount = CountProviderCalls(request);
        ValidateProviderCallCount(plannedProviderCallCount, searchLimit);
        var searchPlan = BuildSearchPlan(request, _currency);
        var searchId = Guid.NewGuid().ToString("N");

        var now = DateTimeOffset.UtcNow;
        var initialSession = new SearchSessionResponse(
            searchId,
            StatusRunning,
            searchPlan.TotalProviderCalls,
            0,
            0,
            BuildSearchResponseFromResults(searchPlan.TotalProviderCalls, [], EmptyQuery),
            null,
            StartedAtUtc: now,
            UpdatedAtUtc: now);

        await searchSessionStore.SetAsync(initialSession, cancellationToken);

        _ = Task.Run(() => RunSearchSafelyAsync(initialSession, searchPlan), CancellationToken.None);

        return initialSession;
    }

    public async Task<SearchSessionResponse?> GetSearchAsync(string searchId, SearchResultsQuery query, CancellationToken cancellationToken)
    {
        var session = await searchSessionStore.GetAsync(searchId, cancellationToken);
        if (session is null)
        {
            return null;
        }

        // A stopped process or a lost terminal write must not leave the browser polling until Redis expiry.
        if (session.Status == StatusRunning && session.StartedAtUtc is { } started &&
            DateTimeOffset.UtcNow - started > _executionTimeout + TimeSpan.FromSeconds(30))
        {
            session = session with
            {
                Status = StatusFailed,
                FailedCombinations = session.FailedCombinations + session.TotalCombinations - session.CompletedCombinations,
                ErrorMessage = "Search stopped before it could finish. Start a new search to try again."
            };
        }

        var effectiveQuery = query ?? EmptyQuery;
        var results = session.Response.Results;
        var error = session.ErrorMessage;
        SearchResult? selectedOutbound = null;
        if (session.StagedResults is { } staged)
        {
            if (effectiveQuery.GetOutboundLegId() is { } outboundId)
            {
                results = BuildSelectedReturns(staged, outboundId, effectiveQuery.OutboundPriceOptionId, out selectedOutbound);
                if (selectedOutbound is null && session.Status == StatusCompleted)
                {
                    error ??= "That outbound fare is no longer available. Choose another outbound flight.";
                }
            }
            else
            {
                // Stage one has no return legs to filter, including for links saved by older clients.
                effectiveQuery = effectiveQuery with { ReturnDepartureTime = null, ReturnArrivalTime = null, ReturnLegId = null };
                if (effectiveQuery.GetProviders() is { Count: > 0 } providers)
                {
                    results = BuildOutboundChoices(staged, providers);
                }
            }
        }

        return session with
        {
            Response = BuildSearchResponseFromResults(session.TotalCombinations, results, effectiveQuery, session.StagedResults),
            ErrorMessage = error,
            SelectedOutbound = selectedOutbound,
            StagedResults = null
        };
    }

    private async Task RunSearchSafelyAsync(SearchSessionResponse initial, SearchPlan plan)
    {
        var state = new SearchExecutionState(initial, plan.IsRoundTripSearch);
        using var execution = new CancellationTokenSource(_executionTimeout);
        string? failure = null;
        try
        {
            var work = Parallel.ForEachAsync(plan.Lookups(), new ParallelOptions
            {
                CancellationToken = execution.Token,
                MaxDegreeOfParallelism = _maxConcurrentRequests
            }, async (lookup, token) =>
            {
                using var scope = serviceScopeFactory.CreateScope();
                var provider = scope.ServiceProvider.GetRequiredService<IFlightSearchProvider>();
                List<SearchFareOption>? fares = null;
                try
                {
                    var (direction, index) = lookup;
                    var response = direction switch
                    {
                        SearchLegDirection.Outbound => await provider.SearchOneWayAsync(plan.OutboundRequests[index], token),
                        SearchLegDirection.Inbound => await provider.SearchOneWayAsync(plan.InboundRequests[index], token),
                        _ => await provider.SearchRoundTripAsync(plan.RoundTripRequests[index], token)
                    };
                    fares = MapToSearchFareOptions(response, direction == SearchLegDirection.RoundTrip).ToList();
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "FlightApi {Direction} lookup {Index} failed for search {SearchId}",
                        lookup.Direction, lookup.Index, initial.SearchId);
                }

                state.Record(lookup.Direction, fares);
            });

            // One writer per session. Fast searches need only the initial and terminal snapshots.
            var lastPublished = 0;
            while (await Task.WhenAny(work, Task.Delay(500)) != work)
            {
                var progress = state.BuildProgress(lastPublished);
                if (progress is not null && await PersistAsync(progress))
                {
                    lastPublished = progress.CompletedCombinations;
                }
            }
            await work;
        }
        catch (OperationCanceledException) when (execution.IsCancellationRequested)
        {
            failure = "Search exceeded its execution timeout.";
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Background flight search failed for search session {SearchId}", initial.SearchId);
            failure = "Search failed before completion.";
        }

        await PersistAsync(state.BuildFinal(failure));
    }

    private async Task<bool> PersistAsync(SearchSessionResponse session)
    {
        var attempts = session.Status == StatusRunning ? 1 : 3;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                await searchSessionStore.SetAsync(session, CancellationToken.None);
                return true;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Search session persistence failed for {SearchId} ({Status}, attempt {Attempt})",
                    session.SearchId, session.Status, attempt);
                if (attempt < attempts) await Task.Delay(100 * attempt);
            }
        }
        return false;
    }

    private sealed class SearchExecutionState(SearchSessionResponse initial, bool isRoundTripSearch)
    {
        private readonly Lock _lock = new();
        private readonly List<SearchFareOption> _outbound = [];
        private readonly List<SearchFareOption> _inbound = [];
        private readonly List<SearchFareOption> _roundTrips = [];
        private int _completedCombinations;
        private int _failedOutbound;
        private int _failedReturns;
        private int _failedRoundTrips;
        private bool _isTruncated;

        public void Record(SearchLegDirection direction, List<SearchFareOption>? fares)
        {
            lock (_lock)
            {
                _completedCombinations++;
                if (fares is null)
                {
                    if (direction == SearchLegDirection.Inbound) _failedReturns++;
                    else if (direction == SearchLegDirection.RoundTrip) _failedRoundTrips++;
                    else _failedOutbound++;
                    return;
                }

                var target = direction switch
                {
                    SearchLegDirection.Outbound => _outbound,
                    SearchLegDirection.Inbound => _inbound,
                    _ => _roundTrips
                };
                AddBounded(target, fares);
            }
        }

        public SearchSessionResponse? BuildProgress(int lastPublished)
        {
            lock (_lock)
            {
                return _completedCombinations == lastPublished || _completedCombinations == initial.TotalCombinations
                    ? null
                    : Snapshot(StatusRunning, null);
            }
        }

        public SearchSessionResponse BuildFinal(string? failure)
        {
            if (failure is null && _failedOutbound + _failedReturns + _failedRoundTrips == initial.TotalCombinations)
            {
                failure = "No results could be retrieved from the flight provider.";
            }
            return Snapshot(failure is null ? StatusCompleted : StatusFailed, failure);
        }

        private SearchSessionResponse Snapshot(string status, string? error)
        {
            // A standalone and a bundled quote can report different levels of detail for the same flight.
            var legs = _outbound.Concat(_inbound).Concat(_roundTrips)
                .SelectMany(fare => fare.Legs);
            Dictionary<string, int>? durations = null;
            if (legs.Any(leg => leg.DurationMinutes == 0))
            {
                // Prefer reported elapsed times. A connection can span a local clock change.
                durations = legs.Where(leg => leg.DurationMinutes > 0).DistinctBy(leg => leg.Id)
                    .ToDictionary(leg => leg.Id, leg => leg.DurationMinutes);
                foreach (var leg in legs)
                {
                    if (durations.ContainsKey(leg.Id)) continue;
                    var minutes = DurationFromSegments(leg.Segments);
                    if (minutes > 0) durations.Add(leg.Id, minutes);
                }
            }
            // Reuse a carrier's name across flights only when the quotes agree on it.
            var segments = legs.SelectMany(leg => leg.Segments);
            Dictionary<string, string>? names = null;
            if (segments.Any(HasOnlyCarrierCode))
            {
                names = segments.Where(segment => !HasOnlyCarrierCode(segment))
                    .GroupBy(segment => segment.MarketingCarrierCode)
                    .Where(group => group.Select(segment => segment.MarketingCarrierName)
                        .Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
                    .ToDictionary(group => group.Key, group => group.First().MarketingCarrierName);
            }
            var outbound = GroupFares(_outbound, durations, names);
            var staged = isRoundTripSearch
                ? new SearchStagedResults(outbound, GroupFares(_inbound, durations, names),
                    GroupFares(_roundTrips, durations, names))
                : null;
            var choices = staged is null ? outbound : BuildOutboundChoices(staged);
            var unfinished = status == StatusFailed ? initial.TotalCombinations - _completedCombinations : 0;
            return initial with
            {
                Status = status,
                CompletedCombinations = _completedCombinations,
                FailedCombinations = _failedOutbound + _failedReturns + _failedRoundTrips + unfinished,
                FailedOutboundCombinations = _failedOutbound,
                FailedReturnCombinations = _failedReturns,
                FailedRoundTripCombinations = _failedRoundTrips,
                Response = BuildSearchResponseFromResults(initial.TotalCombinations, choices, EmptyQuery, staged),
                ErrorMessage = error,
                StagedResults = staged,
                IsTruncated = _isTruncated,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            };
        }

        private void AddBounded(
            List<SearchFareOption> target,
            IReadOnlyCollection<SearchFareOption> additions)
        {
            target.AddRange(additions);
            if (target.Count <= MaxStoredFareOptionsPerDirection)
            {
                return;
            }

            var unique = OrderOffers(target).DistinctBy(option => (option.FlightKey, option.Price.Id)).ToList();
            _isTruncated |= unique.Count > MaxStoredFareOptionsPerDirection;
            // Reserve one fare per flight before additional sellers consume the allowance.
            var groups = unique.GroupBy(option => option.FlightKey).ToList();
            target.Clear();
            target.AddRange(groups.Select(group => group.First()).Take(MaxStoredFareOptionsPerDirection));
            if (target.Count < MaxStoredFareOptionsPerDirection)
            {
                var additional = OrderOffers(groups.SelectMany(group => group.Skip(1)));
                target.AddRange(additional.Take(MaxStoredFareOptionsPerDirection - target.Count));
            }
        }
    }

    private sealed record SearchPlan(
        List<ProviderSearchRequest> OutboundRequests,
        List<ProviderSearchRequest> InboundRequests,
        List<ProviderRoundTripSearchRequest> RoundTripRequests)
    {
        public bool IsRoundTripSearch => InboundRequests.Count > 0;
        public int TotalProviderCalls => OutboundRequests.Count + InboundRequests.Count + RoundTripRequests.Count;

        // Interleave directions without queueing the whole search ahead of other travelers.
        public IEnumerable<(SearchLegDirection Direction, int Index)> Lookups()
        {
            for (var i = 0; i < Math.Max(OutboundRequests.Count, Math.Max(InboundRequests.Count, RoundTripRequests.Count)); i++)
            {
                if (i < OutboundRequests.Count) yield return (SearchLegDirection.Outbound, i);
                if (i < InboundRequests.Count) yield return (SearchLegDirection.Inbound, i);
                if (i < RoundTripRequests.Count) yield return (SearchLegDirection.RoundTrip, i);
            }
        }
    }

    private enum SearchLegDirection
    {
        Outbound,
        Inbound,
        RoundTrip
    }

    private static List<SearchResult> BuildOutboundChoices(SearchStagedResults staged, List<string>? providers = null)
    {
        bool IsVisible(SearchResultPriceOption option) =>
            providers is null || providers.Contains(option.Provider, StringComparer.OrdinalIgnoreCase);

        // A provider can offer a bundled round trip without selling its outbound separately.
        var choices = staged.OutboundResults.ToDictionary(result => result.Legs[0].Id);
        foreach (var bundles in staged.RoundTripResults.GroupBy(result => result.Legs[0].Id))
        {
            if (choices.TryGetValue(bundles.Key, out var existing) &&
                existing.PriceOptions.Any(option => IsBookable(option) && IsVisible(option)))
            {
                continue;
            }

            // Keep each seller's best quote so filtering the preview can still find that departure.
            var prices = bundles.SelectMany(bundle => bundle.PriceOptions)
                .Where(IsVisible)
                .OrderByDescending(IsBookable)
                .ThenBy(option => option.TotalPrice.Amount)
                .DistinctBy(option => option.Provider, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (prices.Count == 0 || (!IsBookable(prices[0]) && existing?.PriceOptions.Any(IsVisible) == true)) continue;

            // Preserve the airline name used by the flight filters when switching sellers.
            var leg = existing?.Legs[0] ?? bundles.First().Legs[0];
            choices[leg.Id] = new SearchResult($"bundle:{leg.Id}", false, [leg], leg.DurationMinutes,
                prices, IsBundleOnly: true);
        }

        return choices.Values.ToList();
    }

    private static List<SearchResult> BuildSelectedReturns(
        SearchStagedResults staged, string outboundLegId, string? priceOptionId, out SearchResult? selectedOutbound)
    {
        var results = staged.RoundTripResults
            .Where(result => result.Legs.Count == 2 && result.Legs[0].Id == outboundLegId)
            .ToList();
        var outbound = staged.OutboundResults.FirstOrDefault(result => result.Legs[0].Id == outboundLegId);
        var outboundPrice = outbound?.PriceOptions.FirstOrDefault(option =>
            (string.IsNullOrWhiteSpace(priceOptionId) || option.Id == priceOptionId) && IsBookable(option));
        if (outbound is not null && outboundPrice is null && priceOptionId is not null)
        {
            // A seller's bundle can be selected before its standalone outbound arrives.
            var bundle = results.SelectMany(result => result.PriceOptions).FirstOrDefault(option => option.Id == priceOptionId);
            if (bundle is not null)
            {
                outboundPrice = outbound.PriceOptions.FirstOrDefault(option =>
                    string.Equals(option.Provider, bundle.Provider, StringComparison.OrdinalIgnoreCase) && IsBookable(option));
            }
        }

        // Keep the selected flight independent of the filtered, paged return options.
        if (outbound is null || outboundPrice is null)
        {
            var leg = results.Count == 0 ? null : outbound?.Legs[0] ?? results[0].Legs[0];
            selectedOutbound = leg is null ? null : new SearchResult(
                $"bundle:{leg.Id}", false, [leg], leg.DurationMinutes, [], IsBundleOnly: true);
            return results;
        }

        selectedOutbound = outbound with { PriceOptions = [outboundPrice] };
        foreach (var inbound in staged.InboundResults)
        {
            if (inbound.Legs[0].DepartureLocalTime <= outbound.Legs[0].ArrivalLocalTime) continue;
            var prices = inbound.PriceOptions.Where(IsBookable)
                .Select(inboundPrice => BuildSyntheticPrice(outboundPrice, inboundPrice))
                .ToList();
            if (prices.Count == 0) continue;

            results.Add(new SearchResult(
                $"synthetic:{outbound.Id}:{inbound.Id}",
                true,
                [.. outbound.Legs, .. inbound.Legs],
                outbound.TotalDurationMinutes > 0 && inbound.TotalDurationMinutes > 0
                    ? outbound.TotalDurationMinutes + inbound.TotalDurationMinutes : 0,
                prices));
        }

        return results;
    }

    private static bool IsBookable(SearchResultPriceOption option) =>
        option.BookingLinks.Any(link => !string.IsNullOrWhiteSpace(link.Url));

    private static bool HasBookableFare(SearchResult result) => result.PriceOptions.Any(IsBookable);

    private static SearchResultPriceOption BuildSyntheticPrice(
        SearchResultPriceOption outboundPrice, SearchResultPriceOption inboundPrice) =>
        new(
            $"synthetic:{outboundPrice.Id}:{inboundPrice.Id}",
            BuildSyntheticProviderName(outboundPrice.Provider, inboundPrice.Provider),
            new SearchResultPrice(
                outboundPrice.TotalPrice.Amount + inboundPrice.TotalPrice.Amount,
                outboundPrice.TotalPrice.Currency),
            [
                .. outboundPrice.BookingLinks
                    .Where(link => !string.IsNullOrWhiteSpace(link.Url))
                    .Select(link =>
                    new SearchResultBookingLink("Book outbound", link.Url, outboundPrice.TotalPrice)),
                .. inboundPrice.BookingLinks
                    .Where(link => !string.IsNullOrWhiteSpace(link.Url))
                    .Select(link =>
                    new SearchResultBookingLink("Book return", link.Url, inboundPrice.TotalPrice))
            ]);

    private static IOrderedEnumerable<SearchFareOption> OrderOffers(IEnumerable<SearchFareOption> offers) =>
        offers.OrderByDescending(option => IsBookable(option.Price))
            .ThenBy(option => option.Price.TotalPrice.Amount)
            .ThenBy(option => option.Legs.Sum(leg => leg.DurationMinutes))
            .ThenBy(option => option.Price.Provider, StringComparer.Ordinal);

    private static bool HasOnlyCarrierCode(SearchResultSegment segment) =>
        string.Equals(segment.MarketingCarrierName, segment.MarketingCarrierCode, StringComparison.OrdinalIgnoreCase);

    private static List<SearchResult> GroupFares(
        List<SearchFareOption> fareOptions, Dictionary<string, int>? durations,
        Dictionary<string, string>? names) =>
        fareOptions
            .GroupBy(option => option.FlightKey)
            .Select(group =>
            {
                var sorted = OrderOffers(group).DistinctBy(option => option.Price.Id).ToList();
                var legs = sorted[0].Legs;
                if (durations is not null && legs.Exists(leg => leg.DurationMinutes == 0))
                {
                    legs = legs.Select(leg => leg.DurationMinutes == 0 && durations.TryGetValue(leg.Id, out var minutes)
                        ? leg with { DurationMinutes = minutes } : leg).ToList();
                }
                if (names is { Count: > 0 } && legs.Exists(leg => leg.Segments.Exists(HasOnlyCarrierCode)))
                {
                    legs = legs.Select(leg => leg with
                    {
                        Segments = leg.Segments.Select(segment => HasOnlyCarrierCode(segment) &&
                            names.TryGetValue(segment.MarketingCarrierCode, out var name)
                                ? segment with { MarketingCarrierName = name } : segment).ToList()
                    }).ToList();
                }
                // Provider itinerary IDs can repeat across calls. Pages are merged by this ID.
                return new SearchResult(
                    group.Key.ReturnId is null ? group.Key.OutboundId : $"{group.Key.OutboundId}/{group.Key.ReturnId}",
                    group.Key.ReturnId is not null,
                    legs,
                    legs.Exists(leg => leg.DurationMinutes == 0) ? 0 : legs.Sum(leg => leg.DurationMinutes),
                    sorted.Select(option => option.Price).ToList());
            })
            .ToList();

    private static SearchResponse BuildSearchResponseFromResults(
        int searchCombinationCount,
        List<SearchResult> canonicalResults,
        SearchResultsQuery query,
        SearchStagedResults? staged = null)
    {
        var filterLegIndex = query.GetOutboundLegId() is null ? 0 : 1;
        // A departure's preview can hide sellers that only offer it as a round trip.
        var sellerResults = filterLegIndex == 0 && staged is not null
            ? staged.OutboundResults.Concat(staged.RoundTripResults)
            : canonicalResults;
        var airlines = query.GetAirlines();
        var matchingResults = ApplyBaseFilters(canonicalResults, query, filterLegIndex, airlines);
        // Each filter shows the choices available before applying its own limit.
        var byStops = query.HasStopFilter
            ? matchingResults.Where(result => MatchesStopFilters(result, query, filterLegIndex)).ToList()
            : matchingResults;
        var byDuration = ApplyDurationFilter(matchingResults, query, filterLegIndex);
        var filteredResults = query.HasStopFilter ? ApplyDurationFilter(byStops, query, filterLegIndex) : byDuration;

        // After an automatic stop change, keep the slider wide enough to restore bookable flights.
        var durationResults = query.MaxDuration.HasValue && filteredResults.Count == byStops.Count
            ? matchingResults : byStops;
        if (!durationResults.Any(HasBookableFare)) durationResults = canonicalResults;

        var legs = canonicalResults.Select(result => result.Legs.ElementAtOrDefault(filterLegIndex)).OfType<SearchResultLeg>();
        // Keep a selected code as one checkbox when a later quote adds the full name.
        var airlineNames = legs.SelectMany(leg => leg.Segments).Select(segment =>
            airlines.Contains(segment.MarketingCarrierCode, StringComparer.OrdinalIgnoreCase)
                ? segment.MarketingCarrierCode : segment.MarketingCarrierName);
        var filters = new SearchFiltersMetadata(
            CountOptions(sellerResults.SelectMany(result => result.PriceOptions).Select(option => option.Provider)),
            CountOptions(airlineNames),
            CountOptions(legs.Select(leg => leg.OriginAirport)),
            CountOptions(legs.Select(leg => leg.DestinationAirport)),
            BuildRange(durationResults.Select(result => Duration(result, filterLegIndex)).Where(minutes => minutes > 0)),
            BuildTimeRange(byStops, 0, leg => leg.DepartureLocalTime),
            BuildTimeRange(byStops, 0, leg => leg.ArrivalLocalTime),
            BuildTimeRange(byStops, 1, leg => leg.DepartureLocalTime),
            BuildTimeRange(byStops, 1, leg => leg.ArrivalLocalTime),
            BuildStopCounts(byDuration, filterLegIndex));

        var ranked = RankResults(filteredResults, filterLegIndex == 1 ? query.Ranking : null);
        var pagination = ApplyPagination(ranked, query, out var pagedResults);
        var returnedStopCounts = BuildStopCounts(pagedResults, filterLegIndex);
        var visibleProviderResultCount = filteredResults.Sum(result => result.PriceOptions.Count);

        return new SearchResponse(
            pagedResults,
            new SearchMetadata(
                searchCombinationCount,
                visibleProviderResultCount,
                pagedResults.Count,
                returnedStopCounts.Direct,
                returnedStopCounts.OneStop,
                returnedStopCounts.TwoPlusStop),
            filters,
            pagination);
    }

    private static List<SearchResult> RankResults(List<SearchResult> results, string? ranking)
    {
        if (results.Count < 2) return results;

        static decimal Price(SearchResult result) => result.PriceOptions[0].TotalPrice.Amount;
        // The outbound is fixed when ranking returns. Zero means the provider omitted the duration.
        static int Duration(SearchResult result) => result.Legs[^1].DurationMinutes;
        static bool MissingDuration(SearchResult result) => Duration(result) == 0;
        if (ranking == "fastest")
        {
            return results.OrderBy(MissingDuration).ThenBy(Duration).ThenBy(Price)
                .ThenBy(result => result.Id, StringComparer.Ordinal).ToList();
        }

        if (ranking == "best")
        {
            // Same cost model as returnRanking.ts, applied to all matching fares before paging.
            var hourlyCost = Math.Clamp(results.Min(Price) * 0.1m, 10m, 30m);
            decimal Score(SearchResult result) =>
                Price(result) +
                Duration(result) * hourlyCost / 60m +
                result.Legs.Sum(leg => Math.Max(0, leg.Segments.Count - 1)) * hourlyCost * 0.75m;
            return results.OrderBy(MissingDuration).ThenBy(Score).ThenBy(Price).ThenBy(Duration)
                .ThenBy(result => result.Id, StringComparer.Ordinal).ToList();
        }

        return results.OrderBy(Price).ThenBy(MissingDuration).ThenBy(Duration)
            .ThenBy(result => result.Id, StringComparer.Ordinal).ToList();
    }

    private static SearchRequest NormalizeRequest(SearchRequest request)
    {
        static List<string> Airports(List<string>? codes, string direction)
        {
            if (codes is null || codes.Count == 0)
            {
                throw new ArgumentException($"At least one {direction} airport is required.");
            }

            var values = codes.Select(code => code?.Trim().ToUpperInvariant() ?? string.Empty).Distinct().ToList();
            if (values.Any(value => value.Length != 3 || !value.All(char.IsAsciiLetter)))
            {
                throw new ArgumentException($"Each {direction} airport must be a three-letter airport code.");
            }

            return values;
        }

        var origins = Airports(request.OriginAirports, "origin");
        var destinations = Airports(request.DestinationAirports, "destination");
        var departureDates = request.GetDepartureDates().ToList();
        var returnDates = request.GetReturnDates().ToList();
        if (departureDates.Count == 0)
        {
            throw new ArgumentException("At least one departure date is required.");
        }

        if (returnDates.Count > 0)
        {
            if (returnDates[^1] < departureDates[0])
            {
                throw new ArgumentException(
                    "At least one return date must be on or after a selected departure date.");
            }

            // Neither one-way phase should spend calls on dates that cannot make a pair.
            departureDates.RemoveAll(date => date > returnDates[^1]);
            returnDates.RemoveAll(date => date < departureDates[0]);
        }

        if (request.Adults is < PassengerLimits.MinimumAdults or > PassengerLimits.MaximumAdults)
        {
            throw new ArgumentException($"Adult passengers must be between {PassengerLimits.MinimumAdults} and {PassengerLimits.MaximumAdults}.");
        }

        var cabin = request.CabinClass?.Trim().ToLowerInvariant();
        cabin = cabin switch
        {
            "economy" or "business" or "first" => cabin,
            "premium_economy" or "premiumeconomy" or "premium economy" => "premium_economy",
            _ => throw new ArgumentException("Invalid cabin class.")
        };
        return new SearchRequest(origins, destinations, departureDates, returnDates, request.Adults, cabin);
    }

    private static void ValidateProviderCallCount(long providerCallCount, SearchLimit searchLimit)
    {
        if (providerCallCount <= 0)
        {
            throw new ArgumentException("Search must contain at least one valid origin, destination, and departure date combination.");
        }

        if (searchLimit.MaxSearchCombinations is not null && providerCallCount > searchLimit.MaxSearchCombinations.Value)
        {
            throw new ArgumentException(searchLimit.ExceededMessage ?? $"Search exceeds the limit of {searchLimit.MaxSearchCombinations.Value} combinations.");
        }

        if (providerCallCount > MaxMaterializedProviderCalls)
        {
            throw new ArgumentException($"Search exceeds the safety limit of {MaxMaterializedProviderCalls} combinations.");
        }
    }

    private static long CountProviderCalls(SearchRequest request)
    {
        var routeCount = (long)request.OriginAirports.Count * request.DestinationAirports.Count
            - request.OriginAirports.Intersect(request.DestinationAirports).Count();

        var outboundCount = routeCount * request.DepartureDates.Count;
        var returnDates = request.ReturnDates;
        if (returnDates.Count == 0)
        {
            return outboundCount;
        }

        long validRoundTripDatePairCount = 0;
        var firstReturn = 0;
        foreach (var departure in request.DepartureDates)
        {
            while (firstReturn < returnDates.Count && returnDates[firstReturn] < departure) firstReturn++;
            validRoundTripDatePairCount += returnDates.Count - firstReturn;
        }

        return outboundCount + routeCount * (returnDates.Count + validRoundTripDatePairCount);
    }

    private static SearchPlan BuildSearchPlan(SearchRequest request, string currency)
    {
        List<ProviderSearchRequest> OneWays(List<string> origins, List<string> destinations, List<DateOnly> dates) =>
            (from origin in origins
             from destination in destinations
             where origin != destination
             from date in dates
             select new ProviderSearchRequest(origin, destination, date, request.Adults, request.CabinClass, currency))
            .ToList();

        var outbound = OneWays(request.OriginAirports, request.DestinationAirports, request.DepartureDates);
        if (request.ReturnDates.Count == 0) return new SearchPlan(outbound, [], []);

        // Keep both one-way searches independent of the bundled dates for cache reuse.
        var inbound = OneWays(request.DestinationAirports, request.OriginAirports, request.ReturnDates);
        var roundTrips = from flight in outbound
                         from date in request.ReturnDates
                         where date >= flight.DepartureDate
                         select new ProviderRoundTripSearchRequest(
                             flight.OriginAirport, flight.DestinationAirport, flight.DepartureDate, date,
                             request.Adults, request.CabinClass, currency);
        return new SearchPlan(outbound, inbound, roundTrips.ToList());
    }

    private IEnumerable<SearchFareOption> MapToSearchFareOptions(FlightApiOneWayResponse response, bool isRoundTrip)
    {
        var segmentsById = response.GetSegmentsById();
        var legsById = response.GetLegsById(segmentsById);
        // Prefer codes over names when pairing bundles with one-way fares.
        var placesById = response.Places.GroupBy(place => place.Id).ToDictionary(
            group => group.Key,
            group => group.MaxBy(place => (PlaceCode(place).Length > 0, !string.IsNullOrWhiteSpace(place.Name)))!);
        var carriersById = response.Carriers.GroupBy(carrier => carrier.Id).ToDictionary(
            group => group.Key,
            group => group.MaxBy(carrier => (CarrierCode(carrier).Length > 0, !string.IsNullOrWhiteSpace(carrier.Name)))!);
        var agentNames = response.Agents.Where(agent => !string.IsNullOrWhiteSpace(agent.Id))
            .GroupBy(agent => agent.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Select(AgentName).FirstOrDefault(name => name.Length > 0) ?? group.Key,
                StringComparer.OrdinalIgnoreCase);

        var discardedCount = response.Legs.Count - legsById.Count + response.Segments.Count - segmentsById.Count
            + response.Places.Count - placesById.Count + response.Carriers.Count - carriersById.Count
            + response.Agents.Count - agentNames.Count;
        if (discardedCount > 0)
        {
            logger.LogInformation(
                "Skipped {DiscardedCount} duplicate or incomplete entities in a FlightApi response",
                discardedCount);
        }

        var mappedLegs = legsById.ToDictionary(pair => pair.Key,
            pair => BuildSearchResultLeg(pair.Value, segmentsById, placesById, carriersById));
        foreach (var itinerary in response.Itineraries)
        {
            List<SearchResultLeg>? legs = null;
            foreach (var (option, item, amount, link) in itinerary.GetFares(isRoundTrip ? 2 : 1, legsById, segmentsById))
            {
                legs ??= itinerary.LegIds.Select(id => mappedLegs[id]).ToList();
                var id = $"{itinerary.Id}:{option.Id}";
                if (item is not null) id += $":{item.AgentId ?? "unknown"}";
                var agentId = !string.IsNullOrWhiteSpace(item?.AgentId)
                    ? item.AgentId : option.AgentIds.Count == 1 ? option.AgentIds[0] : null;
                var seller = agentId is null ? null : agentNames.GetValueOrDefault(agentId);
                var price = new SearchResultPriceOption(
                    FormattableString.Invariant($"{id}:{seller}:{amount:G29}:{_currency}"),
                    seller is null ? ProviderName : $"{ProviderName}:{seller}",
                    new SearchResultPrice(amount, _currency),
                    link is null ? [] : [new SearchResultBookingLink("View fare", link)]);
                yield return new SearchFareOption(legs, price);
            }
        }
    }

    private static string BuildSyntheticProviderName(string outboundProvider, string inboundProvider)
    {
        var outboundLabel = outboundProvider.Replace($"{ProviderName}:", string.Empty, StringComparison.OrdinalIgnoreCase);
        var inboundLabel = inboundProvider.Replace($"{ProviderName}:", string.Empty, StringComparison.OrdinalIgnoreCase);
        return $"{ProviderName}:Combined one-way ({outboundLabel} + {inboundLabel})";
    }

    private static SearchResultLeg BuildSearchResultLeg(
        FlightApiLeg leg,
        IReadOnlyDictionary<string, FlightApiSegment> segmentsById,
        IReadOnlyDictionary<int, FlightApiPlace> placesById,
        IReadOnlyDictionary<int, FlightApiCarrier> carriersById)
    {
        var segments = leg.SegmentIds
            .Select(segmentId => BuildSearchResultSegment(segmentsById[segmentId], placesById, carriersById))
            .ToList();

        // Prefer an airport code over a name or unresolved ID at a shared endpoint.
        var firstOrigin = segmentsById[leg.SegmentIds[0]].OriginPlaceId;
        var lastDestination = segmentsById[leg.SegmentIds[^1]].DestinationPlaceId;
        bool UseOtherEndpoint(int id, int otherId)
        {
            if (id == otherId) return false;
            if (!placesById.TryGetValue(id, out var place)) return id == 0 || placesById.ContainsKey(otherId);
            return PlaceCode(place).Length == 0 && placesById.TryGetValue(otherId, out var other) && PlaceCode(other).Length > 0;
        }

        var searchLeg = new SearchResultLeg(
            string.Empty,
            UseOtherEndpoint(leg.OriginPlaceId, firstOrigin)
                ? segments[0].OriginAirport : ResolvePlaceCode(leg.OriginPlaceId, placesById),
            UseOtherEndpoint(leg.DestinationPlaceId, lastDestination)
                ? segments[^1].DestinationAirport : ResolvePlaceCode(leg.DestinationPlaceId, placesById),
            DateTime.SpecifyKind(leg.GetDeparture(segmentsById), DateTimeKind.Unspecified),
            DateTime.SpecifyKind(leg.GetArrival(segmentsById), DateTimeKind.Unspecified),
            Math.Max(0, leg.Duration),
            segments);

        // The leg and its outer segments share endpoints, including in the flight grouping key.
        if (UseOtherEndpoint(firstOrigin, leg.OriginPlaceId))
            segments[0] = segments[0] with { OriginAirport = searchLeg.OriginAirport };
        if (UseOtherEndpoint(lastDestination, leg.DestinationPlaceId))
            segments[^1] = segments[^1] with { DestinationAirport = searchLeg.DestinationAirport };
        if (segments[0].DepartureLocalTime == default)
            segments[0] = segments[0] with { DepartureLocalTime = searchLeg.DepartureLocalTime };
        if (segments[^1].ArrivalLocalTime == default)
            segments[^1] = segments[^1] with { ArrivalLocalTime = searchLeg.ArrivalLocalTime };

        return searchLeg with { Id = BuildLegFilterKey(searchLeg) };
    }

    private static int DurationFromSegments(List<SearchResultSegment> segments)
    {
        // Flight times are elapsed minutes. Only compare local clocks at the same connection airport.
        var total = 0;
        SearchResultSegment? previous = null;
        foreach (var segment in segments)
        {
            if (segment.DurationMinutes <= 0) return 0;
            if (previous is not null)
            {
                if (previous.DestinationAirport.Length == 0 || previous.DestinationAirport != segment.OriginAirport ||
                    previous.ArrivalLocalTime == default || segment.DepartureLocalTime < previous.ArrivalLocalTime)
                    return 0;
                total += (int)(segment.DepartureLocalTime - previous.ArrivalLocalTime).TotalMinutes;
            }
            total += segment.DurationMinutes;
            previous = segment;
        }
        return total;
    }

    private static SearchResultSegment BuildSearchResultSegment(
        FlightApiSegment segment,
        IReadOnlyDictionary<int, FlightApiPlace> placesById,
        IReadOnlyDictionary<int, FlightApiCarrier> carriersById)
    {
        var (code, name) = ResolveCarrier(segment.MarketingCarrierId, carriersById);
        return new SearchResultSegment(
            name,
            code,
            segment.MarketingFlightNumber?.Trim() ?? string.Empty,
            ResolvePlaceCode(segment.OriginPlaceId, placesById),
            ResolvePlaceCode(segment.DestinationPlaceId, placesById),
            DateTime.SpecifyKind(segment.Departure, DateTimeKind.Unspecified),
            DateTime.SpecifyKind(segment.Arrival, DateTimeKind.Unspecified),
            segment.Duration);
    }

    private static string ResolvePlaceCode(
        int placeId,
        IReadOnlyDictionary<int, FlightApiPlace> placesById)
    {
        if (!placesById.TryGetValue(placeId, out var place))
        {
            return placeId == 0 ? string.Empty : placeId.ToString();
        }

        var code = PlaceCode(place);
        return code.Length > 0 ? code.ToUpperInvariant() : FirstNonEmpty(place.Name, placeId.ToString());
    }

    private static string PlaceCode(FlightApiPlace place) => FirstNonEmpty(
        place.Iata,
        place.DisplayCode,
        GetAdditionalString(place.AdditionalData, "iata_code"),
        GetAdditionalString(place.AdditionalData, "sky_code"));

    private static string CarrierCode(FlightApiCarrier carrier) => FirstNonEmpty(
        carrier.DisplayCode,
        GetAdditionalString(carrier.AdditionalData, "iata"),
        GetAdditionalString(carrier.AdditionalData, "iata_code"));

    private static (string Code, string Name) ResolveCarrier(
        int? carrierId,
        IReadOnlyDictionary<int, FlightApiCarrier> carriersById)
    {
        if (carrierId is null || !carriersById.TryGetValue(carrierId.Value, out var carrier))
        {
            var fallback = carrierId?.ToString() ?? string.Empty;
            return (fallback, fallback);
        }

        var code = CarrierCode(carrier);
        var name = FirstNonEmpty(carrier.Name, GetAdditionalString(carrier.AdditionalData, "name"));
        code = code.Length > 0 ? code.ToUpperInvariant() : FirstNonEmpty(name, carrierId.Value.ToString());
        return (code, name.Length > 0 ? name : code);
    }

    private static string AgentName(FlightApiAgent agent) => FirstNonEmpty(
        agent.Name,
        GetAdditionalString(agent.AdditionalData, "display_name"));

    private static string? GetAdditionalString(
        IReadOnlyDictionary<string, System.Text.Json.JsonElement>? additionalData,
        string key)
    {
        if (additionalData is null || !additionalData.TryGetValue(key, out var value))
        {
            return null;
        }

        return value.ValueKind == System.Text.Json.JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? string.Empty;

    private static int StopCount(SearchResult result, int legIndex) =>
        Math.Max(0, (result.Legs.ElementAtOrDefault(legIndex)?.Segments.Count ?? 0) - 1);

    private static SearchStopFilterMetadata BuildStopCounts(IEnumerable<SearchResult> results, int legIndex)
    {
        var direct = 0;
        var oneStop = 0;
        var twoPlus = 0;
        int? minimum = null;
        int? bookableMinimum = null;
        foreach (var result in results)
        {
            var stops = StopCount(result, legIndex);
            if (stops == 0) direct++;
            else if (stops == 1) oneStop++;
            else twoPlus++;

            // Count all quotes but prefer a flight with a checkout for the automatic stop filter.
            if (minimum is null || stops < minimum) minimum = stops;
            if ((bookableMinimum is null || stops < bookableMinimum) && HasBookableFare(result)) bookableMinimum = stops;
        }
        return new SearchStopFilterMetadata(direct, oneStop, twoPlus, bookableMinimum ?? minimum);
    }

    private static List<SearchResult> ApplyBaseFilters(
        IEnumerable<SearchResult> results,
        SearchResultsQuery query,
        int filterLegIndex,
        List<string> airlines)
    {
        var providers = query.GetProviders();
        var departureAirports = query.GetDepartureAirports();
        var arrivalAirports = query.GetArrivalAirports();
        var departure = query.GetDepartureTimeRange();
        var arrival = query.GetArrivalTimeRange();
        var returnDeparture = query.GetReturnDepartureTimeRange();
        var returnArrival = query.GetReturnArrivalTimeRange();
        var outboundLegId = query.GetOutboundLegId();
        var returnLegId = query.GetReturnLegId();

        if (providers.Count > 0)
        {
            results = results.Select(result => result with
            {
                PriceOptions = result.PriceOptions
                    .Where(option => providers.Contains(option.Provider, StringComparer.OrdinalIgnoreCase))
                    .ToList()
            });
        }

        return results
            .Where(result => result.PriceOptions.Count > 0 && result.Legs.Count > 0)
            .Where(result => outboundLegId is null || result.Legs[0].Id == outboundLegId)
            .Where(result => returnLegId is null || result.Legs.ElementAtOrDefault(1)?.Id == returnLegId)
            .Where(result => MatchesAirlineFilters(result, airlines, filterLegIndex))
            .Where(result => MatchesAirportFilters(result, departureAirports, arrivalAirports, filterLegIndex))
            .Where(result => MatchesTimes(result.Legs[0], departure, arrival))
            .Where(result => MatchesTimes(result.Legs.ElementAtOrDefault(1), returnDeparture, returnArrival))
            .ToList();
    }

    private static int Duration(SearchResult result, int legIndex) =>
        result.Legs.ElementAtOrDefault(legIndex)?.DurationMinutes ?? result.TotalDurationMinutes;

    private static List<SearchResult> ApplyDurationFilter(List<SearchResult> results, SearchResultsQuery query, int legIndex)
    {
        if (query.MaxDuration is not int max) return results;
        return results.Where(result =>
        {
            var minutes = Duration(result, legIndex);
            return minutes > 0 && minutes <= max;
        }).ToList();
    }

    private static SearchPagination ApplyPagination(
        List<SearchResult> results,
        SearchResultsQuery query,
        out List<SearchResult> pagedResults)
    {
        if (!query.IsPaginationRequested)
        {
            pagedResults = results;
            return new SearchPagination(1, results.Count, results.Count, results.Count == 0 ? 0 : 1);
        }

        var page = query.GetPage();
        var pageSizeWithDefault = query.GetPageSize();
        var totalResults = results.Count;
        var totalPages = totalResults == 0 ? 0 : (int)Math.Ceiling(totalResults / (double)pageSizeWithDefault);
        pagedResults = page > totalPages ? [] : results
            .Skip((page - 1) * pageSizeWithDefault)
            .Take(pageSizeWithDefault)
            .ToList();

        return new SearchPagination(page, pageSizeWithDefault, totalResults, totalPages);
    }

    private static List<SearchFilterOptionCount> CountOptions(IEnumerable<string> values) =>
        values.Where(value => !string.IsNullOrWhiteSpace(value))
            .GroupBy(value => value, StringComparer.OrdinalIgnoreCase)
            .Select(group => new SearchFilterOptionCount(group.Key, group.Count()))
            .OrderBy(option => option.Value, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static SearchRangeMetadata BuildRange(IEnumerable<int> values)
    {
        var minutes = values.ToList();
        return minutes.Count == 0 ? new SearchRangeMetadata(0, 0) : new SearchRangeMetadata(minutes.Min(), minutes.Max());
    }

    private static SearchRangeMetadata BuildTimeRange(
        IEnumerable<SearchResult> results, int legIndex, Func<SearchResultLeg, DateTime> selector) =>
        BuildRange(results.Where(result => result.Legs.Count > legIndex)
            .Select(result => GetClockMinutes(selector(result.Legs[legIndex]))));

    private static bool MatchesStopFilters(SearchResult result, SearchResultsQuery query, int legIndex)
    {
        var stopCount = StopCount(result, legIndex);
        if (query.ExactStops.HasValue)
        {
            return stopCount == Math.Max(query.ExactStops.Value, 0);
        }

        return stopCount switch
        {
            0 => query.Direct ?? false,
            1 => query.OneStop ?? false,
            _ => query.TwoPlusStop ?? false
        };
    }

    private static bool MatchesAirlineFilters(SearchResult result, List<string> airlines, int legIndex)
    {
        if (airlines.Count == 0)
        {
            return true;
        }

        return result.Legs
            .ElementAtOrDefault(legIndex)?
            .Segments
            .Any(segment => airlines.Contains(segment.MarketingCarrierName, StringComparer.OrdinalIgnoreCase) ||
                airlines.Contains(segment.MarketingCarrierCode, StringComparer.OrdinalIgnoreCase)) == true;
    }

    private static bool MatchesAirportFilters(
        SearchResult result,
        List<string> departureAirports,
        List<string> arrivalAirports,
        int legIndex)
    {
        var leg = result.Legs.ElementAtOrDefault(legIndex);
        return (departureAirports.Count == 0 || departureAirports.Contains(leg?.OriginAirport, StringComparer.OrdinalIgnoreCase))
            && (arrivalAirports.Count == 0 || arrivalAirports.Contains(leg?.DestinationAirport, StringComparer.OrdinalIgnoreCase));
    }

    private static bool MatchesTimes(SearchResultLeg? leg, (int Min, int Max)? departure, (int Min, int Max)? arrival)
    {
        static bool InRange(DateTime time, (int Min, int Max)? range)
        {
            if (range is null) return true;
            var minutes = GetClockMinutes(time);
            return minutes >= range.Value.Min && minutes <= range.Value.Max;
        }

        if (leg is null) return departure is null && arrival is null;
        return InRange(leg.DepartureLocalTime, departure) && InRange(leg.ArrivalLocalTime, arrival);
    }

    private static int GetClockMinutes(DateTime dateTime) => (dateTime.Hour * 60) + dateTime.Minute;

    private static string BuildLegFilterKey(SearchResultLeg leg)
    {
        static string FlightNumberKey(string number)
        {
            var digits = number.TrimStart('0');
            return digits.Length > 0 && digits.All(char.IsAsciiDigit) ? digits : number;
        }

        var segmentKey = string.Join(
            "|",
            leg.Segments.Select(segment =>
                $"{segment.MarketingCarrierCode}-{FlightNumberKey(segment.FlightNumber)}-{segment.OriginAirport}-{segment.DestinationAirport}-{segment.DepartureLocalTime:O}-{segment.ArrivalLocalTime:O}"));

        return $"{leg.OriginAirport}-{leg.DestinationAirport}-{leg.DepartureLocalTime:O}-{leg.ArrivalLocalTime:O}-{segmentKey}";
    }

    private sealed record SearchFareOption(List<SearchResultLeg> Legs, SearchResultPriceOption Price)
    {
        public (string OutboundId, string? ReturnId) FlightKey => (Legs[0].Id, Legs.ElementAtOrDefault(1)?.Id);
    }
}
