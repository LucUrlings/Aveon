using System.Net;
using System.Text;
using System.Text.Json;
using backend.Infrastructure.Caching;
using backend.Infrastructure.Models;
using backend.Infrastructure.Providers.FlightApi;
using backend.Infrastructure.Providers.FlightApi.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace backend.Tests;

public sealed class FlightApiClientTests
{
    [Fact]
    public async Task SearchOneWayAsync_ReturnsCachedResponse_WithoutCallingHttp()
    {
        var cache = new RecordingProviderResponseCache
        {
            CachedFlightResponse = new FlightApiOneWayResponse
            {
                Itineraries = [new FlightApiItinerary { Id = "cached-itinerary" }]
            }
        };
        var handler = new RecordingHttpMessageHandler();
        var gate = new RecordingGate();
        var client = CreateClient(handler, cache, gate);

        var response = await client.SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None);

        Assert.Equal("cached-itinerary", response.Itineraries[0].Id);
        Assert.Equal(0, handler.CallCount);
        Assert.Equal(0, gate.Acquisitions);
        Assert.Equal(1, gate.CacheHits);
        Assert.Contains("provider:flightapi:oneway:DUB:AMS:2026-05-15:1:premium economy:EUR", cache.RequestedKeys);
    }

    [Fact]
    public async Task SearchOneWayAsync_CallsExpectedPath_AndStoresResponse()
    {
        var cache = new RecordingProviderResponseCache();
        var handler = new RecordingHttpMessageHandler(
            """{"itineraries":[{"id":"live-itinerary"}],"legs":[],"segments":[],"places":[],"carriers":[],"agents":[]}""");
        var gate = new RecordingGate();
        var client = CreateClient(handler, cache, gate);

        var response = await client.SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None);

        Assert.Equal("live-itinerary", response.Itineraries[0].Id);
        Assert.Equal("https://api.flightapi.io/onewaytrip/test-key/DUB/AMS/2026-05-15/1/0/0/Premium_Economy/EUR", handler.LastRequestUri);
        Assert.Equal("provider:flightapi:oneway:DUB:AMS:2026-05-15:1:premium economy:EUR", cache.LastSetKey);
        Assert.NotNull(cache.LastFlightResponse);
        Assert.Equal((1, 1), (gate.Acquisitions, gate.Releases));
    }

    [Fact]
    public async Task SearchAirportsAsync_CallsExpectedPath_AndStoresResponse()
    {
        var cache = new RecordingProviderResponseCache();
        var handler = new RecordingHttpMessageHandler("""{"data":[{"fs":"DUB","name":"Dublin"}]}""");
        var client = CreateClient(handler, cache);

        var response = await client.SearchAirportsAsync(" Dublin Airport ", CancellationToken.None);

        Assert.Equal("DUB", response.Data[0].Fs);
        Assert.Equal("https://api.flightapi.io/iata/test-key?name=%20Dublin%20Airport%20&type=airport", handler.LastRequestUri);
        Assert.Equal("provider:flightapi:airport-lookup:dublin airport", cache.LastSetKey);
        Assert.NotNull(cache.LastAirportLookupResponse);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ProviderCacheOutage_DoesNotDiscardLiveFares(bool failRead, bool failWrite)
    {
        var cache = new RecordingProviderResponseCache { FailRead = failRead, FailWrite = failWrite };
        var handler = new RecordingHttpMessageHandler("""{"itineraries":[{"id":"live"}]}""");
        var client = CreateClient(handler, cache);

        var oneWay = await client.SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None);
        var roundTrip = await client.SearchRoundTripAsync(
            new("DUB", "AMS", new(2026, 5, 15), new(2026, 5, 20), 1, "economy"), CancellationToken.None);

        Assert.Equal("live", Assert.Single(oneWay.Itineraries).Id);
        Assert.Equal("live", Assert.Single(roundTrip.Itineraries).Id);
        Assert.Equal(2, handler.CallCount);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""{"error":"temporarily unavailable"}""")]
    [InlineData("""{"itineraries":null}""")]
    [InlineData("""{"itineraries":[null]}""")]
    [InlineData("""{"itineraries":[{"leg_ids":null}]}""")]
    [InlineData("""{"itineraries":[{"pricing_options":null}]}""")]
    [InlineData("""{"itineraries":[{"leg_ids":["L"],"pricing_options":[{"price":{"amount":100}}]}]}""")]
    [InlineData("""{"itineraries":[{"leg_ids":["L"],"pricing_options":[{"price":{"amount":100}}]}],"legs":[{"id":"L","segment_ids":["S"]}]}""")]
    [InlineData("""{"itineraries":[{"leg_ids":["L"],"pricing_options":[{"price":{"amount":100}}]}],"legs":[{"id":"L","segment_ids":["S"]}],"segments":[{"id":"S","departure":"2028-05-15T08:00:00"}]}""")]
    [InlineData("""{"itineraries":[],"segments":null}""")]
    [InlineData("""{"itineraries":[],"agents":[null]}""")]
    public async Task MalformedSuccess_IsNotCachedAsAnEmptySearch(string payload)
    {
        var cache = new RecordingProviderResponseCache();
        var client = CreateClient(new RecordingHttpMessageHandler(payload), cache);

        await Assert.ThrowsAnyAsync<JsonException>(() => client.SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None));

        Assert.Null(cache.LastSetKey);
    }

    [Fact]
    public Task RoundTrip_DoesNotCacheAOneWayFareAsAnEmptySearch() =>
        AssertRejectedRoundTripAsync("""
            {"itineraries":[{"leg_ids":["L"],"pricing_options":[{"price":{"amount":100}}]}],
             "legs":[{"id":"L","segment_ids":["S"]}],
             "segments":[{"id":"S","departure":"2028-05-15T08:00:00","arrival":"2028-05-15T10:00:00"}]}
            """);

    private const string SameDayReturns = """
        {"itineraries":[{"leg_ids":["O","I1"],"pricing_options":[{"price":{"amount":175}}]},
                        {"leg_ids":["O","I2"],"pricing_options":[{"price":{"amount":180}}]}],
         "legs":[{"id":"O","segment_ids":["S1"]},{"id":"I1","segment_ids":["S2"]},{"id":"I2","segment_ids":["S3"]}],
         "segments":[{"id":"S1","departure":"2028-05-15T08:00:00","arrival":"2028-05-15T10:00:00"},
                     {"id":"S2","departure":"2028-05-15T09:00:00","arrival":"2028-05-15T11:00:00"},
                     {"id":"S3","departure":"2028-05-15T16:00:00","arrival":"2028-05-15T18:00:00"}]}
        """;

    [Theory]
    [InlineData("09:30:00")]
    [InlineData("10:00:00")]
    public Task RoundTrip_RejectsCachedAndLiveFaresThatReturnBeforeOrAtArrival(string returnTime) =>
        AssertRejectedRoundTripAsync(SameDayReturns.Replace("16:00:00", returnTime));

    [Fact]
    public Task RoundTrip_RejectsCachedAndLiveSplitFaresWithOnlyAnOutboundCheckout() =>
        AssertRejectedRoundTripAsync("""
            {"itineraries":[{"leg_ids":["O","I"],"deepLink":"/out?ticket_price=100","pricing_options":[
                {"price":{"amount":175},"items":[{"segment_ids":["S1"],"url":"https://www.skyscanner.nl/out?ticket_price=100"},
                                                  {"segment_ids":["S2"],"url":"/in?ticket_price=75"}]}]}],
             "legs":[{"id":"O","segment_ids":["S1"]},{"id":"I","segment_ids":["S2"]}],
             "segments":[{"id":"S1","departure":"2028-05-15T08:00:00","arrival":"2028-05-15T10:00:00"},
                         {"id":"S2","departure":"2028-05-15T16:00:00","arrival":"2028-05-15T18:00:00"}]}
            """);

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("[\"S1\"]")]
    public Task MissingTicket_CannotTurnAPartialTicketIntoACompleteTrip(string segments) =>
        AssertRejectedRoundTripAsync($$$"""
            {"itineraries":[{"leg_ids":["O","I"],"pricing_options":[
                {"items":[null,{"segment_ids":{{{segments}}},"price":{"amount":100},"url":"/out"}]}]}],
             "legs":[{"id":"O","segment_ids":["S1"]},{"id":"I","segment_ids":["S2"]}],
             "segments":[{"id":"S1","departure":"2028-05-15T08:00:00","arrival":"2028-05-15T10:00:00"},
                         {"id":"S2","departure":"2028-05-15T16:00:00","arrival":"2028-05-15T18:00:00"}]}
            """);

    private static async Task AssertRejectedRoundTripAsync(string payload)
    {
        var cache = new RecordingProviderResponseCache
        {
            CachedFlightResponse = JsonSerializer.Deserialize<FlightApiOneWayResponse>(payload)
        };
        var handler = new RecordingHttpMessageHandler(payload);
        var client = CreateClient(handler, cache);

        await Assert.ThrowsAsync<JsonException>(() => client.SearchRoundTripAsync(
            new("DUB", "AMS", new(2028, 5, 15), new(2028, 5, 15), 1, "economy"), CancellationToken.None));

        Assert.Equal(1, handler.CallCount);
        Assert.Null(cache.LastSetKey);
    }

    [Fact]
    public async Task RoundTrip_ReusesCachedResponseWithAValidAlternativeReturn()
    {
        var cache = new RecordingProviderResponseCache
        {
            CachedFlightResponse = JsonSerializer.Deserialize<FlightApiOneWayResponse>(SameDayReturns)
        };
        var handler = new RecordingHttpMessageHandler();
        var response = await CreateClient(handler, cache).SearchRoundTripAsync(
            new("DUB", "AMS", new(2028, 5, 15), new(2028, 5, 15), 1, "economy"), CancellationToken.None);

        Assert.Same(cache.CachedFlightResponse, response);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task CachedResponse_KeepsCompleteTicketAndValidMetadataAlongsideMalformedRows()
    {
        const string payload = """
            {"itineraries":[{"pricing_options":null},
                            {"id":"valid","leg_ids":["L"],"deepLink":"/broken","pricing_options":[
                                {"items":[null,{"segment_ids":["S"],"price":{"amount":120},"url":"/valid"}]}]}],
             "legs":[{"id":"L","segment_ids":["S"]}],
             "segments":[{"id":"S","departure":"2028-05-15T08:00:00","arrival":"2028-05-15T10:00:00"}],
             "agents":[null,{"id":"A"}],"places":[{"id":1},null],"carriers":[null,{"id":2}]}
            """;
        var cache = new RecordingProviderResponseCache
        {
            CachedFlightResponse = JsonSerializer.Deserialize<FlightApiOneWayResponse>(payload)
        };
        var handler = new RecordingHttpMessageHandler();

        var response = await CreateClient(handler, cache).SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None);

        Assert.Equal(0, handler.CallCount);
        var itinerary = Assert.Single(response.Itineraries);
        Assert.Equal("valid", itinerary.Id);
        Assert.Null(itinerary.DeepLink);
        Assert.Equal("/valid", Assert.Single(Assert.Single(itinerary.PricingOptions).Items).Url);
        Assert.Equal("A", Assert.Single(response.Agents).Id);
        Assert.Equal(1, Assert.Single(response.Places).Id);
        Assert.Equal(2, Assert.Single(response.Carriers).Id);
    }

    [Theory]
    [InlineData("null", false)]
    [InlineData("[\"A\",null]", true)]
    public async Task MissingAgentIds_KeepTheTicketWithItsOwnSeller(string agentIds, bool cached)
    {
        var payload = $$$"""
            {"itineraries":[{"leg_ids":["L"],"pricing_options":[{"agent_ids":{{{agentIds}}},
                "items":[{"agent_id":"B","segment_ids":["S"],"price":{"amount":120},"url":"/valid"}]}]}],
             "legs":[{"id":"L","segment_ids":["S"]}],
             "segments":[{"id":"S","departure":"2028-05-15T08:00:00","arrival":"2028-05-15T10:00:00"}]}
            """;
        var cache = new RecordingProviderResponseCache
        {
            CachedFlightResponse = cached ? JsonSerializer.Deserialize<FlightApiOneWayResponse>(payload) : null
        };
        var handler = new RecordingHttpMessageHandler(payload);
        var response = await CreateClient(handler, cache).SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None);

        Assert.Equal(cached ? 0 : 1, handler.CallCount);
        Assert.Same(cached ? cache.CachedFlightResponse : cache.LastFlightResponse, response);
        var option = Assert.Single(Assert.Single(response.Itineraries).PricingOptions);
        Assert.Empty(option.AgentIds);
        Assert.Equal("B", Assert.Single(option.Items).AgentId);
    }

    [Fact]
    public async Task LiveResponse_CachesUsableFareDespiteBrokenSellerAndIncompleteScheduleRows()
    {
        var cache = new RecordingProviderResponseCache();
        var handler = new RecordingHttpMessageHandler("""
            {"itineraries":[{"leg_ids":["missing"],"pricing_options":[{"price":{"amount":100}}]},
                            {"leg_ids":["L"],"deepLink":"/broken","pricing_options":[{"items":null},
                                {"price":{"amount":120},"items":[{"url":"/valid"}]}]}],
             "legs":[{"id":"broken","segment_ids":null},{"id":"L","segment_ids":["S"]}],
             "segments":[{"id":"S"},{"id":"S","departure":"2028-05-15T08:00:00","arrival":"2028-05-15T10:00:00"}]}
            """);

        var response = await CreateClient(handler, cache).SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None);

        var itinerary = Assert.Single(response.Itineraries, item => item.LegIds.Contains("L"));
        Assert.Null(itinerary.DeepLink);
        var option = Assert.Single(itinerary.PricingOptions);
        Assert.Equal("/valid", Assert.Single(option.Items).Url);
        Assert.Equal("L", Assert.Single(response.Legs).Id);
        Assert.Same(response, cache.LastFlightResponse);
    }

    [Fact]
    public async Task MalformedAirportLookup_IsNotCached()
    {
        var cache = new RecordingProviderResponseCache();
        var client = CreateClient(new RecordingHttpMessageHandler("""{"error":"unavailable"}"""), cache);

        await Assert.ThrowsAnyAsync<JsonException>(() => client.SearchAirportsAsync("Dublin", CancellationToken.None));

        Assert.Null(cache.LastSetKey);
    }

    [Fact]
    public async Task CorruptCacheEntry_IsReplacedWithValidEmptyResponse()
    {
        var cache = new RecordingProviderResponseCache
        {
            CachedFlightResponse = new FlightApiOneWayResponse { Itineraries = null! }
        };
        var handler = new RecordingHttpMessageHandler("""{"itineraries":[]}""");
        var client = CreateClient(handler, cache);

        var response = await client.SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None);

        Assert.Empty(response.Itineraries);
        Assert.Same(response, cache.LastFlightResponse);
        Assert.Equal(1, handler.CallCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?ticket_price=")]
    public async Task CachedFareWithoutAPrice_IsReplacedWithAFarePricedInTheBookingLink(string cachedQuery)
    {
        const string payload = """
            {"itineraries":[{"leg_ids":["L"],"pricing_options":[{"items":[{"url":"/book?ticket_price=120"}]}]}],
             "legs":[{"id":"L","segment_ids":["S"]}],
             "segments":[{"id":"S","departure":"2028-05-15T08:00:00","arrival":"2028-05-15T10:00:00"}]}
            """;
        var cache = new RecordingProviderResponseCache
        {
            CachedFlightResponse = JsonSerializer.Deserialize<FlightApiOneWayResponse>(payload.Replace("?ticket_price=120", cachedQuery))
        };
        var handler = new RecordingHttpMessageHandler(payload);

        var response = await CreateClient(handler, cache).SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None);

        Assert.Equal(1, handler.CallCount);
        Assert.Same(response, cache.LastFlightResponse);
    }

    [Fact]
    public async Task ConcurrentSearches_ShareTheCacheReadBeforeIssuingALiveRequest()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cache = new RecordingProviderResponseCache { ReadBarrier = release.Task };
        var handler = new RecordingHttpMessageHandler("""{"itineraries":[]}""");
        var client = CreateClient(handler, cache);
        var first = client.SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None);
        var second = client.SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None);
        release.SetResult();

        await Task.WhenAll(first, second);

        Assert.Single(cache.RequestedKeys);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task SearchDepartureScheduleAsync_CallsV1ScheduleThroughTheSharedGate()
    {
        var handler = new RecordingHttpMessageHandler("""{"airport":{"pluginData":{"details":{"name":"Dublin","code":{"iata":"DUB"},"position":{"latitude":53.42,"longitude":-6.27}},"schedule":{"departures":{"page":{"current":2,"total":3},"data":[]}}}}}""");
        var gate = new RecordingGate();
        var logger = new RecordingLogger<FlightApiClient>();
        var client = CreateClient(handler, new RecordingProviderResponseCache(), gate, logger: logger);

        var response = await client.SearchDepartureScheduleAsync(" dub ", 2, CancellationToken.None);

        Assert.Equal("DUB", response.Airport?.PluginData?.Details?.Code?.Iata);
        Assert.Equal("https://api.flightapi.io/schedule/test-key?mode=departures&iata=DUB&page=2", handler.LastRequestUri);
        Assert.Equal((1, 1), (gate.Acquisitions, gate.Releases));
        Assert.Contains(logger.Messages, message => message.Contains("live FlightAPI departure schedule", StringComparison.Ordinal));
        Assert.Contains(logger.Messages, message => message.Contains("cache miss or refresh", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SearchDepartureScheduleV2Async_CallsExactDateScheduleThroughTheSharedGate()
    {
        var handler = new RecordingHttpMessageHandler("""{"data":{"header":{"departureAirport":{"fs":"DUB"}},"flights":[{"airport":{"fs":"AMS","city":"Amsterdam"}}]}}""");
        var gate = new RecordingGate();
        var client = CreateClient(handler, new RecordingProviderResponseCache(), gate);

        var response = await client.SearchDepartureScheduleV2Async(" dub ", new DateOnly(2026, 9, 18), 2, CancellationToken.None);

        Assert.Equal("AMS", Assert.Single(response.Data!.Flights!).Airport?.Fs);
        Assert.Equal("https://api.flightapi.io/schedule/v2/test-key?mode=dep&iata=DUB&year=2026&month=09&day=18&page=2", handler.LastRequestUri);
        Assert.Equal((1, 1), (gate.Acquisitions, gate.Releases));
    }

    [Fact]
    public async Task SearchDepartureScheduleAsync_RetriesFlightApisGenericTransientBadRequest()
    {
        var handler = new TransientScheduleBadRequestHandler(2);
        var gate = new RecordingGate();
        var client = CreateClient(handler, new RecordingProviderResponseCache(), gate);

        var response = await client.SearchDepartureScheduleAsync("DXB", 1, CancellationToken.None);

        Assert.Equal("DXB", response.Airport?.PluginData?.Details?.Code?.Iata);
        Assert.Equal(3, handler.CallCount);
        Assert.Equal((3, 3), (gate.Acquisitions, gate.Releases));
    }

    [Fact]
    public async Task SearchDepartureScheduleAsync_DoesNotRetryOtherBadRequests()
    {
        var handler = new TransientScheduleBadRequestHandler(3, "Invalid airport code");
        var gate = new RecordingGate();
        var client = CreateClient(handler, new RecordingProviderResponseCache(), gate);

        var error = await Assert.ThrowsAsync<FlightApiResponseException>(() =>
            client.SearchDepartureScheduleAsync("DXB", 1, CancellationToken.None));

        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Equal(1, handler.CallCount);
        Assert.Equal((1, 1), (gate.Acquisitions, gate.Releases));
    }

    [Fact]
    public async Task SearchOneWayAsync_Throws_WhenApiKeyMissing()
    {
        var cache = new RecordingProviderResponseCache();
        var handler = new RecordingHttpMessageHandler();
        var client = new FlightApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("https://api.flightapi.io/") },
            Options.Create(new FlightApiOptions()),
            cache,
            CreateGate(),
            new ProviderRequestCoalescer(),
            NullLogger<FlightApiClient>.Instance);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None));

        Assert.Equal("FlightApi:ApiKey is not configured.", error.Message);
    }

    [Fact]
    public async Task LiveSimpleOrderedOptimizedAirportAndScheduleRequests_ShareTheSameFivePermitGate()
    {
        var cache = new RecordingProviderResponseCache();
        var handler = new ConcurrentTrackingHttpMessageHandler(
            """{"itineraries":[],"legs":[],"segments":[],"places":[],"carriers":[],"agents":[]}""");
        using var gate = new FlightApiRequestGate(Options.Create(new FlightApiOptions { MaxConcurrentRequests = 5 }));
        var client = CreateClient(handler, cache, gate);

        var orderedEdges = Enumerable.Range(0, 4).Select(offset =>
            client.SearchOneWayAsync(CreateSearchRequest() with { DepartureDate = new DateOnly(2026, 5, 15).AddDays(offset) }, CancellationToken.None));
        var optimizedEdges = Enumerable.Range(4, 4).Select(offset =>
            client.SearchOneWayAsync(CreateSearchRequest() with { DepartureDate = new DateOnly(2026, 5, 15).AddDays(offset) }, CancellationToken.None));
        await Task.WhenAll(orderedEdges.Concat(optimizedEdges).Cast<Task>().Concat(new Task[] {
            client.SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None),
            client.SearchRoundTripAsync(new ProviderRoundTripSearchRequest("DUB", "AMS", new DateOnly(2026, 5, 15), new DateOnly(2026, 5, 20), 1, "economy"), CancellationToken.None),
            client.SearchAirportsAsync("Dublin", CancellationToken.None),
            client.SearchDepartureScheduleAsync("DUB", 1, CancellationToken.None),
            client.SearchDepartureScheduleV2Async("DUB", new DateOnly(2026, 5, 15), 1, CancellationToken.None)
        }));

        Assert.Equal(12, handler.CallCount);
        Assert.InRange(handler.MaximumConcurrentCalls, 1, 5);
    }

    [Fact]
    public async Task FailedAndCanceledRequests_ReleaseTheirPermit()
    {
        var failureGate = new RecordingGate();
        var failureClient = CreateClient(new StatusHttpMessageHandler(HttpStatusCode.InternalServerError), new RecordingProviderResponseCache(), failureGate, maxAttempts: 1);
        await Assert.ThrowsAsync<FlightApiResponseException>(() => failureClient.SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None));
        Assert.Equal((1, 1), (failureGate.Acquisitions, failureGate.Releases));

        var cancellationGate = new RecordingGate();
        var cancellationClient = CreateClient(new CancelingHttpMessageHandler(), new RecordingProviderResponseCache(), cancellationGate);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancellationClient.SearchOneWayAsync(CreateSearchRequest(), cancellation.Token));
        await cancellationGate.WaitForReleaseAsync(TimeSpan.FromSeconds(1));
        Assert.Equal((1, 1), (cancellationGate.Acquisitions, cancellationGate.Releases));
    }

    [Fact]
    public async Task ProviderError_ExposesBoundedSanitizedDiagnosticsAndCorrelationId()
    {
        var logger = new RecordingLogger<FlightApiClient>();
        var handler = new DiagnosticErrorHandler(
            HttpStatusCode.BadRequest,
            """{"message":"Invalid route for key test-key token=provider-secret","debug":"must-not-be-logged"}""",
            "provider-request-123");
        var client = CreateClient(handler, new RecordingProviderResponseCache(), logger: logger);

        var error = await Assert.ThrowsAsync<FlightApiResponseException>(() =>
            client.SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None));

        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Equal("provider-request-123", error.ProviderRequestId);
        Assert.Contains("Invalid route", error.ResponseSummary);
        Assert.Contains("[redacted]", error.ResponseSummary);
        Assert.DoesNotContain("test-key", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("provider-secret", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("must-not-be-logged", error.Message, StringComparison.Ordinal);
        Assert.Contains("provider-request-123", error.Message);

        var renderedLogs = string.Join('\n', logger.Messages);
        Assert.Contains("Invalid route", renderedLogs);
        Assert.Contains("provider-request-123", renderedLogs);
        Assert.DoesNotContain("test-key", renderedLogs, StringComparison.Ordinal);
        Assert.DoesNotContain("provider-secret", renderedLogs, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"message":"\uD800"}""")]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(null)]
    public async Task TransientFailure_RetriesWithinCallerTimeout(HttpStatusCode? status, string body = "")
    {
        var gate = new RecordingGate();
        var handler = new FailOnceHandler(status, body: body);
        var client = CreateClient(handler, new RecordingProviderResponseCache(), gate);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        await client.SearchOneWayAsync(CreateSearchRequest(), timeout.Token);

        Assert.Equal(2, handler.CallCount);
        Assert.Equal((2, 2), (gate.Acquisitions, gate.Releases));
        Assert.Equal(status == HttpStatusCode.TooManyRequests ? 1 : 0, gate.ThrottledResponses);
    }

    [Fact]
    public async Task RetryAfter_PreservesProviderCooldownBeyondTheLocalBackoffCap()
    {
        var gate = new RecordingGate();
        var handler = new FailOnceHandler(HttpStatusCode.TooManyRequests, retryAfterSeconds: 60);
        var client = CreateClient(handler, new RecordingProviderResponseCache(), gate, maxAttempts: 1);
        await Assert.ThrowsAsync<FlightApiResponseException>(() =>
            client.SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None));

        Assert.Equal(TimeSpan.FromSeconds(60), gate.LastCooldown);
    }

    [Fact]
    public async Task RetryAfter_PausesOtherKeysEvenOnTheLastAttempt()
    {
        using var gate = new FlightApiRequestGate(Options.Create(new FlightApiOptions { MaxConcurrentRequests = 1 }));
        var handler = new FailOnceHandler(HttpStatusCode.TooManyRequests, retryAfterSeconds: 30);
        var client = CreateClient(handler, new RecordingProviderResponseCache(), gate, maxAttempts: 1);
        await Assert.ThrowsAsync<FlightApiResponseException>(() =>
            client.SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None));

        using var cancellation = new CancellationTokenSource();
        var queued = client.SearchOneWayAsync(CreateSearchRequest() with { Adults = 2 }, cancellation.Token);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task UnreadableBadRequestBody_DoesNotRetryOrLoseStatus()
    {
        var gate = new RecordingGate();
        var client = CreateClient(new StalledContentHandler(HttpStatusCode.BadRequest),
            new RecordingProviderResponseCache(), gate, timeout: TimeSpan.FromMilliseconds(100));

        var error = await Assert.ThrowsAsync<FlightApiResponseException>(() =>
            client.SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Equal((1, 1), (gate.Acquisitions, gate.Releases));
    }

    [Fact]
    public async Task BodyRead_RespectsHttpTimeoutAndReleasesPermit()
    {
        var gate = new RecordingGate();
        var client = CreateClient(new StalledContentHandler(), new RecordingProviderResponseCache(), gate,
            maxAttempts: 1, timeout: TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal((1, 1), (gate.Acquisitions, gate.Releases));
    }

    [Fact]
    public async Task ConcurrentIdenticalCacheMisses_AreCoalescedBeforeTheLiveRequestGate()
    {
        var cache = new RecordingProviderResponseCache();
        var handler = new ConcurrentTrackingHttpMessageHandler(
            """{"itineraries":[],"legs":[],"segments":[],"places":[],"carriers":[],"agents":[]}""");
        var gate = new RecordingGate();
        var coalescer = new ProviderRequestCoalescer();
        var client = CreateClient(handler, cache, gate, coalescer);

        await Task.WhenAll(
            client.SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None),
            client.SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None),
            client.SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None));

        Assert.Equal(1, handler.CallCount);
        Assert.Equal((1, 1), (gate.Acquisitions, gate.Releases));
    }

    [Fact]
    public async Task CoalescedWork_LeaderCancellationDoesNotCancelAnActiveFollower()
    {
        var coalescer = new ProviderRequestCoalescer();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var expected = new FlightApiOneWayResponse();
        var factoryCalls = 0;
        using var leaderCancellation = new CancellationTokenSource();

        var leader = coalescer.RunAsync<FlightApiOneWayResponse>(
            "shared-provider-request",
            async sharedCancellationToken =>
            {
                Interlocked.Increment(ref factoryCalls);
                started.TrySetResult();
                await release.Task.WaitAsync(sharedCancellationToken);
                return expected;
            },
            leaderCancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(1));
        var follower = coalescer.RunAsync<FlightApiOneWayResponse>(
            "shared-provider-request",
            _ => throw new InvalidOperationException("The follower must join the existing request."),
            CancellationToken.None);

        leaderCancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await leader);
        release.TrySetResult();

        Assert.Same(expected, await follower);
        Assert.Equal(1, factoryCalls);
    }

    [Fact]
    public async Task CoalescedWork_CancelsSharedOperationAfterLastWaiterLeaves()
    {
        var coalescer = new ProviderRequestCoalescer();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sharedCancellationObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var factoryCalls = 0;
        using var leaderCancellation = new CancellationTokenSource();
        using var followerCancellation = new CancellationTokenSource();

        var leader = coalescer.RunAsync<FlightApiOneWayResponse>(
            "abandoned-provider-request",
            async sharedCancellationToken =>
            {
                Interlocked.Increment(ref factoryCalls);
                started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, sharedCancellationToken);
                    throw new InvalidOperationException("The shared request unexpectedly completed.");
                }
                catch (OperationCanceledException) when (sharedCancellationToken.IsCancellationRequested)
                {
                    sharedCancellationObserved.TrySetResult();
                    throw;
                }
            },
            leaderCancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(1));
        var follower = coalescer.RunAsync<FlightApiOneWayResponse>(
            "abandoned-provider-request",
            _ => throw new InvalidOperationException("The follower must join the existing request."),
            followerCancellation.Token);

        leaderCancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await leader);
        Assert.False(sharedCancellationObserved.Task.IsCompleted);
        followerCancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await follower);

        await sharedCancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(1, factoryCalls);

        var replacementResult = new FlightApiOneWayResponse();
        var replacement = await coalescer.RunAsync(
            "abandoned-provider-request",
            _ => Task.FromResult(replacementResult),
            CancellationToken.None);
        Assert.Same(replacementResult, replacement);
    }

    [Fact]
    public async Task StructuredLogs_NeverContainProviderCredentialsOrBookingTokens()
    {
        var logger = new RecordingLogger<FlightApiClient>();
        var handler = new RecordingHttpMessageHandler(
            """{"itineraries":[{"id":"safe","deepLink":"https://book.example/fare?token=booking-secret"}],"legs":[],"segments":[],"places":[],"carriers":[],"agents":[]}""");
        var client = CreateClient(handler, new RecordingProviderResponseCache(), logger: logger);

        await client.SearchOneWayAsync(CreateSearchRequest(), CancellationToken.None);

        var renderedLogs = string.Join('\n', logger.Messages);
        Assert.DoesNotContain("test-key", renderedLogs, StringComparison.Ordinal);
        Assert.DoesNotContain("booking-secret", renderedLogs, StringComparison.Ordinal);
        Assert.DoesNotContain("token=", renderedLogs, StringComparison.OrdinalIgnoreCase);
    }

    private static ProviderSearchRequest CreateSearchRequest() =>
        new("DUB", "AMS", new DateOnly(2026, 5, 15), 1, "premium economy");

    private static FlightApiClient CreateClient(
        HttpMessageHandler handler,
        IProviderResponseCache cache,
        IFlightApiRequestGate? gate = null,
        IProviderRequestCoalescer? coalescer = null,
        ILogger<FlightApiClient>? logger = null,
        int maxAttempts = 3,
        TimeSpan? timeout = null) =>
        new(
            new HttpClient(handler)
            {
                BaseAddress = new Uri("https://api.flightapi.io/"),
                Timeout = timeout ?? TimeSpan.FromSeconds(100)
            },
            Options.Create(new FlightApiOptions
            {
                ApiKey = "test-key",
                Currency = "EUR",
                MaxConcurrentRequests = 5,
                MaxRetryAttempts = maxAttempts
            }),
            cache,
            gate ?? CreateGate(),
            coalescer ?? new ProviderRequestCoalescer(),
            logger ?? NullLogger<FlightApiClient>.Instance);

    private static IFlightApiRequestGate CreateGate() =>
        new FlightApiRequestGate(Options.Create(new FlightApiOptions { MaxConcurrentRequests = 5 }));

    private sealed class RecordingProviderResponseCache : IProviderResponseCache
    {
        public bool FailRead { get; init; }
        public bool FailWrite { get; init; }
        public Task ReadBarrier { get; init; } = Task.CompletedTask;

        public List<string> RequestedKeys { get; } = [];

        public string? LastSetKey { get; private set; }

        public FlightApiOneWayResponse? CachedFlightResponse { get; init; }

        public FlightApiOneWayResponse? LastFlightResponse { get; private set; }

        public FlightApiCodeLookupResponse? LastAirportLookupResponse { get; private set; }

        public async Task<T?> GetAsync<T>(string cacheKey, CancellationToken cancellationToken)
        {
            RequestedKeys.Add(cacheKey);
            await ReadBarrier.WaitAsync(cancellationToken);
            if (FailRead) throw new TimeoutException("cache read failed");

            object? value = typeof(T) == typeof(FlightApiOneWayResponse)
                ? CachedFlightResponse
                : null;

            return (T?)value;
        }

        public Task SetAsync<T>(string cacheKey, T response, CancellationToken cancellationToken)
        {
            if (FailWrite) throw new TimeoutException("cache write failed");
            LastSetKey = cacheKey;

            if (response is FlightApiOneWayResponse flightResponse)
            {
                LastFlightResponse = flightResponse;
            }

            if (response is FlightApiCodeLookupResponse airportLookupResponse)
            {
                LastAirportLookupResponse = airportLookupResponse;
            }

            return Task.CompletedTask;
        }
    }

    private sealed class RecordingHttpMessageHandler(string content = "{}") : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        public string? LastRequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount += 1;
            LastRequestUri = request.RequestUri?.OriginalString;

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class ConcurrentTrackingHttpMessageHandler(string content) : HttpMessageHandler
    {
        private int _callCount;
        private int _concurrentCalls;
        private int _maximumConcurrentCalls;

        public int CallCount => Volatile.Read(ref _callCount);

        public int MaximumConcurrentCalls => Volatile.Read(ref _maximumConcurrentCalls);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _callCount);
            var concurrentCalls = Interlocked.Increment(ref _concurrentCalls);
            UpdateMaximum(concurrentCalls);
            try
            {
                await Task.Delay(40, cancellationToken);
                var body = request.RequestUri!.AbsolutePath.StartsWith("/iata/", StringComparison.Ordinal)
                    ? """{"data":[]}"""
                    : content;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                };
            }
            finally
            {
                Interlocked.Decrement(ref _concurrentCalls);
            }
        }

        private void UpdateMaximum(int value)
        {
            while (true)
            {
                var currentMaximum = Volatile.Read(ref _maximumConcurrentCalls);
                if (value <= currentMaximum || Interlocked.CompareExchange(ref _maximumConcurrentCalls, value, currentMaximum) == currentMaximum)
                {
                    return;
                }
            }
        }
    }

    private sealed class RecordingGate : IFlightApiRequestGate
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _acquisitions;
        private int _releases;
        private int _cacheHits;
        private int _throttledResponses;

        public int Acquisitions => Volatile.Read(ref _acquisitions);
        public int Releases => Volatile.Read(ref _releases);
        public int CacheHits => Volatile.Read(ref _cacheHits);
        public int ThrottledResponses => Volatile.Read(ref _throttledResponses);
        public ValueTask<IDisposable> AcquireAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _acquisitions);
            return ValueTask.FromResult<IDisposable>(new Release(() =>
            {
                Interlocked.Increment(ref _releases);
                _released.TrySetResult();
            }));
        }
        public void RecordCacheHit() => Interlocked.Increment(ref _cacheHits);
        public void RecordLiveCall() { }
        public TimeSpan LastCooldown { get; private set; }
        public void RecordThrottledResponse(TimeSpan retryDelay)
        {
            LastCooldown = retryDelay;
            Interlocked.Increment(ref _throttledResponses);
        }
        public Task WaitForReleaseAsync(TimeSpan timeout) => _released.Task.WaitAsync(timeout);
        private sealed class Release(Action action) : IDisposable { private Action? _action = action; public void Dispose() => Interlocked.Exchange(ref _action, null)?.Invoke(); }
    }

    private sealed class StatusHttpMessageHandler(HttpStatusCode statusCode) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(statusCode));
    }

    private sealed class DiagnosticErrorHandler(HttpStatusCode statusCode, string body, string requestId) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            response.Headers.TryAddWithoutValidation("x-request-id", requestId);
            return Task.FromResult(response);
        }
    }

    private sealed class CancelingHttpMessageHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("Cancellation handler unexpectedly completed.");
        }
    }

    private sealed class StalledContentHandler(HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StreamContent(new StalledStream()) });

        private sealed class StalledStream : MemoryStream
        {
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return 0;
            }
        }
    }

    private sealed class FailOnceHandler(HttpStatusCode? status, int retryAfterSeconds = 0, string body = "") : HttpMessageHandler
    {
        public int CallCount { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            if (CallCount == 1)
            {
                if (status is null) throw new HttpRequestException("Connection reset");
                var failed = new HttpResponseMessage(status.Value) { Content = new StringContent(body) };
                failed.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(retryAfterSeconds));
                return Task.FromResult(failed);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"itineraries":[]}""", Encoding.UTF8, "application/json") });
        }
    }

    private sealed class TransientScheduleBadRequestHandler(int failures, string message = "Something went wrong, please try again") : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            if (CallCount <= failures)
            {
                var failed = new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent($"{{\"message\":\"{message}\"}}", Encoding.UTF8, "application/json")
                };
                failed.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
                return Task.FromResult(failed);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"airport":{"pluginData":{"details":{"code":{"iata":"DXB"}},"schedule":{"departures":{"data":[]}}}}}""",
                    Encoding.UTF8,
                    "application/json")
            });
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add($"{formatter(state, exception)} {exception?.Message}".Trim());
    }
}
