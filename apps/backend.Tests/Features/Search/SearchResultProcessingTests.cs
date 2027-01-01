using System.Text.Json;
using backend.Features.Search;
using backend.Features.Search.Models;
using backend.Infrastructure.Caching;
using backend.Infrastructure.Models;
using backend.Infrastructure.Providers.FlightApi;
using backend.Infrastructure.Providers.FlightApi.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace backend.Tests;

public sealed class SearchResultProcessingTests
{
    private static readonly DateOnly Departure = new(2028, 5, 20);
    private static readonly SearchRequest Request = new(["DUB"], ["AMS"], [Departure], [Departure.AddDays(1)], 1, "economy");

    [Fact]
    public async Task OutboundList_IgnoresReturnTimesUntilAnOutboundIsChosen()
    {
        using var search = new Search();
        await search.StartAsync();
        var filter = new SearchResultsQuery { ReturnDepartureTime = "360-1439", ReturnArrivalTime = "0-1440" };
        var outbound = Assert.Single((await search.GetAsync(filter)).Response.Results);
        var selected = filter with { OutboundLegId = outbound.Legs[0].Id };

        Assert.Single((await search.GetAsync(selected)).Response.Results);
        Assert.Empty((await search.GetAsync(selected with { ReturnDepartureTime = "600-900" })).Response.Results);
    }

    [Fact]
    public async Task SyntheticReturn_UsesTheCheapestBookableFareOnEachLeg()
    {
        using var search = new Search
        {
            Outbound = Flights(Trip("O", Fare(90, linked: false), Fare(95, "B"))),
            Inbound = Flights(Trip("I", Fare(40, linked: false), Fare(50, "B")))
        };
        var outbound = Assert.Single((await search.StartAsync()).Response.Results);
        Assert.Equal(95m, outbound.PriceOptions[0].TotalPrice.Amount);
        Assert.Empty(outbound.PriceOptions[1].BookingLinks);
        var selected = await search.GetAsync(new() { OutboundLegId = outbound.Legs[0].Id });
        var fare = Assert.Single(Assert.Single(selected.Response.Results).PriceOptions);
        Assert.Equal(145m, fare.TotalPrice.Amount);
        Assert.Equal(2, fare.BookingLinks.Count);
    }

    [Theory]
    [InlineData("#")]
    [InlineData("/")]
    [InlineData("//")]
    [InlineData("https://")]
    [InlineData("https://www.skyscanner.nl/")]
    [InlineData("//www.skyscanner.nl/#booking")]
    public async Task PlaceholderCheckout_UsesTheItineraryLinkOrTheNextBookableSeller(string placeholder)
    {
        var cheap = Fare(90) with { Items = [new() { AgentId = "A", Url = placeholder }] };
        var inbound = Fare(50) with { Items = [new() { AgentId = "A", Url = placeholder }] };
        using var search = new Search
        {
            Outbound = Flights(Trip("O", cheap, Fare(105, "B"))),
            Inbound = Flights(Trip("I", inbound) with { DeepLink = "/return?ticket_price=50" })
        };
        var outbound = Assert.Single((await search.StartAsync()).Response.Results);
        Assert.Empty(outbound.PriceOptions[1].BookingLinks);
        var selected = await search.GetAsync(new() { OutboundLegId = outbound.Legs[0].Id });
        var fare = Assert.Single(Assert.Single(selected.Response.Results).PriceOptions);
        Assert.Equal(155m, fare.TotalPrice.Amount);
        Assert.Equal("https://example.test/B", fare.BookingLinks[0].Url);
        Assert.Equal("https://www.skyscanner.nl/return?ticket_price=50", fare.BookingLinks[1].Url);
    }

    [Fact]
    public async Task OutboundList_KeepsBundledTripsEvenWithoutAOneWayQuote()
    {
        using var search = new Search
        {
            Outbound = new(),
            Bundles = Flights(Trip("O/I", Fare(175), Fare(190, "B")), Trip("O/I2", Fare(185, "B")))
        };
        var choice = Assert.Single((await search.StartAsync()).Response.Results);
        Assert.True(choice.IsBundleOnly);
        Assert.Single(choice.Legs);
        Assert.Equal(175m, choice.PriceOptions[0].TotalPrice.Amount);

        var filtered = await search.GetAsync(new() { Providers = "FlightApi:B" });
        var seller = Assert.Single(filtered.Response.Results);
        Assert.True(seller.IsBundleOnly);
        Assert.Equal(185m, Assert.Single(seller.PriceOptions).TotalPrice.Amount);

        var selected = await search.GetAsync(new()
        {
            OutboundLegId = choice.Legs[0].Id,
            OutboundPriceOptionId = choice.PriceOptions[0].Id
        });
        Assert.Equal(2, selected.Response.Results.Count);
        Assert.All(selected.Response.Results, result => Assert.True(result.IsRoundTrip));
        Assert.NotNull(selected.SelectedOutbound);
        Assert.True(selected.SelectedOutbound.IsBundleOnly);
        Assert.Equal(choice.Legs[0].Id, Assert.Single(selected.SelectedOutbound.Legs).Id);
        Assert.Empty(selected.SelectedOutbound.PriceOptions);
    }

    [Fact]
    public async Task OutboundList_MatchesSellersAndAirlinesWithCommasInTheirNames()
    {
        using var search = new Search();
        search.Outbound.Agents[0] = new() { Id = "A", Name = " 100% Travel, Inc. " };
        search.Outbound.Carriers[0] = new() { Id = 1, DisplayCode = "TA", Name = " Test Air, Ltd. " };
        await search.StartAsync();

        var filtered = await search.GetAsync(new()
        {
            Providers = "FlightApi:100%25 Travel%2C Inc.",
            Airlines = "KLM,Test Air%2C Ltd."
        });
        var flight = Assert.Single(filtered.Response.Results);
        Assert.Equal("FlightApi:100% Travel, Inc.", flight.PriceOptions[0].Provider);
        Assert.Equal("Test Air, Ltd.", flight.Legs[0].Segments[0].MarketingCarrierName);
    }

