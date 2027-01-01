import { afterEach, describe, expect, it, vi } from 'vitest'

const fetchMock = vi.fn()
vi.stubGlobal('fetch', fetchMock)

afterEach(() => {
  fetchMock.mockReset()
})

describe('flight search api', () => {
  it('uses exact airport codes when restoring a saved search', async () => {
    fetchMock.mockResolvedValueOnce({ ok: true, json: async () => ({ airports: [] }) })
    const { fetchAirportSuggestions } = await import('../../../src/features/flight-search/api')
    const { signal } = new AbortController()
    await fetchAirportSuggestions('DUB', signal, true)
    expect(fetchMock).toHaveBeenCalledWith('/api/v1/airports?query=DUB&exact=true', { signal })
  })

  it('normalizes airport suggestions and missing search fields', async () => {
    fetchMock
      .mockResolvedValueOnce({
        ok: true,
        json: async () => ({
          airports: [
            { code: 'DUB', displayLabel: 'Dublin Airport' },
          ],
        }),
      })
      .mockResolvedValueOnce({
        ok: true,
        json: async () => ({
          searchId: 'search-1',
          status: 'completed',
          totalCombinations: 2,
          completedCombinations: 2,
          failedCombinations: 1,
          failedOutboundCombinations: 0,
          failedReturnCombinations: 0,
          failedRoundTripCombinations: 1,
          isTruncated: true,
          response: {
            results: [
              {
                id: 'result-1',
                isBundleOnly: true,
                legs: [
                  {
                    id: 'leg-1',
                    originAirport: 'AMS',
                    destinationAirport: 'DUB',
                    departureLocalTime: '2026-05-15T08:00:00',
                    arrivalLocalTime: '2026-05-15T09:30:00',
                    durationMinutes: 90,
                    segments: [
                      {
                        marketingCarrierName: null,
                        marketingCarrierCode: null,
                        flightNumber: null,
                        originAirport: null,
                        destinationAirport: null,
                        departureLocalTime: null,
                        arrivalLocalTime: null,
                        durationMinutes: null,
                      },
                    ],
                  },
                ],
                totalDurationMinutes: 90,
                priceOptions: [
                  {
                    id: 'price-1',
                    provider: 'FlightApi:KLM',
                    totalPrice: { amount: 123.45, currency: 'EUR' },
                    bookingLinks: [{ label: 'View fare', url: 'https://example.com/fare', price: { amount: 123.45, currency: 'EUR' } }],
                  },
                ],
              },
            ],
            filters: {
              providers: [{ value: 'FlightApi:KLM', count: 1 }],
              airlines: [{ value: 'KLM', count: 1 }],
              departureAirports: [{ value: 'AMS', count: 1 }],
              arrivalAirports: [{ value: 'DUB', count: 1 }],
              durationMinutes: { min: 90, max: 90 },
              departureTimeMinutes: { min: 480, max: 480 },
              arrivalTimeMinutes: { min: 570, max: 570 },
              returnDepartureTimeMinutes: { min: 0, max: 0 },
              returnArrivalTimeMinutes: { min: 0, max: 0 },
              stops: { direct: 1, oneStop: 0, twoPlusStop: 0, minimumAvailableStops: 0 },
            },
            pagination: {
              page: 1,
              pageSize: 100,
              totalResults: 1,
              totalPages: 1,
            },
          },
        }),
      })

    const { fetchAirportSuggestions, searchFlightsRequest } = await import('../../../src/features/flight-search/api')

    const airports = await fetchAirportSuggestions('dub')
    const session = await searchFlightsRequest({
      originAirports: ['AMS'],
      destinationAirports: ['DUB'],
      departureDates: ['2026-05-15'],
      returnDates: [],
      adults: 1,
      cabinClass: 'economy',
    })

    expect(airports).toEqual([
      { code: 'DUB', name: null, displayLabel: 'Dublin Airport' },
    ])
    expect(fetchMock.mock.calls[0][0]).toBe('/api/v1/airports?query=dub')
    expect(session).toMatchObject({
      failedCombinations: 1,
      failedOutboundCombinations: 0,
      failedReturnCombinations: 0,
      failedRoundTripCombinations: 1,
      isTruncated: true,
    })
    expect(session.response.results[0].isBundleOnly).toBe(true)
    expect(session.response.results[0].legs[0].segments[0]).toEqual({
      marketingCarrierName: 'Unknown airline',
      marketingCarrierCode: '',
      flightNumber: '',
      originAirport: '',
      destinationAirport: '',
      departureLocalTime: '',
      arrivalLocalTime: '',
      durationMinutes: 0,
    })
    expect(session.response.results[0].priceOptions[0].bookingLinks).toEqual([
      { label: 'View fare', url: 'https://example.com/fare', price: { amount: 123.45, currency: 'EUR' } },
    ])
    expect(session.response.filters.providers).toEqual([{ value: 'FlightApi:KLM', count: 1 }])
    expect(session.response.filters.stops.minimumAvailableStops).toBe(0)
    expect(session.response.pagination.totalResults).toBe(1)
    expect(fetchMock).toHaveBeenLastCalledWith(
      expect.stringContaining('/api/v1/search'),
      expect.objectContaining({ credentials: 'include' }),
    )
  })

  it('throws the backend message for non-ok responses', async () => {
    fetchMock.mockResolvedValue({
      ok: false,
      status: 400,
      headers: {
        get: () => null,
      },
      text: async () => 'Bad request from backend',
    })

    const { getSearchSession } = await import('../../../src/features/flight-search/api')

    await expect(getSearchSession('search-1', { direct: true, providers: ['FlightApi:KLM'] })).rejects.toThrow('Bad request from backend')
  })

  it('keeps session HTTP status and retry delay separate from the displayed message', async () => {
    fetchMock.mockResolvedValue(new Response('Please wait', {
      status: 429,
      headers: { 'Retry-After': '4' },
    }))
    const { getSearchSession } = await import('../../../src/features/flight-search/api')

    await expect(getSearchSession('search-1')).rejects.toMatchObject({
      message: 'Please wait',
      status: 429,
      retryAfterMs: 4000,
    })
  })

  it('respects session retry headers even if the error body fails to download', async () => {
    const body = new ReadableStream({ start(controller) { controller.error(new TypeError('Connection closed')) } })
    fetchMock.mockResolvedValue(new Response(body, {
      status: 429,
      headers: { 'Retry-After': '30' },
    }))
    const { getSearchSession } = await import('../../../src/features/flight-search/api')

    await expect(getSearchSession('search-1')).rejects.toMatchObject({
      message: 'HTTP 429',
      status: 429,
      retryAfterMs: 30000,
    })
  })

  it('uses the browser market and locale for Skyscanner transport deeplinks only', async () => {
    const originalLanguage = navigator.language
    Object.defineProperty(navigator, 'language', { configurable: true, value: 'en-IE' })

    const { normalizeBookingLink } = await import('../../../src/features/flight-search/api')

    expect(normalizeBookingLink('https://www.skyscanner.nl/transport_deeplink/4.0/US/en-GB/EUR/ryan/1/example'))
      .toBe('https://www.skyscanner.nl/transport_deeplink/4.0/IE/en-IE/EUR/ryan/1/example')
    expect(normalizeBookingLink('https://www.ryanair.com/gb/en')).toBe('https://www.ryanair.com/gb/en')

    Object.defineProperty(navigator, 'language', { configurable: true, value: originalLanguage })
  })

  it('throws validation messages from problem details for failed search requests', async () => {
    fetchMock.mockResolvedValue({
      ok: false,
      status: 400,
      headers: {
        get: (key: string) => key.toLowerCase() === 'content-type' ? 'application/problem+json' : null,
      },
      json: async () => ({
        title: 'One or more validation errors occurred.',
        errors: {
          SearchRequest: ['Search exceeds the limit of 15 combinations.'],
        },
      }),
    })

    const { searchFlightsRequest } = await import('../../../src/features/flight-search/api')

    await expect(searchFlightsRequest({
      originAirports: ['DUB'],
      destinationAirports: ['AMS'],
      departureDates: ['2026-05-15'],
      returnDates: [],
      adults: 1,
      cabinClass: 'economy',
    })).rejects.toThrow('Search exceeds the limit of 15 combinations.')
  })

  it('serializes pagination and filter query params for session reads', async () => {
    fetchMock.mockResolvedValue({
      ok: true,
      json: async () => ({
        searchId: 'search-1',
        status: 'completed',
        totalCombinations: 1,
        completedCombinations: 1,
        failedCombinations: 0,
        response: {
          results: [],
          filters: {
            providers: [],
            airlines: [],
            departureAirports: [],
            arrivalAirports: [],
            durationMinutes: { min: 0, max: 0 },
            departureTimeMinutes: { min: 0, max: 0 },
            arrivalTimeMinutes: { min: 0, max: 0 },
            returnDepartureTimeMinutes: { min: 0, max: 0 },
            returnArrivalTimeMinutes: { min: 0, max: 0 },
            stops: { direct: 0, oneStop: 0, twoPlusStop: 0 },
          },
          pagination: {
            page: 2,
            pageSize: 100,
            totalResults: 150,
            totalPages: 2,
          },
          metadata: {
            searchCombinationCount: 1,
            providerResultCount: 0,
            returnedResultCount: 0,
            returnedDirectFlightCount: 0,
            returnedOneStopFlightCount: 0,
            returnedTwoPlusStopFlightCount: 0,
          },
        },
      }),
    })

    const { getSearchSession } = await import('../../../src/features/flight-search/api')

    await getSearchSession('search-1', {
      direct: true,
      oneStop: false,
      exactStops: 3,
      providers: ['FlightApi:KLM'],
      airlines: ['Test Air, Ltd.', 'KLM'],
      departureTime: [0, 720],
      returnDepartureTime: [900, 1200],
      returnArrivalTime: [960, 1260],
      outboundLegId: 'out-1',
      outboundPriceOptionId: 'out-1:fare+2',
      ranking: 'fastest',
      returnLegId: 'ret-1',
      page: 2,
      pageSize: 100,
    })

    expect(fetchMock).toHaveBeenCalledWith(
      expect.stringContaining('/api/v1/search/search-1?'),
      expect.objectContaining({ credentials: 'include' }),
    )

    const requestUrl = new URL(fetchMock.mock.calls[0][0] as string, window.location.origin)
    expect(requestUrl.searchParams.get('direct')).toBe('true')
    expect(requestUrl.searchParams.get('oneStop')).toBe('false')
    expect(requestUrl.searchParams.get('exactStops')).toBe('3')
    expect(requestUrl.searchParams.get('providers')).toBe('FlightApi:KLM')
    expect(requestUrl.searchParams.get('airlines')).toBe('Test Air%2C Ltd.,KLM')
    expect(requestUrl.searchParams.get('departureTime')).toBe('0-720')
    expect(requestUrl.searchParams.get('returnDepartureTime')).toBe('900-1200')
    expect(requestUrl.searchParams.get('returnArrivalTime')).toBe('960-1260')
    expect(requestUrl.searchParams.get('outboundLegId')).toBe('out-1')
    expect(requestUrl.searchParams.get('outboundPriceOptionId')).toBe('out-1:fare+2')
    expect(requestUrl.searchParams.get('ranking')).toBe('fastest')
    expect(requestUrl.searchParams.get('returnLegId')).toBe('ret-1')
    expect(requestUrl.searchParams.get('page')).toBe('2')
    expect(requestUrl.searchParams.get('pageSize')).toBe('100')
  })

  it('keeps the selected leg without inventing an outbound price for a bundled fare', async () => {
    fetchMock.mockResolvedValue({
      ok: true,
      json: async () => ({
        selectedOutbound: { isBundleOnly: true, legs: [{ id: 'out' }], priceOptions: [] },
        response: { results: [] },
      }),
    })
    const { getSearchSession } = await import('../../../src/features/flight-search/api')
    const session = await getSearchSession('search-1', { outboundLegId: 'out' })
    expect(session.selectedOutbound?.legs[0].id).toBe('out')
    expect(session.selectedOutbound?.priceOptions).toEqual([])
  })

  it('drops provider options without a real total price instead of displaying a fabricated free fare', async () => {
    fetchMock.mockResolvedValue({
      ok: true,
      json: async () => ({
        searchId: 'search-1',
        status: 'completed',
        response: {
          results: [
            {
              id: 'missing-price',
              priceOptions: [{ id: 'missing', provider: 'FlightApi:Example', totalPrice: null }],
            },
            {
              id: 'priced',
              priceOptions: [{
                id: 'priced-option',
                provider: 'FlightApi:Example',
                totalPrice: { amount: 123.45, currency: 'EUR' },
              }],
            },
          ],
        },
      }),
    })

    const { getSearchSession } = await import('../../../src/features/flight-search/api')
    const controller = new AbortController()
    const session = await getSearchSession('search-1', {}, controller.signal)

    expect(session.response.results).toHaveLength(1)
    expect(session.response.results[0].id).toBe('priced')
    expect(session.response.results[0].priceOptions[0].totalPrice).toEqual({ amount: 123.45, currency: 'EUR' })
    expect(fetchMock).toHaveBeenCalledWith(
      expect.stringContaining('/api/v1/search/search-1'),
      expect.objectContaining({ signal: controller.signal }),
    )
  })
})
