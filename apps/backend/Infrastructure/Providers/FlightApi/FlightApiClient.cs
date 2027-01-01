using backend.Infrastructure.Caching;
using backend.Infrastructure.Models;
using backend.Infrastructure.Providers.FlightApi.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace backend.Infrastructure.Providers.FlightApi;

public sealed class FlightApiClient(
    HttpClient httpClient,
    IOptions<FlightApiOptions> options,
    IProviderResponseCache providerResponseCache,
    IFlightApiRequestGate requestGate,
    IProviderRequestCoalescer requestCoalescer,
    ILogger<FlightApiClient> logger) : IFlightSearchProvider, IAirportLookupProvider, IAirportScheduleProvider
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly FlightApiOptions _options = options.Value;

    public Task<FlightApiOneWayResponse> SearchOneWayAsync(
        ProviderSearchRequest request,
        CancellationToken cancellationToken)
    {
        var cacheKey = ProviderCacheKeyBuilder.BuildFlightApiOneWaySearchKey(request);
        var cabinClass = MapCabinClass(request.CabinClass);
        var path = $"onewaytrip/{_options.ApiKey}/{request.OriginAirport}/{request.DestinationAirport}/{request.DepartureDate:yyyy-MM-dd}/{request.Adults}/0/0/{cabinClass}/{request.Currency}";
        return GetCachedResponseAsync<FlightApiOneWayResponse>(cacheKey, path, cancellationToken, expectedLegCount: 1);
    }

    public Task<FlightApiOneWayResponse> SearchRoundTripAsync(
        ProviderRoundTripSearchRequest request,
        CancellationToken cancellationToken)
    {
        var cacheKey = ProviderCacheKeyBuilder.BuildFlightApiRoundTripSearchKey(request);
        var cabinClass = MapCabinClass(request.CabinClass);
        var path = $"roundtrip/{_options.ApiKey}/{request.OriginAirport}/{request.DestinationAirport}/{request.DepartureDate:yyyy-MM-dd}/{request.ReturnDate:yyyy-MM-dd}/{request.Adults}/0/0/{cabinClass}/{request.Currency}";
        return GetCachedResponseAsync<FlightApiOneWayResponse>(cacheKey, path, cancellationToken, expectedLegCount: 2);
    }

    public Task<FlightApiCodeLookupResponse> SearchAirportsAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var cacheKey = ProviderCacheKeyBuilder.BuildFlightApiAirportLookupKey(query);
        var path = $"iata/{_options.ApiKey}?name={Uri.EscapeDataString(query)}&type=airport";
        return GetCachedResponseAsync<FlightApiCodeLookupResponse>(cacheKey, path, cancellationToken);
    }

    private Task<T> GetCachedResponseAsync<T>(string cacheKey, string path, CancellationToken cancellationToken, int expectedLegCount = 0)
        where T : class
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            throw new InvalidOperationException("FlightApi:ApiKey is not configured.");
        }

        // Include the cache read so a delayed miss cannot start a second request after the first finishes.
        return requestCoalescer.RunAsync<T>(cacheKey, async token =>
        {
            try
            {
                var cached = await providerResponseCache.GetAsync<T>(cacheKey, token);
                if (cached is not null)
                {
                    ValidateResponse(cached, expectedLegCount);
                    requestGate.RecordCacheHit();
                    logger.LogInformation("FlightApi cache hit for key {CacheKey}", cacheKey);
                    return cached;
                }
            }
            catch (Exception ex) when (IsCacheFailure(ex))
            {
                logger.LogWarning("FlightApi cache read failed for {CacheKey} ({Reason})", cacheKey, ex.GetType().Name);
            }

            logger.LogInformation("FlightApi cache miss for key {CacheKey}", cacheKey);
            var stopwatch = Stopwatch.StartNew();
            T live;
            try
            {
                live = await GetLiveResponseAsync<T>(path, token);
                ValidateResponse(live, expectedLegCount);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                logger.LogError(ex, "FlightApi request failed for {CacheKey} after {ElapsedMilliseconds} ms",
                    cacheKey, stopwatch.ElapsedMilliseconds);
                throw;
            }

            try
            {
                await providerResponseCache.SetAsync(cacheKey, live, token);
            }
            catch (Exception ex) when (IsCacheFailure(ex))
            {
                logger.LogWarning("FlightApi cache write failed for {CacheKey} ({Reason})", cacheKey, ex.GetType().Name);
            }

            logger.LogInformation("FlightApi request succeeded for {CacheKey} in {ElapsedMilliseconds} ms",
                cacheKey, stopwatch.ElapsedMilliseconds);
            return live;
        }, cancellationToken);
    }

    private static bool IsCacheFailure(Exception error) =>
        error is StackExchange.Redis.RedisException or TimeoutException or JsonException or IOException;

    private static void ValidateResponse(object response, int expectedLegCount)
    {
        // Explicit nulls can override the non-null list initializers on provider DTOs.
        static bool ValidList<TItem>(List<TItem>? items) =>
            items is not null && !items.Exists(static item => item is null);

        if (response is FlightApiCodeLookupResponse lookup && !ValidList(lookup.Data))
            throw new JsonException("Invalid airport collection in FlightApi response.");
        if (response is not FlightApiOneWayResponse fare) return;

        if (fare.Places is null || fare.Carriers is null || fare.Agents is null ||
            fare.Legs is null || fare.Segments is null || fare.Itineraries is null)
            throw new JsonException("Invalid collection in FlightApi response.");

        // Keep usable fares without caching a malformed response as a successful empty search.
        var discarded = fare.Places.RemoveAll(place => place is null);
        discarded += fare.Carriers.RemoveAll(carrier => carrier is null);
        discarded += fare.Agents.RemoveAll(agent => agent is null);
        discarded += fare.Legs.RemoveAll(leg => leg?.Id is null || !ValidList(leg.SegmentIds));
        discarded += fare.Segments.RemoveAll(segment => segment?.Id is null);
        discarded += fare.Itineraries.RemoveAll(itinerary => itinerary is null ||
            !ValidList(itinerary.LegIds) || itinerary.PricingOptions is null);
        for (var index = 0; index < fare.Itineraries.Count; index++)
        {
            var itinerary = fare.Itineraries[index];
            var options = itinerary.PricingOptions;
            var removed = options.RemoveAll(option => option?.Items is null);
            for (var i = options.Count - 1; i >= 0; i--)
            {
                // These IDs are only a fallback when a ticket doesn't identify its seller.
                if (!ValidList(options[i].AgentIds)) options[i] = options[i] with { AgentIds = [] };
                var items = options[i].Items;
                if (items.RemoveAll(item => item is null || !ValidList(item.SegmentIds)) == 0) continue;

                // After a missing ticket, require explicit segment coverage and an independent price.
                removed++;
                items.RemoveAll(item => item.SegmentIds.Count == 0);
                if (items.Count == 0) options.RemoveAt(i);
                else options[i] = options[i] with { Price = null };
            }
            if (removed == 0) continue;

            discarded += removed;
            // The shared checkout could belong to the discarded seller.
            fare.Itineraries[index] = itinerary with { DeepLink = null };
        }

        var offers = fare.Itineraries.Where(itinerary => itinerary.PricingOptions.Count > 0);
        if (discarded == 0 && !offers.Any()) return;
        var segments = fare.GetSegmentsById();
        var legs = fare.GetLegsById(segments);
        if (!offers.Any(itinerary => itinerary.GetFares(expectedLegCount, legs, segments).Any()))
            throw new JsonException("FlightApi returned no fares with a schedule and price.");
    }

    public async Task<FlightApiScheduleResponse> SearchDepartureScheduleAsync(
        string originAirport,
        int page,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            throw new InvalidOperationException("FlightApi:ApiKey is not configured.");
        }

        var origin = originAirport.Trim().ToUpperInvariant();
        var normalizedPage = Math.Max(page, 1);
        var path = $"schedule/{_options.ApiKey}?mode=departures&iata={Uri.EscapeDataString(origin)}&page={normalizedPage}";
        logger.LogInformation(
            "Calling live FlightAPI departure schedule for {OriginAirport}, page {Page} (cache miss or refresh)",
            origin,
            normalizedPage);
        return await GetLiveResponseAsync<FlightApiScheduleResponse>(
            path,
            cancellationToken,
            retryTransientScheduleBadRequest: true);
    }

    public async Task<FlightApiScheduleV2Response> SearchDepartureScheduleV2Async(
        string originAirport,
        DateOnly departureDate,
        int page,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            throw new InvalidOperationException("FlightApi:ApiKey is not configured.");
        }

        var origin = originAirport.Trim().ToUpperInvariant();
        var normalizedPage = Math.Clamp(page, 1, 4);
        var path = $"schedule/v2/{_options.ApiKey}?mode=dep&iata={Uri.EscapeDataString(origin)}&year={departureDate:yyyy}&month={departureDate:MM}&day={departureDate:dd}&page={normalizedPage}";
        logger.LogInformation(
            "Calling live FlightAPI v2 departure schedule for {OriginAirport} on {DepartureDate}, page {Page} (cache miss or refresh)",
            origin,
            departureDate,
            normalizedPage);
        return await GetLiveResponseAsync<FlightApiScheduleV2Response>(
            path,
            cancellationToken,
            retryTransientScheduleBadRequest: true);
    }

    private async Task<T> GetLiveResponseAsync<T>(
        string path,
        CancellationToken cancellationToken,
        bool retryTransientScheduleBadRequest = false)
        where T : class
    {
        var maximumAttempts = Math.Max(_options.MaxRetryAttempts, 1);

        for (var attempt = 1; ; attempt++)
        {
            TimeSpan retryDelay;
            string reason;
            try
            {
                using var lease = await requestGate.AcquireAsync(cancellationToken);
                // ResponseHeadersRead ends HttpClient's timeout at the headers. Bound the body read as well.
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(httpClient.Timeout);
                requestGate.RecordLiveCall();
                using var response = await httpClient.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (response.IsSuccessStatusCode)
                {
                    return await response.Content.ReadFromJsonAsync<T>(SerializerOptions, timeout.Token)
                        ?? throw new JsonException("FlightApi returned a null response.");
                }

                var status = response.StatusCode;
                retryDelay = GetRetryDelay(attempt, response);
                if (status == HttpStatusCode.TooManyRequests)
                {
                    requestGate.RecordThrottledResponse(retryDelay);
                }

                string summary;
                try
                {
                    summary = await ReadErrorSummaryAsync(response, timeout.Token);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
                    ex is IOException or HttpRequestException or OperationCanceledException or InvalidOperationException)
                {
                    // A broken diagnostic body must not change the retry policy for a known status.
                    summary = "Response body unavailable";
                }
                var retryable = status is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout
                    or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
                    or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout
                    || (retryTransientScheduleBadRequest && IsTransientScheduleBadRequest(status, summary));
                if (!retryable || attempt >= maximumAttempts)
                {
                    throw new FlightApiResponseException(status, summary, ProviderRequestId(response));
                }
                reason = $"HTTP {(int)status}";
            }
            catch (Exception ex) when (
                attempt < maximumAttempts && !cancellationToken.IsCancellationRequested &&
                ex is HttpRequestException { StatusCode: null } or IOException or OperationCanceledException)
            {
                reason = ex.GetType().Name;
                retryDelay = GetRetryDelay(attempt);
            }

            logger.LogWarning(
                "FlightApi request failed ({Reason}); retrying attempt {Attempt} of {MaximumAttempts} after {Delay}",
                reason, attempt + 1, maximumAttempts, retryDelay);
            await Task.Delay(retryDelay, cancellationToken);
        }
    }

    private static bool IsTransientScheduleBadRequest(HttpStatusCode statusCode, string summary) =>
        statusCode == HttpStatusCode.BadRequest
        && summary.Contains("Something went wrong", StringComparison.OrdinalIgnoreCase)
        && summary.Contains("try again", StringComparison.OrdinalIgnoreCase);

    private async Task<string> ReadErrorSummaryAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        const int maximumCharacters = 2048;
        if (response.Content is null) return "No response body";

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: false);
        var buffer = new char[maximumCharacters + 1];
        var read = await reader.ReadBlockAsync(buffer.AsMemory(), cancellationToken);
        var raw = new string(buffer, 0, Math.Min(read, maximumCharacters));
        var diagnostic = ExtractDiagnostic(raw);
        return SanitizeDiagnostic(diagnostic, read > maximumCharacters);
    }

    private static string ExtractDiagnostic(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "Empty response body";
        try
        {
            using var document = JsonDocument.Parse(raw);
            return FindDiagnostic(document.RootElement, 0) ?? "Provider returned an error without a message";
        }
        catch (JsonException)
        {
            return raw;
        }
    }

    private static string? FindDiagnostic(JsonElement value, int depth)
    {
        if (depth > 4) return null;
        if (value.ValueKind == JsonValueKind.String) return value.GetString();
        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
            {
                var found = FindDiagnostic(item, depth + 1);
                if (!string.IsNullOrWhiteSpace(found)) return found;
            }
            return null;
        }
        if (value.ValueKind != JsonValueKind.Object) return null;

        var preferredNames = new[] { "message", "error", "detail", "title", "reason" };
        foreach (var preferredName in preferredNames)
        {
            foreach (var property in value.EnumerateObject())
            {
                if (!string.Equals(property.Name, preferredName, StringComparison.OrdinalIgnoreCase)) continue;
                var found = FindDiagnostic(property.Value, depth + 1);
                if (!string.IsNullOrWhiteSpace(found)) return found;
            }
        }
        return null;
    }

    private string SanitizeDiagnostic(string? value, bool truncated)
    {
        var sanitized = string.IsNullOrWhiteSpace(value) ? "Provider returned an error without a message" : value;
        if (!string.IsNullOrWhiteSpace(_options.ApiKey)) sanitized = sanitized.Replace(_options.ApiKey, "[redacted]", StringComparison.Ordinal);
        sanitized = Regex.Replace(
            sanitized,
            "(?i)(api[_-]?key|token|secret|password|authorization)\\s*[:=]\\s*[^\\s,;&]+",
            "$1=[redacted]",
            RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(50));
        sanitized = Regex.Replace(sanitized, "\\s+", " ", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)).Trim();
        if (sanitized.Length > 512) sanitized = sanitized[..512];
        return truncated ? $"{sanitized}… [truncated]" : sanitized;
    }

    private static string? ProviderRequestId(HttpResponseMessage response)
    {
        var headerNames = new[] { "x-request-id", "request-id", "x-correlation-id", "cf-ray", "traceparent" };
        foreach (var headerName in headerNames)
        {
            if (!response.Headers.TryGetValues(headerName, out var values) &&
                (response.Content is null || !response.Content.Headers.TryGetValues(headerName, out values))) continue;
            var value = values.FirstOrDefault()?.Trim();
            if (string.IsNullOrWhiteSpace(value)) continue;
            var safe = new string(value.Where(character => char.IsLetterOrDigit(character) || character is '-' or '_' or '.' or ':').Take(128).ToArray());
            if (!string.IsNullOrWhiteSpace(safe)) return safe;
        }
        return null;
    }

    private TimeSpan GetRetryDelay(int attempt, HttpResponseMessage? response = null)
    {
        // The local backoff cap must never shorten the provider's requested cooldown.
        var retryAfter = response?.Headers.RetryAfter;
        if ((retryAfter?.Delta ?? retryAfter?.Date - DateTimeOffset.UtcNow) is { } cooldown)
            return cooldown > TimeSpan.Zero ? cooldown : TimeSpan.FromMilliseconds(100);

        var backoffMs = 250 * Math.Pow(2, attempt - 1) + Random.Shared.Next(151);
        var capMs = Math.Max(_options.MaxRetryDelaySeconds, 1) * 1000d;
        return TimeSpan.FromMilliseconds(Math.Min(backoffMs, capMs));
    }

    private static string MapCabinClass(string cabinClass) =>
        cabinClass.Trim().ToLowerInvariant() switch
        {
            "economy" => "Economy",
            "business" => "Business",
            "first" => "First",
            "premiumeconomy" => "Premium_Economy",
            "premium_economy" => "Premium_Economy",
            "premium economy" => "Premium_Economy",
            _ => "Economy"
        };
}