    [Fact]
    public async Task OutboundList_ShowsASellersBundleWhenAnotherSellerOffersTheSameDepartureOneWay()
    {
        using var search = new Search { Bundles = Flights(Trip("O/I", Fare(175, "B"))) };
        search.Bundles.Carriers[0] = new() { Id = 1, DisplayCode = "TA" };
        var initial = await search.StartAsync();
        Assert.False(Assert.Single(initial.Response.Results).IsBundleOnly);
        Assert.Contains(initial.Response.Filters.Providers, seller => seller.Value == "FlightApi:B");

        var filtered = await search.GetAsync(new() { Providers = "FlightApi:B", Airlines = "Test Air" });
        var choice = Assert.Single(filtered.Response.Results);
        Assert.True(choice.IsBundleOnly);
        Assert.Equal(175m, Assert.Single(choice.PriceOptions).TotalPrice.Amount);
        Assert.Contains(filtered.Response.Filters.Providers, seller => seller.Value == "FlightApi:A");

        var selected = await search.GetAsync(new()
        {
            OutboundLegId = choice.Legs[0].Id, OutboundPriceOptionId = choice.PriceOptions[0].Id
        });
        Assert.Equal(175m, Assert.Single(selected.Response.Results).PriceOptions[0].TotalPrice.Amount);
        Assert.Equal("Test Air", selected.SelectedOutbound!.Legs[0].Segments[0].MarketingCarrierName);
    }

    [Fact]
    public async Task MissingAirlineName_UsesTheCarrierCodeInsteadOfTheInternalId()
    {
        using var search = new Search();
        search.Outbound.Carriers[0] = new()
        {
            Id = 1, AdditionalData = new() { ["iata"] = JsonSerializer.SerializeToElement("ta") }
        };
        var session = await search.StartAsync(Request with { ReturnDates = [] });
        Assert.Equal("TA", Assert.Single(session.Response.Filters.Airlines).Value);
    }

    [Theory]
    [InlineData(true, "O/I", null)]
    [InlineData(false, "O/I", null)]
    [InlineData(true, "O/I2", null)]
    [InlineData(false, "O/I2", "ta")]
    public async Task ReturnAirlineFilter_KeepsBothFaresWhenOneQuoteOnlyHasTheCode(
        bool missingOnBundle, string bundle, string? name)
    {
        using var search = new Search { Bundles = Flights(Trip(bundle, Fare(125))) };
        var incomplete = missingOnBundle ? search.Bundles : search.Inbound;
        incomplete.Carriers[0] = new() { Id = 1, DisplayCode = "TA", Name = name };
        var departure = Assert.Single((await search.StartAsync()).Response.Results);
        var query = new SearchResultsQuery { OutboundLegId = departure.Legs[0].Id, Airlines = "Test Air" };
        var response = (await search.GetAsync(query)).Response;

        Assert.Equal("Test Air", Assert.Single(response.Filters.Airlines).Value);
        Assert.Equal([125m, 150m], response.Results.Select(result => result.PriceOptions[0].TotalPrice.Amount));
        // The traveler may have selected the code before the other quote arrived.
        var byCode = (await search.GetAsync(query with { Airlines = "TA" })).Response;
        Assert.Equal(2, byCode.Results.Count);
        Assert.Equal("TA", Assert.Single(byCode.Filters.Airlines).Value);
    }

    [Fact]
    public async Task IncompleteDuplicateRecords_KeepTheBundleOnTheSameDeparture()
    {
        using var search = new Search { Bundles = Flights(Trip("O/I", Fare(125))) };
        var bundle = search.Bundles;
        bundle.Agents[0] = new() { Id = "A", Name = "Travel Shop" };
        bundle.Agents.Insert(0, new() { Id = "A" });
        bundle.Carriers.Insert(0, new() { Id = 1, Name = "Test Air" });
        bundle.Places.Insert(0, new() { Id = 1, Name = "Dublin" });
        bundle.Segments.Insert(0, bundle.Segments[0] with { MarketingCarrierId = null, MarketingFlightNumber = null });

        var departure = Assert.Single((await search.StartAsync()).Response.Results);
        var selected = await search.GetAsync(new() { OutboundLegId = departure.Legs[0].Id });
        Assert.Equal([125m, 150m], selected.Response.Results.Select(result => result.PriceOptions[0].TotalPrice.Amount));
        Assert.Equal("FlightApi:Travel Shop", selected.Response.Results[0].PriceOptions[0].Provider);
    }

    [Fact]
    public async Task OutboundList_AnUnrelatedSellerDoesNotHideAQuoteWithoutCheckout()
    {
        using var search = new Search { Bundles = Flights(Trip("O/I", Fare(175, "B", linked: false))) };
        var session = await search.StartAsync();
        var seller = Assert.Single(session.Response.Filters.Providers, p => p.Value == "FlightApi:B");
        var filtered = await search.GetAsync(new() { Providers = seller.Value });
        var quote = Assert.Single(Assert.Single(filtered.Response.Results).PriceOptions);
        Assert.Equal(175m, quote.TotalPrice.Amount);
        Assert.Empty(quote.BookingLinks);
    }

    [Fact]
    public async Task ItineraryFaresWithoutItems_KeepTheSellerWhenSelectingABundle()
    {
        var oneWay = Fare(100, "B") with { Items = [], AgentIds = ["B"] };
        var bundle = Fare(175, "A") with { Items = [], AgentIds = ["A"] };
        using var search = new Search
        {
            Outbound = Flights(Trip("O", oneWay) with { DeepLink = "https://example.test/B" }),
            Bundles = Flights(Trip("O/I", bundle) with { DeepLink = "https://example.test/A" })
        };
        await search.StartAsync();
        var filtered = await search.GetAsync(new() { Providers = "FlightApi:A" });
        var choice = Assert.Single(filtered.Response.Results);
        Assert.True(choice.IsBundleOnly);

        var selected = await search.GetAsync(new()
        {
            OutboundLegId = choice.Legs[0].Id, OutboundPriceOptionId = choice.PriceOptions[0].Id
        });
        Assert.Equal("FlightApi:A", Assert.Single(selected.Response.Results).PriceOptions[0].Provider);
    }

    [Fact]
    public async Task BundleSelectedBeforeOneWayFaresArrive_UsesOnlyTheChosenSellersOutbound()
    {
        using var search = new Search
        {
            Outbound = Flights(Trip("O", Fare(90), Fare(100, "B"))),
            Bundles = Flights(Trip("O/I", Fare(175, "B")))
        };
        var session = await search.StartAsync();
        var bundle = Assert.Single(session.StagedResults!.RoundTripResults);
        var selected = await search.GetAsync(new()
        {
            OutboundLegId = bundle.Legs[0].Id, OutboundPriceOptionId = bundle.PriceOptions[0].Id
        });

        Assert.Equal([150m, 175m], selected.Response.Results.Select(result => result.PriceOptions[0].TotalPrice.Amount));
        Assert.Equal("https://example.test/B", selected.Response.Results[0].PriceOptions[0].BookingLinks[0].Url);
    }

    [Fact]
    public async Task SyntheticReturn_PairsTheChosenOutboundWithEveryBookableInboundSeller()
    {
        using var search = new Search
        {
            Outbound = Flights(Trip("O", Fare(100), Fare(120, "B"))),
            Inbound = Flights(Trip("I", Fare(50), Fare(60, "B")), Trip("I2", Fare(80, "B")))
        };
        var outbound = Assert.Single((await search.StartAsync()).Response.Results);
        var selected = await search.GetAsync(new()
        {
            OutboundLegId = outbound.Legs[0].Id,
            OutboundPriceOptionId = outbound.PriceOptions[1].Id,
            Providers = "FlightApi:Combined one-way (B + B)"
        });

        Assert.Equal([180m, 200m], selected.Response.Results.Select(result => Assert.Single(result.PriceOptions).TotalPrice.Amount));
        Assert.All(selected.Response.Results[0].PriceOptions[0].BookingLinks, link => Assert.Equal("https://example.test/B", link.Url));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutomaticStopFilterPrefersABookableDeparture(bool roundTrip)
    {
        var flights = Flights(Trip("O1", Fare(90, linked: false)), Trip("O2", Fare(120, "B")));
        flights.Places.Add(new() { Id = 3, Iata = "LHR" });
        flights.Legs[1] = flights.Legs[1] with { Duration = 240, Arrival = flights.Legs[1].Departure.AddHours(4) };
        var segment = flights.Segments[1];
        flights.Segments[1] = segment with { DestinationPlaceId = 3, Arrival = segment.Departure.AddMinutes(40), Duration = 40 };
        flights.Segments.Add(segment with
        {
            Id = "via", OriginPlaceId = 3, Departure = flights.Legs[1].Arrival.AddMinutes(-40),
            Arrival = flights.Legs[1].Arrival, Duration = 40
        });
        flights.Legs[1].SegmentIds.Add("via");
        using var search = new Search { Outbound = flights };
        await search.StartAsync(roundTrip ? Request : Request with { ReturnDates = [] });

        var direct = (await search.GetAsync(new() { Direct = true })).Response;
        Assert.Empty(Assert.Single(direct.Results).PriceOptions[0].BookingLinks);
        Assert.Equal(1, direct.Filters.Stops.Direct);
        Assert.Equal(1, direct.Filters.Stops.OneStop);
        Assert.Equal(1, direct.Filters.Stops.MinimumAvailableStops);

        var connecting = (await search.GetAsync(new() { OneStop = true })).Response;
        Assert.Single(Assert.Single(connecting.Results).PriceOptions[0].BookingLinks);

        var limited = await search.GetAsync(new() { OneStop = true, MaxDuration = 150 });
        Assert.Equal(0, limited.Response.Filters.Stops.MinimumAvailableStops);
        var fallback = await search.GetAsync(new() { Direct = true, MaxDuration = 150 });
        Assert.Equal(240, fallback.Response.Filters.DurationMinutes.Max);

        var onlyUnlinked = await search.GetAsync(new() { Providers = "FlightApi:A" });
        Assert.Equal(0, onlyUnlinked.Response.Filters.Stops.MinimumAvailableStops);
    }

    [Fact]
    public async Task AutomaticStopFilterKeepsTheBookableReturnFromTheOutboundPreview()
    {
        var bundles = Flights(Trip("O/I", Fare(175, linked: false)), Trip("O/I2", Fare(205)));
        var segment = bundles.Segments[2];
        bundles.Segments[2] = segment with { DestinationPlaceId = 3, Arrival = segment.Departure.AddMinutes(40), Duration = 40 };
        bundles.Segments.Add(segment with { Id = "via", OriginPlaceId = 3, Departure = segment.Arrival.AddMinutes(-40), Duration = 40 });
        bundles.Legs[2].SegmentIds.Add("via");
        using var search = new Search { Outbound = new(), Bundles = bundles };
        var choice = Assert.Single((await search.StartAsync()).Response.Results);
        Assert.Equal(205m, choice.PriceOptions[0].TotalPrice.Amount);

        var direct = await search.GetAsync(new() { OutboundLegId = choice.Legs[0].Id, Direct = true });
        Assert.Empty(Assert.Single(direct.Response.Results).PriceOptions[0].BookingLinks);
        Assert.Equal(1, direct.Response.Filters.Stops.MinimumAvailableStops);
    }

    [Fact]
    public async Task OutboundList_PrefersABookableBundleOverAnUnbookableOneWayQuote()
    {
        using var search = new Search
        {
            Outbound = Flights(Trip("O", Fare(90, linked: false))),
            Bundles = Flights(Trip("O/I", Fare(175)))
        };
        var choice = Assert.Single((await search.StartAsync()).Response.Results);
        Assert.True(choice.IsBundleOnly);
        Assert.Equal(175m, choice.PriceOptions[0].TotalPrice.Amount);

        var selected = await search.GetAsync(new() { OutboundLegId = choice.Legs[0].Id, OutboundPriceOptionId = "expired" });
        Assert.Null(selected.ErrorMessage);
        Assert.Equal(175m, Assert.Single(selected.Response.Results).PriceOptions[0].TotalPrice.Amount);
    }

    [Fact]
    public async Task ReusedProviderIds_PreserveDistinctPricesWithoutRepeatingIdenticalOffers()
    {
        var first = Fare(100);
        using var search = new Search { Outbound = Flights(Trip("O", first, first, Fare(120) with { Id = first.Id })) };
        var choice = Assert.Single((await search.StartAsync()).Response.Results);
        Assert.Equal(2, choice.PriceOptions.Count);
        Assert.NotEqual(choice.PriceOptions[0].Id, choice.PriceOptions[1].Id);
        var selected = await search.GetAsync(new()
        {
            OutboundLegId = choice.Legs[0].Id,
            OutboundPriceOptionId = choice.PriceOptions[1].Id
        });
        Assert.Equal(170m, Assert.Single(selected.Response.Results).PriceOptions[0].TotalPrice.Amount);
    }

    [Fact]
    public async Task ReusedItineraryIds_DoNotOverwriteDistinctFlightsWhenAppendingPages()
    {
        using var search = new Search
        {
            Outbound = Flights(Trip("O1", Fare(100)), Trip("O2", Fare(100)) with { Id = "O1" })
        };
        await search.StartAsync(Request with { ReturnDates = [] });
        var first = Assert.Single((await search.GetAsync(new() { PageSize = 1 })).Response.Results);
        var second = Assert.Single((await search.GetAsync(new() { PageSize = 1, Page = 2 })).Response.Results);
        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public async Task SyntheticReturn_PreservesTheChosenSellerAndDoesNotSubstituteAnExpiredOffer()
    {
        using var search = new Search { Outbound = Flights(Trip("O", Fare(100), Fare(120, "B"))) };
        await search.StartAsync();
        var filtered = await search.GetAsync(new() { Providers = "FlightApi:B" });
        var outbound = Assert.Single(filtered.Response.Results);
        var query = new SearchResultsQuery
        {
            OutboundLegId = outbound.Legs[0].Id,
            OutboundPriceOptionId = outbound.PriceOptions[0].Id
        };
        var selected = await search.GetAsync(query);
        var option = Assert.Single(Assert.Single(selected.Response.Results).PriceOptions);
        Assert.Equal(170m, option.TotalPrice.Amount);
        Assert.Equal("https://example.test/B", option.BookingLinks[0].Url);

        var noReturns = await search.GetAsync(query with { MaxDuration = 30 });
        Assert.Empty(noReturns.Response.Results);
        Assert.NotNull(noReturns.SelectedOutbound);
        var chosen = Assert.Single(noReturns.SelectedOutbound.PriceOptions);
        Assert.Equal(120m, chosen.TotalPrice.Amount);
        Assert.Equal("https://example.test/B", Assert.Single(chosen.BookingLinks).Url);

        var expired = await search.GetAsync(query with { OutboundPriceOptionId = "expired" });
        Assert.Empty(expired.Response.Results);
        Assert.Null(expired.SelectedOutbound);
        Assert.NotNull(expired.ErrorMessage);
    }

    [Theory]
    [InlineData("best", 151)]
    [InlineData("fastest", 151)]
    [InlineData("cheapest", 150)]
    public async Task ReturnRanking_OrdersAllAvailableReturnsBeforePaging(string ranking, decimal price)
    {
        using var search = new Search { Inbound = Flights(Trip("I1", Fare(50)), Trip("I2", Fare(51))) };
        search.Inbound.Legs[0] = search.Inbound.Legs[0] with { Duration = 600 };
        var outbound = Assert.Single((await search.StartAsync()).Response.Results);
        var session = await search.GetAsync(new()
        {
            OutboundLegId = outbound.Legs[0].Id, PageSize = 1, Ranking = ranking
        });
        Assert.Equal(2, session.Response.Pagination.TotalResults);
        Assert.Equal(price, Assert.Single(session.Response.Results).PriceOptions[0].TotalPrice.Amount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnknownReturnDuration_DoesNotWinOnTimeOrMatchADurationLimit(bool bundled)
    {
        var partial = bundled ? Flights(Trip("O/I1", Fare(150))) : Flights(Trip("I1", Fare(50)));
        partial.Legs[^1] = partial.Legs[^1] with { Duration = 0 };
        partial.Segments[^1] = partial.Segments[^1] with { Duration = 0 };
        using var search = new Search
        {
            Inbound = bundled ? Flights(Trip("I2", Fare(51))) : partial,
            Bundles = bundled ? partial : Flights(Trip("O/I2", Fare(151)))
        };
        var outbound = Assert.Single((await search.StartAsync()).Response.Results);
        var query = new SearchResultsQuery { OutboundLegId = outbound.Legs[0].Id, PageSize = 1 };

        var fastest = (await search.GetAsync(query with { Ranking = "fastest" })).Response;
        Assert.Equal(2, fastest.Pagination.TotalResults);
        Assert.Equal(120, Assert.Single(fastest.Results).Legs[1].DurationMinutes);
        Assert.Equal(120, fastest.Filters.DurationMinutes.Min);
        Assert.Equal(120, Assert.Single((await search.GetAsync(query with { Ranking = "best" })).Response.Results).Legs[1].DurationMinutes);
        Assert.Empty((await search.GetAsync(query with { MaxDuration = 60 })).Response.Results);

        var cheapest = Assert.Single((await search.GetAsync(query with { Ranking = "cheapest" })).Response.Results);
        Assert.Equal(150m, cheapest.PriceOptions[0].TotalPrice.Amount);
        Assert.Equal(0, cheapest.TotalDurationMinutes);
    }

    [Fact]
    public async Task SellerFilter_ReordersFlightsByVisiblePriceBeforePaging()
    {
        using var search = new Search
        {
            Outbound = Flights(Trip("O1", Fare(10), Fare(300, "B")), Trip("O2", Fare(100, "B")))
        };
        await search.StartAsync();
        var filter = new SearchResultsQuery { Providers = "FlightApi:B", PageSize = 1 };
        var first = Assert.Single((await search.GetAsync(filter)).Response.Results);
        var second = Assert.Single((await search.GetAsync(filter with { Page = 2 })).Response.Results);
        Assert.Equal(100m, first.PriceOptions.Single().TotalPrice.Amount);
        Assert.Equal(300m, second.PriceOptions.Single().TotalPrice.Amount);
    }

    [Fact]
    public async Task RetentionCap_PreservesDistinctFlightsAndLaterCheapFares()
    {
        var sellers = Enumerable.Range(1, 2000).Select(n => Fare(n + 50)).ToArray();
        using var search = new Search
        {
            Outbound = Flights(Trip("O1", sellers), Trip("O2", Fare(10)), Trip("O3", Fare(3000)))
        };
        var session = await search.StartAsync(Request with { ReturnDates = [] });
        Assert.Equal(3, session.Response.Results.Count);
        Assert.Equal(10m, session.Response.Results[0].PriceOptions[0].TotalPrice.Amount);
        Assert.Equal(2000, session.Response.Metadata.ProviderResultCount);
        Assert.True(session.IsTruncated);
    }

    [Fact]
    public async Task InvalidProviderRows_DoNotBecomeDirectFlightsOrZeroPricedOffers()
    {
        using var search = new Search
        {
            Outbound = Flights(Trip("O", Fare(100)), Trip("O2", new FlightApiPricingOption { Price = new() }), Trip("O3", Fare(90))),
            Bundles = Flights(Trip("O/I", Fare(175)))
        };
        search.Outbound.Segments.RemoveAll(s => s.Id == "O3");
        search.Bundles.Legs.RemoveAll(l => l.Id == "I");
        var session = await search.StartAsync();
        Assert.Single(session.Response.Results);
        Assert.Empty(session.StagedResults!.RoundTripResults);
    }

    [Theory]
    [InlineData("104%2C95", 10495)]
    [InlineData("104.95", 10495)]
    [InlineData("1%2C104.95", 110495)]
    [InlineData("1.104%2C95", 110495)]
    public async Task BookingLinkPrice_PreservesFractionalAmounts(string price, int cents)
    {
        var fare = new FlightApiPricingOption
        {
            Items = [new() { Url = $"https://example.test/book?ticket_price={price}" }]
        };
        using var search = new Search { Outbound = Flights(Trip("O", fare)) };
        var session = await search.StartAsync(Request with { ReturnDates = [] });
        Assert.Equal(cents / 100m, Assert.Single(session.Response.Results).PriceOptions[0].TotalPrice.Amount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, "#checkout")]
    [InlineData(true, "", "//example.test/out?ticket_price=100")]
    public async Task SplitFare_DoesNotUseAnOutboundCheckoutForTheWholeTrip(
        bool hasTotal, string fragment = "", string outboundLink = "https://example.test/out?ticket_price=100")
    {
        var split = new FlightApiPricingOption
        {
            Price = hasTotal ? new() { Amount = 175 } : null,
            Items =
            [
                new() { SegmentIds = ["O"], Url = outboundLink },
                new() { SegmentIds = ["I"], Url = "https://example.test/in?ticket_price=75" }
            ]
        };
        using var search = new Search
        {
            Bundles = Flights(Trip("O/I", split) with { DeepLink = "https://example.test/out?ticket_price=100" + fragment })
        };

        var session = await search.StartAsync();
        Assert.Empty(session.StagedResults!.RoundTripResults);
    }

    [Theory]
    [InlineData(17500)]
    [InlineData(18999)]
    public async Task SharedCheckout_OnlyLinksTheMatchingPrice(int otherCents)
    {
        var fares = await BundleFaresAsync("//example.test/whole?ticket_price=190",
            Fare(otherCents / 100m, "A", linked: false), Fare(190, "B", linked: false));
        Assert.Empty(fares.Single(fare => fare.Provider == "FlightApi:A").BookingLinks);
        Assert.Equal("https://example.test/whole?ticket_price=190", Assert.Single(fares[0].BookingLinks).Url);
        Assert.Equal(190m, fares[0].TotalPrice.Amount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SharedCheckout_DoesNotSupplyAnUnpricedSellerWithAnotherSellersFare(bool grouped)
    {
        var first = Fare(175, "A", linked: false);
        var other = Fare(190, "B") with { Price = null };
        FlightApiPricingOption[] sellers = grouped
            ? [new() { Items = [first.Items[0] with { Price = first.Price }, other.Items[0]] }]
            : [first, other];
        var fare = Assert.Single(await BundleFaresAsync("/whole?ticket_price=175", sellers));
        Assert.Equal("FlightApi:A", fare.Provider);
        Assert.Single(fare.BookingLinks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SharedCheckout_WithNoIndividualPricesKeepsOneUnattributedFare(bool grouped)
    {
        FlightApiPricingOption[] sellers = grouped
            ? [new() { Items = [new() { AgentId = "A" }, new() { AgentId = "B" }] }]
            : [new() { AgentIds = ["A"] }, new() { AgentIds = ["B"] }];
        var fare = Assert.Single(await BundleFaresAsync("/whole?ticket_price=175", sellers));
        Assert.Equal("FlightApi", fare.Provider);
        Assert.Equal(175m, fare.TotalPrice.Amount);
        Assert.Equal("https://www.skyscanner.nl/whole?ticket_price=175", Assert.Single(fare.BookingLinks).Url);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(17499)]
    [InlineData(17501)]
    public async Task SplitFare_KeepsTheWholeTripCheckoutWhenAnotherSellerHasItsOwnPrice(int? totalCents)
    {
        var split = new FlightApiPricingOption
        {
            Price = totalCents.HasValue ? new() { Amount = totalCents.Value / 100m } : null,
            Items =
            [
                new() { SegmentIds = ["O"], Url = "/out?ticket_price=100" },
                new() { SegmentIds = ["I"], Url = "/in?ticket_price=75" }
            ]
        };
        var fares = await BundleFaresAsync("/whole?ticket_price=175", split, Fare(199, "B"));
        Assert.Equal([175m, 199m], fares.Select(fare => fare.TotalPrice.Amount));
        Assert.Equal("FlightApi", fares[0].Provider);
        Assert.Equal("https://www.skyscanner.nl/whole?ticket_price=175", Assert.Single(fares[0].BookingLinks).Url);
        Assert.Equal("https://example.test/B", Assert.Single(fares[1].BookingLinks).Url);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompleteSellerLinks_KeepTheirOwnPricesWhenAnOptionHasASharedTotal(bool firstCoversTrip)
    {
        var option = new FlightApiPricingOption
        {
            Price = new() { Amount = 175 },
            Items =
            [
                new() { AgentId = "A", SegmentIds = firstCoversTrip ? ["O", "I"] : ["O"], Url = "/a?ticket_price=175" },
                new() { AgentId = "B", SegmentIds = ["O", "I"], Url = "/b?ticket_price=199" }
            ]
        };
        var fares = await BundleFaresAsync(null, option);
        Assert.Equal(firstCoversTrip ? [175m, 199m] : [199m], fares.Select(fare => fare.TotalPrice.Amount));
    }

    [Fact]
    public async Task UnidentifiedFare_DoesNotInheritTheFirstOfSeveralSellers()
    {
        var option = new FlightApiPricingOption
        {
            AgentIds = ["A", "B"],
            Items = [new() { AgentId = "A", Url = "/a?ticket_price=195" }, new() { Url = "/other?ticket_price=180" }]
        };
        using var search = new Search { Outbound = Flights(Trip("O", option)) };
        var session = await search.StartAsync(Request with { ReturnDates = [] });
        var fares = Assert.Single(session.Response.Results).PriceOptions;
        Assert.Equal(["FlightApi", "FlightApi:A"], fares.Select(fare => fare.Provider));
    }

    [Fact]
    public async Task SellerCheckout_DoesNotSupplyAnotherSellersPriceOrLink()
    {
        const string checkout = "https://example.test/A?ticket_price=195";
        var seller = new FlightApiPricingOption { Items = [new() { AgentId = "A", Url = checkout }] };
        var fares = await BundleFaresAsync(checkout, seller, Fare(160, "B", linked: false), Fare(180, "B") with { Price = null });
        var first = Assert.Single(fares, fare => fare.Provider == "FlightApi:A");
        Assert.Equal(195m, first.TotalPrice.Amount);
        Assert.Equal(checkout, Assert.Single(first.BookingLinks).Url);
        var second = Assert.Single(fares, fare => fare.Provider == "FlightApi:B");
        Assert.Equal(160m, second.TotalPrice.Amount);
        Assert.Empty(second.BookingLinks);
    }

    [Fact]
    public async Task SellerCheckout_StillIdentifiesSplitTicketPricesWithoutSegmentIds()
    {
        const string checkout = "https://example.test/whole?ticket_price=175";
        var complete = new FlightApiPricingOption
        {
            Items = [new() { AgentId = "A", SegmentIds = ["O", "I"], Url = checkout }]
        };
        var split = new FlightApiPricingOption
        {
            Items = [new() { Url = "/out?ticket_price=100" }, new() { Url = "/in?ticket_price=75" }]
        };
        var fare = Assert.Single(await BundleFaresAsync(checkout, complete, split));
        Assert.Equal(175m, fare.TotalPrice.Amount);
        Assert.Equal(checkout, Assert.Single(fare.BookingLinks).Url);
    }

    [Fact]
    public async Task SplitFare_AnOutboundCheckoutCannotBeUsedByAnotherSeller()
    {
        var partial = new FlightApiPricingOption
        {
            Items = [new() { SegmentIds = ["O"], Url = "/out?ticket_price=100" }]
        };
        var fares = await BundleFaresAsync(partial.Items[0].Url, partial, Fare(190, "B", linked: false), Fare(199, "A"));
        Assert.Empty(fares.Single(fare => fare.Provider == "FlightApi:B").BookingLinks);
        Assert.Equal("https://example.test/A", Assert.Single(fares.Single(fare => fare.Provider == "FlightApi:A").BookingLinks).Url);
    }

    [Theory]
    [InlineData(17499)]
    [InlineData(17501)]
    [InlineData(null)]
    public async Task SplitTicketWithoutSegmentIds_UsesOnlyTheWholeTripPrice(int? totalCents)
    {
        const string checkout = "https://example.test/complete?ticket_price=175";
        var split = new FlightApiPricingOption
        {
            Price = totalCents.HasValue ? new() { Amount = totalCents.Value / 100m } : null,
            Items =
            [
                new() { AgentId = "A", Price = new() { Amount = 100 }, Url = "/out" },
                new() { AgentId = "B", Url = "/in?ticket_price=75" }
            ]
        };
        var fare = Assert.Single(await BundleFaresAsync(checkout, split));
        Assert.Equal(split.Price?.Amount ?? 175m, fare.TotalPrice.Amount);
        Assert.Equal(checkout, Assert.Single(fare.BookingLinks).Url);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SyntheticReturn_MustDepartAfterOutboundArrival(bool missingLegTimes)
    {
        using var search = new Search();
        var outbound = search.Outbound.Legs[0];
        if (missingLegTimes)
        {
            search.Outbound.Legs[0] = outbound with { Departure = default, Arrival = default };
        }
        search.Inbound.Legs[0] = search.Inbound.Legs[0] with { Departure = outbound.Arrival };
        var session = await search.StartAsync(Request with { ReturnDates = [Departure] });
        var leg = Assert.Single(session.Response.Results).Legs[0];
        Assert.Equal(outbound.Departure, leg.DepartureLocalTime);
        Assert.Equal(outbound.Arrival, leg.ArrivalLocalTime);
        var selected = await search.GetAsync(new() { OutboundLegId = leg.Id });
        Assert.Empty(selected.Response.Results);
    }

    [Theory]
    [InlineData(" 833 ")]
    [InlineData("0833")]
    public async Task AlternativeCarrierCodeAndFlightNumberFormatting_KeepFaresOnTheSameDeparture(string number)
    {
        using var search = new Search { Bundles = Flights(Trip("O/I", Fare(175))) };
        search.Outbound.Carriers[0] = new()
        {
            Id = 1, Name = "Test Air", AdditionalData = new() { ["iata"] = JsonSerializer.SerializeToElement("ta") }
        };
        search.Outbound.Places[0] = search.Outbound.Places[0] with { Iata = "dub" };
        search.Outbound.Segments[0] = search.Outbound.Segments[0] with { MarketingFlightNumber = number };
        search.Bundles.Segments[0] = search.Bundles.Segments[0] with { MarketingFlightNumber = "833" };

        var session = await search.StartAsync();
        var leg = Assert.Single(session.Response.Results).Legs[0];
        Assert.Equal("TA", leg.Segments[0].MarketingCarrierCode);
        Assert.Equal(number.Trim(), leg.Segments[0].FlightNumber);
        var selected = await search.GetAsync(new() { OutboundLegId = leg.Id });
        Assert.Equal(2, selected.Response.Results.Count);
    }

    [Fact]
    public async Task MissingDirectFlightDuration_UsesSegmentDurationForDisplayAndFiltering()
    {
        using var search = new Search();
        search.Outbound.Legs[0] = search.Outbound.Legs[0] with { Duration = 0 };

        var session = await search.StartAsync(Request with { ReturnDates = [] });
        var flight = Assert.Single(session.Response.Results);
        Assert.Equal(120, flight.Legs[0].DurationMinutes);
        Assert.Equal(120, flight.TotalDurationMinutes);
        Assert.Empty((await search.GetAsync(new() { MaxDuration = 15 })).Response.Results);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingDurations_UseTheSameFlightsFromTheOtherLookup(bool missingOnBundle)
    {
        using var search = new Search { Bundles = Flights(Trip("O/I", Fare(175))) };
        var incomplete = missingOnBundle ? new[] { search.Bundles } : [search.Outbound, search.Inbound];
        foreach (var response in incomplete)
        {
            for (var i = 0; i < response.Legs.Count; i++)
            {
                response.Legs[i] = response.Legs[i] with { Duration = 0 };
                response.Segments[i] = response.Segments[i] with { Duration = 0 };
            }
        }

        var outbound = Assert.Single((await search.StartAsync()).Response.Results);
        Assert.Equal(120, outbound.TotalDurationMinutes);
        var query = new SearchResultsQuery { OutboundLegId = outbound.Legs[0].Id };
        var returns = (await search.GetAsync(query)).Response.Results;
        Assert.Equal(2, returns.Count);
        Assert.All(returns, result => Assert.Equal(240, result.TotalDurationMinutes));
        Assert.Empty((await search.GetAsync(query with { MaxDuration = 60 })).Response.Results);
    }

    [Fact]
    public async Task MissingDuration_PrefersTheOtherQuotesElapsedTimeAcrossAClockChange()
    {
        using var search = new Search { Bundles = Flights(Trip("O/I", Fare(175))) };
        var date = new DateTime(2028, 10, 29);
        foreach (var response in new[] { search.Inbound, search.Bundles })
        {
            // The clocks go back at BHX. The layover lasts 150 minutes even though the clocks show 90.
            response.Places.Add(new() { Id = 3, Iata = "BHX" });
            response.Legs[^1] = response.Legs[^1] with
            {
                Departure = date.AddMinutes(30), Arrival = date.AddHours(3), SegmentIds = ["I", "via"],
                Duration = response == search.Bundles ? 270 : 0
            };
            var first = response.Segments[^1];
            response.Segments[^1] = first with
            {
                DestinationPlaceId = 3, Departure = date.AddMinutes(30), Arrival = date.AddMinutes(30), Duration = 60
            };
            response.Segments.Add(first with
            {
                Id = "via", OriginPlaceId = 3, Departure = date.AddHours(2), Arrival = date.AddHours(3), Duration = 60
            });
        }

        var outbound = Assert.Single((await search.StartAsync(Request with { ReturnDates = [DateOnly.FromDateTime(date)] })).Response.Results);
        var query = new SearchResultsQuery { OutboundLegId = outbound.Legs[0].Id };
        var returns = (await search.GetAsync(query)).Response.Results;
        Assert.Equal(2, returns.Count);
        Assert.All(returns, result => Assert.Equal(270, result.Legs[1].DurationMinutes));
        Assert.Empty((await search.GetAsync(query with { MaxDuration = 240 })).Response.Results);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingDuration_UsesTheCompleteDuplicateLegOrSegment(bool duplicateLeg)
    {
        using var search = new Search();
        var flight = search.Outbound;
        if (duplicateLeg) flight.Legs.Add(flight.Legs[0]);
        else flight.Segments.Add(flight.Segments[0]);
        flight.Legs[0] = flight.Legs[0] with { Duration = 0 };
        flight.Segments[0] = flight.Segments[0] with { Duration = 0 };

        await search.StartAsync(Request with { ReturnDates = [] });
        var filtered = await search.GetAsync(new() { MaxDuration = 130 });
        Assert.Equal(120, Assert.Single(filtered.Response.Results).TotalDurationMinutes);
    }

    [Fact]
    public async Task MissingConnectingFlightDuration_IncludesTheLayoverAndAccountsForDifferentLocalTimes()
    {
        using var search = new Search();
        var flight = search.Outbound;
        var first = flight.Segments[0];
        var start = first.Departure;
        flight.Places.Add(new() { Id = 3, Iata = "LHR" });
        flight.Legs[0] = flight.Legs[0] with { Duration = 0, Arrival = start.AddHours(5), SegmentIds = ["O", "via"] };
        flight.Segments[0] = first with { DestinationPlaceId = 3, Arrival = start.AddHours(1), Duration = 60 };
        flight.Segments.Add(first with
        {
            Id = "via", OriginPlaceId = 3, Departure = start.AddHours(3), Arrival = start.AddHours(5), Duration = 60
        });

        var session = await search.StartAsync(Request with { ReturnDates = [] });
        var result = Assert.Single(session.Response.Results);
        Assert.Equal(240, result.TotalDurationMinutes);
        Assert.Equal(240, session.Response.Filters.DurationMinutes.Max);
        Assert.Empty((await search.GetAsync(new() { MaxDuration = 210 })).Response.Results);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(3, 3)]
    [InlineData(4, 5)]
    public async Task MissingAirportCodes_UseTheSharedEndpointsOfTheLegAndItsSegments(int originId, int destinationId)
    {
        using var search = new Search { Bundles = Flights(Trip("O/I", Fare(175))) };
        search.Outbound.Places.Add(new() { Id = 4, Name = "Dublin" });
        search.Outbound.Places.Add(new() { Id = 5, Name = "Amsterdam" });
        search.Outbound.Legs[0] = search.Outbound.Legs[0] with { OriginPlaceId = originId };
        search.Outbound.Segments[0] = search.Outbound.Segments[0] with { DestinationPlaceId = destinationId };

        var session = await search.StartAsync();
        var leg = Assert.Single(session.Response.Results).Legs[0];
        Assert.Equal("DUB", leg.OriginAirport);
        Assert.Equal("AMS", Assert.Single(leg.Segments).DestinationAirport);
        var selected = await search.GetAsync(new() { OutboundLegId = leg.Id });
        Assert.Equal(2, selected.Response.Results.Count);
    }

    [Fact]
    public async Task MissingSegmentTimes_KeepSeparateAndBundledFaresOnTheSameDeparture()
    {
        using var search = new Search { Bundles = Flights(Trip("O/I", Fare(175))) };
        search.Outbound.Segments[0] = search.Outbound.Segments[0] with { Departure = default, Arrival = default };

        var session = await search.StartAsync();
        var leg = Assert.Single(session.Response.Results).Legs[0];
        var segment = Assert.Single(leg.Segments);
        Assert.Equal(leg.DepartureLocalTime, segment.DepartureLocalTime);
        Assert.Equal(leg.ArrivalLocalTime, segment.ArrivalLocalTime);
        var selected = await search.GetAsync(new() { OutboundLegId = leg.Id });
        Assert.Equal(2, selected.Response.Results.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IncompleteDuplicateSchedule_DoesNotHideAValidFare(bool completeLeg)
    {
        using var search = new Search();
        var flight = search.Outbound;
        var leg = flight.Legs[0];
        var segment = flight.Segments[0];
        flight.Legs.Insert(0, leg with { SegmentIds = ["missing"] });
        if (completeLeg)
        {
            flight.Legs.Insert(0, leg with { Arrival = default });
            flight.Segments[0] = segment with { Arrival = default };
        }
        else
        {
            flight.Segments.Insert(0, segment with { Arrival = default });
            flight.Legs[^1] = leg with { Arrival = default };
        }

        var session = await search.StartAsync(Request with { ReturnDates = [] });
        var result = Assert.Single(session.Response.Results);
        Assert.Equal(100m, Assert.Single(result.PriceOptions).TotalPrice.Amount);
        Assert.Equal(leg.Arrival, Assert.Single(result.Legs).ArrivalLocalTime);
        Assert.Single(result.Legs[0].Segments);
    }

    [Fact]
    public async Task MissingArrivalOnBothLegAndSegment_ExcludesTheFlight()
    {
        using var search = new Search();
        search.Outbound.Legs[0] = search.Outbound.Legs[0] with { Arrival = default };
        search.Outbound.Segments[0] = search.Outbound.Segments[0] with { Arrival = default };
        var session = await search.StartAsync();
        Assert.Empty(session.Response.Results);
    }

    [Fact]
    public async Task Search_UsesConfiguredCurrencyForFaresAndBothBookingLinks()
    {
        using var search = new Search("USD");
        var session = await search.StartAsync();
        var selected = await search.GetAsync(new() { OutboundLegId = session.Response.Results.Single().Legs[0].Id });
        var option = Assert.Single(selected.Response.Results).PriceOptions.Single();
        Assert.Equal("USD", option.TotalPrice.Currency);
        Assert.All(option.BookingLinks, link => Assert.Equal("USD", link.Price?.Currency));
    }

    [Fact]
    public async Task Search_PrunesUnusableDatesBeforeCheckingTheCallLimit()
    {
        using var search = new Search();
        var session = await search.StartAsync(Request with
        {
            DepartureDates = [Departure, Departure.AddDays(3)],
            ReturnDates = [Departure.AddDays(-1), Departure.AddDays(1)]
        }, limit: 3);
        Assert.Equal(3, session.TotalCombinations);
        Assert.Equal(3, session.CompletedCombinations);
    }

    [Theory]
    [InlineData(" ", "economy")]
    [InlineData("AB1", "economy")]
    [InlineData("DUB", "invalid")]
    public async Task Search_RejectsInvalidAirportAndCabin(string origin, string cabin)
    {
        using var search = new Search();
        await Assert.ThrowsAsync<ArgumentException>(() => search.StartAsync(Request with { OriginAirports = [origin], CabinClass = cabin }));
    }

    private static async Task<List<SearchResultPriceOption>> BundleFaresAsync(
        string? checkout, params FlightApiPricingOption[] sellers)
    {
        var trip = Trip("O/I", sellers) with { DeepLink = checkout };
        using var search = new Search { Bundles = Flights(trip) };
        var session = await search.StartAsync();
        return Assert.Single(session.StagedResults!.RoundTripResults).PriceOptions;
    }

    private static FlightApiPricingOption Fare(decimal amount, string agent = "A", bool linked = true) => new()
    {
        Id = $"{agent}-{amount}",
        Price = new() { Amount = amount },
        Items = [new() { AgentId = agent, Url = linked ? $"https://example.test/{agent}" : null }]
    };

    private static FlightApiItinerary Trip(string legs, params FlightApiPricingOption[] fares) =>
        new() { Id = legs, LegIds = legs.Split('/').ToList(), PricingOptions = fares.ToList() };

    private static FlightApiOneWayResponse Flights(params FlightApiItinerary[] trips)
    {
        var response = new FlightApiOneWayResponse
        {
            Itineraries = trips.ToList(),
            Places = [new() { Id = 1, Iata = "DUB" }, new() { Id = 2, Iata = "AMS" }],
            Carriers = [new() { Id = 1, DisplayCode = "TA", Name = "Test Air" }],
            Agents = [new() { Id = "A", Name = "A" }, new() { Id = "B", Name = "B" }]
        };
        foreach (var id in trips.SelectMany(trip => trip.LegIds).Distinct())
        {
            var outbound = id.StartsWith('O');
            var start = Departure.AddDays(outbound ? 0 : 1).ToDateTime(new TimeOnly(9, 0));
            var leg = new FlightApiLeg
            {
                Id = id, OriginPlaceId = outbound ? 1 : 2, DestinationPlaceId = outbound ? 2 : 1,
                Departure = start, Arrival = start.AddHours(2), Duration = 120, SegmentIds = [id]
            };
            response.Legs.Add(leg);
            response.Segments.Add(new()
            {
                Id = id, OriginPlaceId = leg.OriginPlaceId, DestinationPlaceId = leg.DestinationPlaceId,
                Departure = start, Arrival = leg.Arrival, Duration = leg.Duration, MarketingFlightNumber = id, MarketingCarrierId = 1
            });
        }
        return response;
    }

    private sealed class Search : IFlightSearchProvider, ISearchSessionStore, IDisposable
    {
        public FlightApiOneWayResponse Outbound { get; init; } = Flights(Trip("O", Fare(100)));
        public FlightApiOneWayResponse Inbound { get; init; } = Flights(Trip("I", Fare(50)));
        public FlightApiOneWayResponse Bundles { get; init; } = new();
        private readonly TaskCompletionSource<SearchSessionResponse> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ServiceProvider _services;
        private readonly SearchService _service;

        public Search(string currency = "EUR")
        {
            _services = new ServiceCollection().AddSingleton<IFlightSearchProvider>(this).BuildServiceProvider();
            _service = new SearchService(_services.GetRequiredService<IServiceScopeFactory>(), this,
                NullLogger<SearchService>.Instance, flightApiOptions: Options.Create(new FlightApiOptions { Currency = currency }));
        }

        public async Task<SearchSessionResponse> StartAsync(SearchRequest? request = null, int limit = 100)
        {
            await _service.StartSearchAsync(request ?? Request, new SearchLimit(limit, null), CancellationToken.None);
            return await _done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }

        public async Task<SearchSessionResponse> GetAsync(SearchResultsQuery query) =>
            (await _service.GetSearchAsync((await _done.Task).SearchId, query, CancellationToken.None))!;

        public Task<FlightApiOneWayResponse> SearchOneWayAsync(ProviderSearchRequest request, CancellationToken token) =>
            Task.FromResult(request.OriginAirport == "DUB" ? Outbound : Inbound);

        public Task<FlightApiOneWayResponse> SearchRoundTripAsync(ProviderRoundTripSearchRequest request, CancellationToken token) =>
            Task.FromResult(Bundles);

        public async Task<SearchSessionResponse?> GetAsync(string searchId, CancellationToken token) =>
            await _done.Task;

        public Task SetAsync(SearchSessionResponse session, CancellationToken token)
        {
            if (session.Status != "running") _done.TrySetResult(session);
            return Task.CompletedTask;
        }

        public void Dispose() => _services.Dispose();
    }
}
