import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter, RouterView } from 'vue-router'
import FlightSearch from '../../../src/components/FlightSearch.vue'
import FlightSearchBar from '../../../src/components/flight-search/FlightSearchBar.vue'
import SearchResultCard from '../../../src/components/flight-search/SearchResultCard.vue'
import type { SearchSessionResponse } from '../../../src/features/flight-search/types'

const {
  mockFetchAirportSuggestions,
  mockGetSearchSession,
  mockSearchFlightsRequest,
  intersectionObserverCallbacks,
} = vi.hoisted(() => ({
  mockFetchAirportSuggestions: vi.fn(),
  mockGetSearchSession: vi.fn(),
  mockSearchFlightsRequest: vi.fn(),
  intersectionObserverCallbacks: [] as Array<IntersectionObserverCallback>,
}))

const mountedWrappers: Array<ReturnType<typeof mount>> = []

vi.mock('../../../src/features/flight-search/api', () => ({
  fetchAirportSuggestions: mockFetchAirportSuggestions,
  getSearchSession: mockGetSearchSession,
  searchFlightsRequest: mockSearchFlightsRequest,
}))

const getDateAheadOfToday = (daysAhead: number) => {
  const today = new Date()
  return new Date(Date.UTC(
    today.getFullYear(),
    today.getMonth(),
    today.getDate() + daysAhead,
  )).toISOString().slice(0, 10)
}

const getDefaultDepartureDates = () => [
  getDateAheadOfToday(7),
  getDateAheadOfToday(8),
  getDateAheadOfToday(9),
]

const makeSession = (overrides: Partial<SearchSessionResponse> = {}): SearchSessionResponse => ({
  searchId: 'search-1',
  status: 'completed',
  totalCombinations: 3,
  completedCombinations: 3,
  failedCombinations: 0,
  response: {
    metadata: {
      searchCombinationCount: 3,
      providerResultCount: 2,
      returnedResultCount: 2,
      returnedDirectFlightCount: 2,
      returnedOneStopFlightCount: 0,
      returnedTwoPlusStopFlightCount: 0,
    },
    filters: {
      providers: [{ value: 'FlightApi:KLM', count: 2 }],
      airlines: [{ value: 'KLM', count: 2 }],
      departureAirports: [{ value: 'AMS', count: 2 }],
      arrivalAirports: [{ value: 'DUB', count: 2 }],
      durationMinutes: { min: 90, max: 90 },
      departureTimeMinutes: { min: 540, max: 1200 },
      arrivalTimeMinutes: { min: 630, max: 1290 },
      returnDepartureTimeMinutes: { min: 0, max: 0 },
      returnArrivalTimeMinutes: { min: 0, max: 0 },
      stops: { direct: 2, oneStop: 0, twoPlusStop: 0 },
    },
    pagination: {
      page: 1,
      pageSize: 100,
      totalResults: 2,
      totalPages: 1,
    },
    results: [
      {
        id: 'morning',
        isRoundTrip: false,
        totalDurationMinutes: 90,
        legs: [
          {
            id: 'morning-leg',
            originAirport: 'AMS',
            destinationAirport: 'DUB',
            departureLocalTime: '2026-05-15T09:00:00',
            arrivalLocalTime: '2026-05-15T10:30:00',
            durationMinutes: 90,
            segments: [
              {
                marketingCarrierName: 'KLM',
                marketingCarrierCode: 'KL',
                flightNumber: '100',
                originAirport: 'AMS',
                destinationAirport: 'DUB',
                departureLocalTime: '2026-05-15T09:00:00',
                arrivalLocalTime: '2026-05-15T10:30:00',
                durationMinutes: 90,
              },
            ],
          },
        ],
        priceOptions: [
          {
            id: 'p1',
            provider: 'FlightApi:KLM',
            totalPrice: { amount: 120, currency: 'EUR' },
            bookingLinks: [{ label: 'View fare', url: 'https://example.com/1' }],
          },
        ],
      },
      {
        id: 'evening',
        isRoundTrip: false,
        totalDurationMinutes: 90,
        legs: [
          {
            id: 'evening-leg',
            originAirport: 'AMS',
            destinationAirport: 'DUB',
            departureLocalTime: '2026-05-15T20:00:00',
            arrivalLocalTime: '2026-05-15T21:30:00',
            durationMinutes: 90,
            segments: [
              {
                marketingCarrierName: 'KLM',
                marketingCarrierCode: 'KL',
                flightNumber: '200',
                originAirport: 'AMS',
                destinationAirport: 'DUB',
                departureLocalTime: '2026-05-15T20:00:00',
                arrivalLocalTime: '2026-05-15T21:30:00',
                durationMinutes: 90,
              },
            ],
          },
        ],
        priceOptions: [
          {
            id: 'p2',
            provider: 'FlightApi:KLM',
            totalPrice: { amount: 150, currency: 'EUR' },
            bookingLinks: [{ label: 'View fare', url: 'https://example.com/2' }],
          },
        ],
      },
    ],
  },
  errorMessage: null,
  ...overrides,
})

beforeEach(() => {
  sessionStorage.clear()
  mockFetchAirportSuggestions.mockReset()
  mockGetSearchSession.mockReset()
  mockSearchFlightsRequest.mockReset()
  intersectionObserverCallbacks.length = 0
  mockFetchAirportSuggestions.mockResolvedValue([])
  mockSearchFlightsRequest.mockResolvedValue(makeSession())
  mockGetSearchSession.mockResolvedValue(makeSession())
  document.title = ''

  class MockIntersectionObserver {
    private readonly callback: IntersectionObserverCallback

    constructor(callback: IntersectionObserverCallback) {
      this.callback = callback
      intersectionObserverCallbacks.push(callback)
    }

    observe() {}
    unobserve() {}
    disconnect() {}
    takeRecords() { return [] }
    readonly root = null
    readonly rootMargin = '0px'
    readonly thresholds = [0]
  }

  vi.stubGlobal('IntersectionObserver', MockIntersectionObserver)
})

const mountWithRouter = async (initialPath = '/') => {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/', component: FlightSearch }],
  })

  await router.push(initialPath)
  await router.isReady()

  const wrapper = mount(RouterView, { global: { plugins: [router] } })
  await flushPromises()
  mountedWrappers.push(wrapper)

  return { wrapper, router }
}

afterEach(() => {
  for (const wrapper of mountedWrappers.splice(0)) {
    wrapper.unmount()
  }
})

describe('FlightSearch', () => {
  it.each([
    ['one-way', ''],
    ['saved return', '&tripType=return&returnDates=2099-01-20&outboundLegId=morning-leg'],
  ])('does not present a provider failure as an empty %s search', async (_, query) => {
    mockSearchFlightsRequest.mockResolvedValue(makeSession({ status: 'running' }))
    const failed = makeSession({
      status: 'failed',
      failedCombinations: 3,
      errorMessage: 'No results could be retrieved from the flight provider.',
    })
    failed.response.results = []
    failed.response.pagination.totalResults = 0
    mockGetSearchSession.mockResolvedValue(failed)

    const { wrapper } = await mountWithRouter('/?origins=AMS&destinations=DUB&dates=2099-01-10' + query)
    expect(wrapper.get('.error-message').text()).toContain('flight provider')
    expect(wrapper.get('#search-results-title').text()).toBe('Could not update results')
    expect(wrapper.find('.return-options-status').exists()).toBe(false)
    expect(document.title).not.toContain('0 flights')
  })

  it('keeps the successful results and a partial coverage warning after polling ends', async () => {
    mockSearchFlightsRequest.mockResolvedValue(makeSession({ status: 'running' }))
    mockGetSearchSession.mockResolvedValue(makeSession({ failedCombinations: 1, failedOutboundCombinations: 1 }))
    const { wrapper } = await mountWithRouter('/?origins=DUB&destinations=AMS&dates=2027-04-10')
    expect(wrapper.get('.warning').text()).toContain('1 of 3 searches failed')
    expect(wrapper.get('.warning').text()).toContain('1 outbound')
    expect(wrapper.findAll('.result-card')).toHaveLength(2)
    expect(wrapper.find('.progress-shell').exists()).toBe(false)
  })

  it('submits exact departure dates to the backend and passes combination count to the search bar', async () => {
    const { wrapper, router } = await mountWithRouter()
    expect(wrapper.get('.combination-count').text()).toContain('3 combinations')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    expect(mockSearchFlightsRequest).toHaveBeenCalledWith(expect.objectContaining({
      departureDates: getDefaultDepartureDates(),
      returnDates: [],
    }), expect.any(AbortSignal))
    expect(mockGetSearchSession).toHaveBeenCalledWith('search-1', expect.objectContaining({
      direct: true,
      oneStop: false,
      twoPlusStop: false,
    }), expect.any(AbortSignal))
    expect(router.currentRoute.value.query.adults).toBe('1')
  })

  it.each([
    {
      label: 'one stop',
      stops: { direct: 0, oneStop: 4, twoPlusStop: 2, minimumAvailableStops: 1 },
      expected: { direct: false, oneStop: true, twoPlusStop: false },
      exactStops: undefined,
    },
    {
      label: 'the exact lowest higher stop count',
      stops: { direct: 0, oneStop: 0, twoPlusStop: 5, minimumAvailableStops: 3 },
      expected: { direct: false, oneStop: false, twoPlusStop: true },
      exactStops: 3,
    },
  ])('automatically falls back to $label when direct flights are unavailable', async ({ stops, expected, exactStops }) => {
    const fallbackSession = makeSession()
    fallbackSession.response.filters.stops = stops
    mockSearchFlightsRequest.mockResolvedValueOnce(fallbackSession)
    mockGetSearchSession.mockResolvedValue(fallbackSession)

    const { wrapper } = await mountWithRouter()
    await wrapper.get('form').trigger('submit')

    await vi.waitFor(() => {
      const query = mockGetSearchSession.mock.calls.at(-1)?.[1]
      expect(query).toEqual(expect.objectContaining(expected))
      expect(query?.exactStops).toBe(exactStops)
    })

    mockGetSearchSession.mockResolvedValue(makeSession())
    await wrapper.get('.collapse-toggle').trigger('click')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(mockGetSearchSession.mock.calls.at(-1)?.[1]).toMatchObject({ direct: true, oneStop: false, twoPlusStop: false })
  })

  it('keeps direct-only on reload and restores automatic connecting flights on Back', async () => {
    mockSearchFlightsRequest.mockResolvedValue(makeSession({ status: 'running' }))
    mockGetSearchSession.mockImplementation(async (_, query) => {
      const session = makeSession()
      session.response.filters.stops = { direct: 0, oneStop: 2, twoPlusStop: 0, minimumAvailableStops: 1 }
      if (!query.oneStop) {
        session.response.results = []
        session.response.pagination.totalResults = 0
      }
      return session
    })
    const { wrapper, router } = await mountWithRouter('/?origins=DUB&destinations=AMS&dates=2099-01-10')
    await vi.waitFor(() => expect(wrapper.findAll('.result-card')).toHaveLength(2))
    await router.push({ query: router.currentRoute.value.query, hash: '#main-content' })
    await flushPromises()
    const [direct, oneStop] = wrapper.findAll('#filter-stops input')
    await direct.setValue(true)
    await oneStop.setValue(false)
    await vi.waitFor(() => expect(wrapper.get('#search-results-title').text()).toContain('0 flights'))

    const { wrapper: restored } = await mountWithRouter(router.currentRoute.value.fullPath)
    expect(restored.get('#search-results-title').text()).toContain('0 flights')
    expect(restored.get<HTMLInputElement>('#filter-stops input').element.checked).toBe(true)

    router.back()
    await vi.waitFor(() => expect(wrapper.findAll('.result-card')).toHaveLength(2))
    expect(mockSearchFlightsRequest).toHaveBeenCalledOnce()
  })

  it('drops the previous stop selection when submitting an edited trip', async () => {
    mockSearchFlightsRequest.mockResolvedValue(makeSession({ status: 'running' }))
    const { wrapper, router } = await mountWithRouter('/?origins=DUB&destinations=AMS&dates=2099-01-10')
    const [direct, oneStop] = wrapper.findAll('#filter-stops input')
    await oneStop.setValue(true)
    await direct.setValue(false)
    await wrapper.get('.collapse-toggle').trigger('click')
    await wrapper.get('.swap-locations-button').trigger('click')
    await flushPromises()
    expect(router.currentRoute.value.query.oneStop).toBeUndefined()

    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(mockGetSearchSession.mock.calls.at(-1)?.[1]).toMatchObject({ direct: true, oneStop: false })
    expect(router.currentRoute.value.query.oneStop).toBeUndefined()
  })

  it('updates the fewest available stops when filtering by airline', async () => {
    mockSearchFlightsRequest.mockResolvedValue(makeSession({ status: 'running' }))
    mockGetSearchSession.mockImplementation(async (_, query) => {
      const session = makeSession()
      const minimum = query.airlines ? 3 : 2
      session.response.filters.airlines = [{ value: 'KLM', count: 1 }, { value: 'BA', count: 1 }]
      session.response.filters.stops = { direct: 0, oneStop: 0, twoPlusStop: 1, minimumAvailableStops: minimum }
      session.response.results = query.exactStops === minimum ? session.response.results.slice(0, 1) : []
      session.response.pagination.totalResults = session.response.results.length
      return session
    })
    const { wrapper } = await mountWithRouter('/?origins=DUB&destinations=AMS&dates=2099-01-10')
    await vi.waitFor(() => expect(mockGetSearchSession.mock.calls.at(-1)?.[1].exactStops).toBe(2))
    await wrapper.get('#filter-airlines input[value="KLM"]').setValue(false)
    await vi.waitFor(() => expect(mockGetSearchSession.mock.calls.at(-1)?.[1]).toMatchObject({
      airlines: ['BA'], exactStops: 3,
    }))
    expect(wrapper.findAll('.result-card')).toHaveLength(1)
  })

  it('lets a traveler clear a saved airline even when the new results omit it', async () => {
    mockSearchFlightsRequest.mockResolvedValue(makeSession({ status: 'running' }))
    const filtered = makeSession()
    filtered.response.filters.airlines = []
    filtered.response.results = []
    filtered.response.pagination.totalResults = 0
    mockGetSearchSession.mockResolvedValueOnce(filtered).mockResolvedValue(makeSession())

    const { wrapper, router } = await mountWithRouter('/?origins=AMS&destinations=DUB&dates=2099-01-10&airlines=BA')
    const airline = wrapper.get<HTMLInputElement>('#filter-airlines input[value="BA"]')
    expect(airline.element.checked).toBe(true)
    await airline.setValue(false)
    await vi.waitFor(() => expect(wrapper.findAll('.result-card')).toHaveLength(2))
    expect(mockGetSearchSession.mock.calls.at(-1)?.[1].airlines).toBeUndefined()
    expect(router.currentRoute.value.query.airlines).toBeUndefined()
    expect(mockSearchFlightsRequest).toHaveBeenCalledOnce()
  })

  it('shows a saved seller once when its capitalization changes and lets it be cleared', async () => {
    const session = makeSession()
    session.response.filters.providers.push({ value: 'FlightApi:eDreams', count: 1 })
    mockSearchFlightsRequest.mockResolvedValue(session)
    mockGetSearchSession.mockResolvedValue(session)
    const { wrapper, router } = await mountWithRouter(
      '/?origins=AMS&destinations=DUB&dates=2099-01-10&providers=FlightApi:EDREAMS,FlightApi:EDreams',
    )
    const sellers = wrapper.findAll<HTMLInputElement>('#filter-sources input')
    expect(sellers).toHaveLength(2)
    expect(sellers.map(input => input.element.checked)).toEqual([false, true])
    expect(mockGetSearchSession.mock.calls[0][1].providers).toHaveLength(1)

    await sellers[1].setValue(false)
    await vi.waitFor(() => expect(mockGetSearchSession.mock.calls.at(-1)?.[1].providers).toBeUndefined())
    expect(router.currentRoute.value.query.providers).toBeUndefined()
  })

  it('keeps the only available airline checked when clearing the selection means all', async () => {
    const { wrapper } = await mountWithRouter('/?origins=DUB&destinations=AMS&dates=2099-01-10')
    const airline = wrapper.get<HTMLInputElement>('#filter-airlines input')
    await airline.setValue(false)
    expect(airline.element.checked).toBe(true)
    expect(mockGetSearchSession).toHaveBeenCalledOnce()
  })

  it('removes the automatic exact-stop restriction when the traveler changes stop filters', async () => {
    const fallbackSession = makeSession()
    fallbackSession.response.filters.stops = { direct: 0, oneStop: 0, twoPlusStop: 5, minimumAvailableStops: 3 }
    mockGetSearchSession.mockResolvedValue(fallbackSession)

    const { wrapper } = await mountWithRouter()
    await wrapper.get('form').trigger('submit')
    await vi.waitFor(() => expect(mockGetSearchSession.mock.calls.at(-1)?.[1]?.exactStops).toBe(3))
    await wrapper.get('#filter-stops input').setValue(true)

    await vi.waitFor(() => {
      const query = mockGetSearchSession.mock.calls.at(-1)?.[1]
      expect(query?.direct).toBe(true)
      expect(query?.exactStops).toBeUndefined()
    })
  })

  it('refetches the current session with backend filter params and updates the page title from filtered results', async () => {
    const filteredSession = makeSession()
    filteredSession.response.pagination.totalResults = 1
    filteredSession.response.results = filteredSession.response.results.slice(0, 1)
    mockGetSearchSession.mockResolvedValueOnce(makeSession()).mockResolvedValue(filteredSession)

    const { wrapper } = await mountWithRouter()
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    await wrapper.get('#filter-departure input:last-of-type').setValue('720')
    await vi.waitFor(() => {
      expect(mockGetSearchSession).toHaveBeenLastCalledWith('search-1', expect.objectContaining({
        direct: true,
        oneStop: false,
        twoPlusStop: false,
        departureTime: [0, 720],
        page: 1,
        pageSize: 100,
      }), expect.any(AbortSignal))
    })
    expect(document.title).toBe('Aveon · 1 flights from DUB to AMS')
  })

  it('hydrates the search form from URL params and keeps them in the address bar', async () => {
    mockFetchAirportSuggestions.mockImplementation((query: string) => Promise.resolve(query === 'AMS'
      ? [{ code: 'AMS', name: 'Amsterdam Airport Schiphol', displayLabel: 'Amsterdam Airport Schiphol (AMS)' }]
      : [{ code: 'DUB', name: 'Dublin Airport', displayLabel: 'Dublin Airport (DUB)' }]))
    const { wrapper, router } = await mountWithRouter(
      '/?origins=AMS&destinations=DUB&dates=2026-06-01,2026-06-03&adults=2&cabinClass=business',
    )

    expect(mockFetchAirportSuggestions).toHaveBeenCalledWith('AMS', expect.any(AbortSignal), true)
    expect(wrapper.getComponent(FlightSearchBar).props()).toMatchObject({
      originAirports: [{ code: 'AMS', displayLabel: 'Amsterdam Airport Schiphol (AMS)' }],
      destinationAirports: [{ code: 'DUB', displayLabel: 'Dublin Airport (DUB)' }],
      selectedDepartureDates: ['2026-06-01', '2026-06-03'],
      adults: 2,
      cabinClass: 'business',
      searchCombinationCount: 2,
    })
    expect(router.currentRoute.value.query.origins).toBe('AMS')
    expect(router.currentRoute.value.query.dates).toBe('2026-06-01,2026-06-03')
  })

  it('submits exact return dates for return searches and counts return combinations', async () => {
    const { wrapper } = await mountWithRouter(
      '/?prefill=true&origins=AMS&destinations=DUB&dates=2026-06-01,2026-06-03&tripType=return&returnDates=2026-06-10,2026-06-12',
    )
    expect(wrapper.get('.combination-count').text()).toContain('8 combinations')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    expect(mockSearchFlightsRequest).toHaveBeenCalledWith(expect.objectContaining({
      departureDates: ['2026-06-01', '2026-06-03'],
      returnDates: ['2026-06-10', '2026-06-12'],
    }), expect.any(AbortSignal))
  })

  it('removes outbound airport choices while the return filters load', async () => {
    const outbound = makeSession()
    outbound.response.filters.departureAirports.push({ value: 'EIN', count: 1 })
    const inbound = makeSession()
    inbound.response.filters.departureAirports = [{ value: 'DUB', count: 2 }]
    mockSearchFlightsRequest.mockResolvedValue(outbound)
    mockGetSearchSession.mockResolvedValueOnce(outbound).mockResolvedValue(inbound)
    const { wrapper } = await mountWithRouter(
      '/?origins=AMS,EIN&destinations=DUB&dates=2099-01-10&tripType=return&returnDates=2099-01-20',
    )
    const airports = wrapper.get('#filter-departure-airports')
    const scrollToResults = vi.fn()
    wrapper.get('.results-header').element.scrollIntoView = scrollToResults
    expect(airports.text()).toContain('EIN')
    await wrapper.get('.outbound-choice-button').trigger('click')
    expect(scrollToResults).toHaveBeenCalledWith({ block: 'nearest' })
    expect(airports.find('input').exists()).toBe(false)
    await vi.waitFor(() => expect(airports.text()).toContain('DUB'))
    expect(scrollToResults).toHaveBeenCalledOnce()
  })

  it.each([
    { filter: '', expectedPriceId: undefined, behavior: 'keeps later one-way offers eligible' },
    { filter: '&providers=FlightApi:KLM', expectedPriceId: 'p1', behavior: 'preserves an explicit seller choice' },
  ])('$behavior when a round-trip quote arrives first', async ({ filter, expectedPriceId }) => {
    const early = makeSession({ status: 'running' })
    early.response.results[0].isBundleOnly = true
    mockSearchFlightsRequest.mockResolvedValue(early)
    mockGetSearchSession.mockResolvedValueOnce(early)
    const { wrapper, router } = await mountWithRouter(
      '/?origins=AMS&destinations=DUB&dates=2099-01-10&tripType=return&returnDates=2099-01-20' + filter,
    )
    await wrapper.get('.outbound-choice-button').trigger('click')
    await vi.waitFor(() => expect(mockGetSearchSession).toHaveBeenCalledTimes(2))
    const query = mockGetSearchSession.mock.calls[1][1]
    expect(query.outboundLegId).toBe('morning-leg')
    expect(query.outboundPriceOptionId).toBe(expectedPriceId)
    expect(router.currentRoute.value.query.outboundPriceOptionId).toBe(expectedPriceId)
  })

  it('restores the selected outbound fare even when the return filters match nothing', async () => {
    mockSearchFlightsRequest.mockResolvedValue(makeSession({ status: 'running' }))
    const session = makeSession()
    session.selectedOutbound = session.response.results[0]
    session.response.results = []
    session.response.pagination.totalResults = 0
    mockGetSearchSession.mockResolvedValue(session)
    const { wrapper } = await mountWithRouter(
      '/?origins=AMS&destinations=DUB&dates=2099-06-01&tripType=return&returnDates=2099-06-10&outboundLegId=morning-leg&outboundPriceOptionId=p1&maxDuration=30',
    )
    expect(wrapper.get('.return-options-status').text()).toContain('No compatible return options')
    expect(wrapper.get('.selected-outbound-fare strong').text()).toBe('EUR 120.00')
    expect(wrapper.get('.selected-outbound-fare a').attributes('href')).toBe('https://example.com/1')
    await wrapper.get('.selected-outbound button').trigger('click')
    expect(wrapper.find('.selected-outbound').exists()).toBe(false)
  })

  it('hides the previous seller when Back restores another fare for the same flight', async () => {
    const first = makeSession()
    first.selectedOutbound = first.response.results[0]
    const other = makeSession()
    other.response.results[0].priceOptions = [{ ...other.response.results[1].priceOptions[0], provider: 'FlightApi:Other' }]
    mockGetSearchSession.mockResolvedValueOnce(first).mockResolvedValueOnce(other)
      .mockResolvedValueOnce({ ...other, selectedOutbound: other.response.results[0] })
      .mockRejectedValueOnce(Object.assign(new Error('Unavailable'), { status: 400 }))
    const { wrapper, router } = await mountWithRouter(
      '/?origins=AMS&destinations=DUB&dates=2099-06-01&tripType=return&returnDates=2099-06-10&outboundLegId=morning-leg&outboundPriceOptionId=p1',
    )
    await router.push({ query: router.currentRoute.value.query, hash: '#main-content' })
    await wrapper.get('.selected-outbound button').trigger('click')
    await vi.waitFor(() => expect(wrapper.find('.outbound-choice-button').exists()).toBe(true))
    await wrapper.get('.outbound-choice-button').trigger('click')
    await vi.waitFor(() => expect(mockGetSearchSession).toHaveBeenCalledTimes(3))
    expect(wrapper.get('.selected-outbound-fare a').attributes('href')).toBe('https://example.com/2')

    router.back()
    await vi.waitFor(() => expect(wrapper.get('.error-message').text()).toContain('Unavailable'))
    expect(mockGetSearchSession.mock.calls[3][1].outboundPriceOptionId).toBe('p1')
    expect(wrapper.find('.selected-outbound-fare a').exists()).toBe(false)
    expect(mockSearchFlightsRequest).toHaveBeenCalledOnce()
  })

  it('keeps the confirmed outbound visible alongside a search timeout', async () => {
    mockSearchFlightsRequest.mockResolvedValue(makeSession({ status: 'running' }))
    const session = makeSession({ status: 'failed', failedCombinations: 1, errorMessage: 'Search exceeded its execution timeout.' })
    session.selectedOutbound = session.response.results[0]
    mockGetSearchSession.mockResolvedValue(session)
    const { wrapper } = await mountWithRouter(
      '/?origins=AMS&destinations=DUB&dates=2099-06-01&tripType=return&returnDates=2099-06-10&outboundLegId=morning-leg&outboundPriceOptionId=p1',
    )
    expect(wrapper.get('.error-message').text()).toContain('timeout')
    expect(wrapper.get('#search-results-title').text()).toContain('2 return options')
    expect(wrapper.get('.selected-outbound-fare a').attributes('href')).toBe('https://example.com/1')
    expect(wrapper.get('.selected-outbound button').text()).toBe('Change outbound')
  })

  it('hides the locally selected fare when the server says it is unavailable', async () => {
    const { wrapper } = await mountWithRouter(
      '/?origins=AMS&destinations=DUB&dates=2099-06-01&tripType=return&returnDates=2099-06-10',
    )
    const session = makeSession({ errorMessage: 'That outbound fare is no longer available.' })
    session.response.results = []
    session.response.pagination.totalResults = 0
    mockGetSearchSession.mockResolvedValue(session)
    await wrapper.get('.outbound-choice-button').trigger('click')
    expect(wrapper.find('.selected-outbound').exists()).toBe(true)
    await vi.waitFor(() => expect(wrapper.get('.error-message').text()).toContain('no longer available'))
    expect(wrapper.find('.selected-outbound').exists()).toBe(false)
  })

  it('only filters by return time after selecting a specific outbound fare', async () => {
    const { wrapper } = await mountWithRouter(
      '/?origins=AMS&destinations=DUB&dates=2027-06-01&tripType=return&returnDates=2027-06-10',
    )
    expect(wrapper.find('#filter-return-departure').exists()).toBe(false)
    await wrapper.get('.outbound-choice-button').trigger('click')
    expect(wrapper.find('.outbound-choice-button').exists()).toBe(false)
    expect(wrapper.get('.selected-outbound').text()).toContain('EUR 120.00')
    await wrapper.get('#filter-return-departure input').setValue('1080')
    await wrapper.get('#filter-return-arrival input').setValue('1140')
    await vi.waitFor(() => {
      expect(mockGetSearchSession).toHaveBeenLastCalledWith('search-1', expect.objectContaining({
        outboundLegId: 'morning-leg',
        outboundPriceOptionId: 'p1',
        ranking: 'best',
        returnDepartureTime: [1080, 1439],
        returnArrivalTime: [1140, 1439],
        page: 1,
      }), expect.any(AbortSignal))
    })
    await wrapper.get('[role="radio"]:last-of-type').trigger('click')
    await vi.waitFor(() => expect(mockGetSearchSession.mock.calls.at(-1)?.[1].ranking).toBe('fastest'))
  })

  it('does not expand sparse dates on edit or remove returns valid for earlier flights', async () => {
    const { wrapper } = await mountWithRouter(
      '/?origins=AMS&destinations=DUB&dates=2027-04-10,2027-04-27&tripType=return&returnDates=2027-04-20,2027-04-29',
    )
    await wrapper.get('.collapse-toggle').trigger('click')
    await flushPromises()
    expect(wrapper.get('.combination-count').text()).toContain('7')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(mockSearchFlightsRequest).toHaveBeenCalledTimes(2)
    expect(mockSearchFlightsRequest.mock.calls[1][0]).toEqual(mockSearchFlightsRequest.mock.calls[0][0])
    expect(mockSearchFlightsRequest.mock.calls[1][0].returnDates).toEqual(['2027-04-20', '2027-04-29'])
  })

  it.each([['20', '23'], ['23', '20']])('keeps the whole departure range searchable when choosing %s then %s', async (first, last) => {
    const { wrapper, router } = await mountWithRouter('/?prefill=true&origins=DUB&destinations=AMS&dates=2099-01-10')
    await wrapper.get('.field-trip-type select').setValue('return')
    await wrapper.get('.date-range-trigger').trigger('click')
    const day = (date: string) => wrapper.findAll('button.calendar-day').find(button => button.text() === date)!
    await day(first).trigger('click')
    await day(last).trigger('click')
    await flushPromises()

    expect(router.currentRoute.value.query.returnDates).toBe('2099-01-23')
    expect(wrapper.get('.combination-count').text()).toBe('9 combinations')
  })

  it('keeps the return picker available when the next draft omits the return date', async () => {
    const path = '/?prefill=true&origins=DUB&destinations=AMS&tripType=return'
    const { wrapper, router } = await mountWithRouter(path + '&dates=2099-01-05&returnDates=2099-01-08')
    await router.push(path + '&dates=2099-01-11')
    await flushPromises()

    expect(wrapper.findAll('.date-range-trigger')).toHaveLength(2)
    expect(router.currentRoute.value.query.returnDates).toBe('2099-01-11')
    expect(mockSearchFlightsRequest).not.toHaveBeenCalled()
  })

  it('moves an invalid default return forward when changing departure, but keeps explicit dates', async () => {
    const path = '/?prefill=true&origins=DUB&destinations=AMS&dates=2099-01-10'
    const { wrapper, router } = await mountWithRouter(path)
    await wrapper.get('.field-trip-type select').setValue('return')
    await wrapper.get('.date-range-trigger').trigger('click')
    const day = wrapper.findAll('button.calendar-day').find(button => button.text() === '20')!
    await day.trigger('click')
    await day.trigger('click')
    await flushPromises()
    expect(router.currentRoute.value.query.returnDates).toBe('2099-01-20')

    const explicit = await mountWithRouter(path + '&tripType=return&returnDates=2099-01-15')
    await explicit.wrapper.get('.date-range-trigger').trigger('click')
    await explicit.wrapper.findAll('button.calendar-day').find(button => button.text() === '20')!.trigger('click')
    await flushPromises()
    expect(explicit.router.currentRoute.value.query.returnDates).toBe('2099-01-15')
  })

  it('keeps cleared dates empty after reopening and shows validation even if pagination failed', async () => {
    const first = makeSession()
    first.response.pagination.totalPages = 2
    mockSearchFlightsRequest.mockResolvedValue(first)
    mockGetSearchSession.mockResolvedValueOnce(first).mockRejectedValueOnce(new Error('Unavailable'))
    const { wrapper } = await mountWithRouter('/?origins=DUB&destinations=AMS&dates=2099-01-10')
    await wrapper.get('.load-more-button').trigger('click')
    await flushPromises()
    await wrapper.get('.collapse-toggle').trigger('click')
    await wrapper.get('.date-range-trigger').trigger('click')
    await wrapper.get('.selection-mode-button:last-of-type').trigger('click')
    await wrapper.get('button.calendar-day[aria-pressed=true]').trigger('click')
    await wrapper.get('.selection-mode-button:first-of-type').trigger('click')
    expect(wrapper.find('button.calendar-day.selected').exists()).toBe(false)
    await wrapper.get('.calendar-close').trigger('click')
    await wrapper.get('form').trigger('submit')
    expect(wrapper.text()).toContain('Select at least one departure date.')
    expect(wrapper.find('.load-more-status button').exists()).toBe(true)
    expect(mockSearchFlightsRequest).toHaveBeenCalledOnce()

    await wrapper.get('.collapse-toggle').trigger('click')
    await wrapper.get('.collapse-toggle').trigger('click')
    await flushPromises()
    expect(wrapper.get('.date-range-trigger').text()).toContain('Select travel dates')
  })

  it('keeps the minimum duration filter active and allows clearing it at the exact maximum', async () => {
    const session = makeSession()
    session.response.filters.durationMinutes.max = 95
    mockSearchFlightsRequest.mockResolvedValue(session)
    mockGetSearchSession.mockResolvedValue(session)
    const { wrapper } = await mountWithRouter('/?origins=DUB&destinations=AMS&dates=2099-01-10&maxDuration=60')
    const slider = wrapper.get('#filter-duration input')
    await slider.setValue('0')
    expect(wrapper.get('#filter-duration strong').text()).toBe('15m')
    await vi.waitFor(() => expect(mockGetSearchSession.mock.calls.at(-1)?.[1].maxDuration).toBe(15))
    await slider.setValue('95')
    await vi.waitFor(() => expect(mockGetSearchSession.mock.calls.at(-1)?.[1].maxDuration).toBeUndefined())
  })

  it.each([0, 15, 60, 90])('keeps a saved limit visible and clearable when the slider maximum falls to %i', async max => {
    const session = makeSession()
    session.response.filters.durationMinutes = { min: max, max }
    mockSearchFlightsRequest.mockResolvedValue(session)
    mockGetSearchSession.mockResolvedValue(session)
    const { wrapper, router } = await mountWithRouter('/?origins=DUB&destinations=AMS&dates=2099-01-10&maxDuration=90')
    expect(wrapper.get('#filter-duration strong').text()).toBe('1h 30m')
    await wrapper.get('#filter-duration button').trigger('click')
    await vi.waitFor(() => expect(mockGetSearchSession.mock.calls.at(-1)?.[1].maxDuration).toBeUndefined())
    expect(router.currentRoute.value.query.maxDuration).toBeUndefined()
  })

  it('excludes dates without a usable partner from the displayed combination count', async () => {
    const { wrapper } = await mountWithRouter(
      '/?prefill=true&origins=AMS&destinations=DUB&dates=2027-05-20,2027-05-23&tripType=return&returnDates=2027-05-19,2027-05-21',
    )
    expect(wrapper.get('.combination-count').text()).toContain('3')
  })

  it('keeps drafts unsubmitted on reload and resumes a submitted session without a second POST', async () => {
    const draft = await mountWithRouter()
    const { wrapper, router } = await mountWithRouter(draft.router.currentRoute.value.fullPath)
    expect(mockSearchFlightsRequest).not.toHaveBeenCalled()
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    const { wrapper: restored } = await mountWithRouter(router.currentRoute.value.fullPath)
    expect(mockSearchFlightsRequest).toHaveBeenCalledOnce()
    expect(mockGetSearchSession).toHaveBeenCalledTimes(2)
    expect(restored.findAll('.result-card')).toHaveLength(2)
    expect(restored.get('#filter-duration strong').text()).toBe('1h 30m')
  })

  it('resumes an earlier trip after another search in the same tab', async () => {
    mockSearchFlightsRequest.mockResolvedValueOnce(makeSession({ searchId: 'ams' }))
      .mockResolvedValue(makeSession({ searchId: 'lhr' }))
    mockGetSearchSession.mockImplementation(async searchId => makeSession({ searchId }))
    const { router } = await mountWithRouter('/?origins=DUB&destinations=AMS&dates=2099-01-10')
    router.addRoute({ path: '/explore', component: { template: '<main />' } })
    await router.push('/explore')
    await router.push('/?origins=DUB&destinations=LHR&dates=2099-01-10')
    await flushPromises()
    router.back()
    await flushPromises()
    router.back()
    await flushPromises()

    expect(mockSearchFlightsRequest).toHaveBeenCalledTimes(2)
    expect(mockGetSearchSession.mock.calls.map(([id]) => id)).toEqual(['ams', 'lhr', 'ams'])
  })

  it('keeps a pending search and unfinished edits when skipping to main content', async () => {
    const post = Promise.withResolvers<SearchSessionResponse>()
    mockSearchFlightsRequest.mockReturnValue(post.promise)
    const { wrapper, router } = await mountWithRouter('/?prefill=true&origins=DUB&destinations=AMS&dates=2099-01-10')
    await wrapper.get('form').trigger('submit')
    const origin = wrapper.get<HTMLInputElement>('input[role=combobox]')
    await origin.setValue('London')
    await router.push({ query: router.currentRoute.value.query, hash: '#main-content' })
    await flushPromises()

    expect(mockSearchFlightsRequest.mock.calls[0][1].aborted).toBe(false)
    expect(origin.element.value).toBe('London')
    post.resolve(makeSession())
    await flushPromises()
    expect(wrapper.findAll('.result-card')).toHaveLength(2)
    expect(mockSearchFlightsRequest).toHaveBeenCalledOnce()
  })

  it('restores a draft from browser history and resumes the later search on Forward', async () => {
    const { wrapper, router } = await mountWithRouter('/?prefill=true&origins=DUB&destinations=LHR&dates=2099-01-10')
    router.addRoute({ path: '/explore', component: { template: '<main />' } })
    await router.push('/explore')
    await router.push('/?prefill=true&origins=AMS&destinations=DUB&dates=2099-01-11')
    await flushPromises()
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(wrapper.findAll('.result-card')).toHaveLength(2)

    router.go(-2)
    await flushPromises()
    expect(wrapper.get('form').isVisible()).toBe(true)
    expect(wrapper.get('form').text()).toContain('LHR')
    expect(wrapper.find('.result-card').exists()).toBe(false)
    expect(router.currentRoute.value.query.prefill).toBe('true')

    router.go(2)
    await flushPromises()
    expect(wrapper.findAll('.result-card')).toHaveLength(2)
    expect(mockSearchFlightsRequest).toHaveBeenCalledOnce()
  })

  it('resumes the last accepted search after an edited search fails to start', async () => {
    mockSearchFlightsRequest.mockResolvedValueOnce(makeSession()).mockRejectedValue(new Error('Offline'))
    const { wrapper, router } = await mountWithRouter('/?origins=DUB&destinations=AMS&dates=2099-01-10')
    const originalLink = router.currentRoute.value.fullPath
    await wrapper.get('.collapse-toggle').trigger('click')
    await wrapper.get('.swap-locations-button').trigger('click')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(wrapper.get('.error-message').text()).toContain('Offline')
    expect(router.currentRoute.value.query.prefill).toBe('true')

    const { wrapper: restored } = await mountWithRouter(originalLink)
    expect(mockSearchFlightsRequest).toHaveBeenCalledTimes(2)
    expect(restored.findAll('.result-card')).toHaveLength(2)
  })

  it('restores a previous trip on Back even with unfinished airport text', async () => {
    mockSearchFlightsRequest.mockResolvedValueOnce(makeSession({ searchId: 'ams' }))
      .mockResolvedValue(makeSession({ searchId: 'lhr' }))
    mockGetSearchSession.mockImplementation(async searchId => makeSession({ searchId }))
    const { wrapper, router } = await mountWithRouter('/?origins=DUB&destinations=AMS&dates=2099-01-10')
    await router.push('/?origins=DUB&destinations=LHR&dates=2099-01-10')
    await flushPromises()
    await wrapper.get('.collapse-toggle').trigger('click')
    await wrapper.get('input[role=combobox]').setValue('LGW')
    router.back()
    await flushPromises()

    expect(mockSearchFlightsRequest).toHaveBeenCalledTimes(2)
    expect(mockGetSearchSession.mock.calls.map(([id]) => id)).toEqual(['ams', 'lhr', 'ams'])
    expect(router.currentRoute.value.query.prefill).toBeUndefined()
  })

  it('resumes a shared search when the link repeats an airport code', async () => {
    const link = '/?origins=DUB,dub&destinations=AMS&dates=2099-01-10'
    await mountWithRouter(link)
    const { wrapper } = await mountWithRouter(link)
    expect(mockSearchFlightsRequest).toHaveBeenCalledOnce()
    expect(wrapper.findAll('.airport-chip')).toHaveLength(2)
    expect(wrapper.findAll('.result-card')).toHaveLength(2)
  })

  it.each([
    ['Business', 'business'],
    ['Premium Economy', 'premium_economy'],
    ['PremiumEconomy', 'premium_economy'],
  ])('restores the cabin and session for a shared %s link', async (label, cabin) => {
    const link = '/?origins=DUB&destinations=AMS&dates=2099-01-10&cabinClass='
    await mountWithRouter(link + cabin)
    const { wrapper, router } = await mountWithRouter(link + encodeURIComponent(label))
    expect(mockSearchFlightsRequest).toHaveBeenCalledOnce()
    expect(wrapper.get<HTMLOptionElement>(`option[value="${cabin}"]`).element.selected).toBe(true)
    expect(router.currentRoute.value.query.cabinClass).toBe(cabin)
  })

  it('ignores obsolete return dates when resuming a one-way link and switching to return', async () => {
    const link = '/?origins=AMS&destinations=DUB&dates=2099-01-10&returnDates=2099-01-03'
    await mountWithRouter(link)
    const { wrapper, router } = await mountWithRouter(link)
    expect(mockSearchFlightsRequest).toHaveBeenCalledOnce()

    await wrapper.get('.collapse-toggle').trigger('click')
    await wrapper.get('.field-trip-type select').setValue('return')
    await flushPromises()
    expect(router.currentRoute.value.query.returnDates).toBe('2099-01-10')
  })

  it.each(['origins', 'destinations', 'dates', 'returnDates'])('keeps cleared %s empty when a draft reloads', async (field) => {
    const { wrapper, router } = await mountWithRouter(
      '/?origins=FRA&destinations=LHR&dates=2099-01-10&tripType=return&returnDates=2099-01-20&prefill=true',
    )
    const airport = field === 'origins' || field === 'destinations'
    const index = field === 'origins' || field === 'dates' ? 0 : 1
    if (airport) {
      await wrapper.findAll('.airport-chip')[index].trigger('click')
    } else {
      await wrapper.findAll('.date-range-trigger')[index].trigger('click')
      await wrapper.get('.selection-mode-button:last-of-type').trigger('click')
      await wrapper.get('button.calendar-day[aria-pressed=true]').trigger('click')
    }
    await flushPromises()

    const { wrapper: restored } = await mountWithRouter(router.currentRoute.value.fullPath)
    if (airport) {
      expect(restored.findAll('.airport-chip')).toHaveLength(1)
    } else {
      const picker = restored.findAll('.date-range-trigger')[index]
      expect(picker.text()).toContain('Select travel dates')
      await picker.trigger('click')
      expect(restored.find('button.calendar-day[aria-pressed=true]').exists()).toBe(false)
    }
    await restored.get('form').trigger('submit')
    expect(mockSearchFlightsRequest).not.toHaveBeenCalled()
    expect(restored.get('[role=alert]').text()).toContain('Select')
  })

  it('restores a removed airport to the current suggestions without another lookup', async () => {
    mockFetchAirportSuggestions.mockResolvedValue([{ code: 'DUB', name: 'Dublin', displayLabel: 'Dublin (DUB)' }])
    const { wrapper } = await mountWithRouter()
    const origin = wrapper.get('input[role=combobox]')
    await origin.setValue('dub')
    await vi.waitFor(() => expect(wrapper.get('#origin-suggestions').text()).toContain('No matching airports'))

    await origin.trigger('blur')
    await wrapper.get('.airport-chip').trigger('click')
    await origin.trigger('focus')
    expect(wrapper.get('#origin-suggestions [role=option]').text()).toBe('Dublin (DUB)')
    await origin.trigger('keydown', { key: 'Enter' })
    expect(wrapper.get('.airport-chip').text()).toContain('Dublin (DUB)')
    expect(mockFetchAirportSuggestions).toHaveBeenCalledOnce()
  })

  it.each(['unconfirmed', 'missing', 'identical'])('keeps the previous search when airports are %s', async (edit) => {
    const { wrapper } = await mountWithRouter('/?origins=AMS&destinations=DUB,AMS&dates=2099-01-10')
    await wrapper.get('.collapse-toggle').trigger('click')
    if (edit === 'unconfirmed') {
      await wrapper.findAll('input[role=combobox]')[1].setValue('LHR')
    } else {
      await wrapper.findAll('.airport-chip')[1].trigger('click')
      if (edit === 'missing') await wrapper.findAll('.airport-chip')[1].trigger('click')
    }

    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(mockSearchFlightsRequest).toHaveBeenCalledOnce()
    expect(wrapper.get('[role=alert]').text()).toContain('airport')
    expect(wrapper.findAll('.result-card')).toHaveLength(2)
  })

  it('does not resubmit a search on reload if the initial response was lost', async () => {
    mockSearchFlightsRequest.mockRejectedValue(new Error('Connection closed'))
    const { wrapper, router } = await mountWithRouter()
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(wrapper.text()).toContain('Connection closed')

    await mountWithRouter(router.currentRoute.value.fullPath)
    expect(mockSearchFlightsRequest).toHaveBeenCalledOnce()
  })

  it('keeps shared filters when the initial request fails and the traveler retries', async () => {
    mockSearchFlightsRequest.mockRejectedValueOnce(new Error('Offline'))
    const { wrapper, router } = await mountWithRouter('/?origins=DUB&destinations=AMS&dates=2099-01-10&airlines=KLM&direct=0&oneStop=1')
    expect(wrapper.text()).toContain('Offline')
    expect(router.currentRoute.value.query.prefill).toBe('true')
    expect(router.currentRoute.value.query.airlines).toBe('KLM')

    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(mockGetSearchSession.mock.calls[0][1]).toMatchObject({ airlines: ['KLM'], direct: false, oneStop: true })
    expect(router.currentRoute.value.query.airlines).toBe('KLM')
  })

  it('drops shared filters when the traveler edits the trip after an unsuccessful start', async () => {
    mockSearchFlightsRequest.mockRejectedValueOnce(new Error('Offline'))
    const { wrapper, router } = await mountWithRouter('/?origins=DUB&destinations=AMS&dates=2099-01-10&airlines=KLM&direct=0&oneStop=1')
    await wrapper.get('.swap-locations-button').trigger('click')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(mockGetSearchSession.mock.calls[0][1].airlines).toBeUndefined()
    expect(mockGetSearchSession.mock.calls[0][1]).toMatchObject({ direct: true, oneStop: false })
    expect(router.currentRoute.value.query.airlines).toBeUndefined()
    expect(router.currentRoute.value.query.oneStop).toBeUndefined()
  })

  it('retains explicit filters, selected legs and fare across empty accepted metadata', async () => {
    const initial = makeSession({ status: 'running' })
    initial.response.results = []
    initial.response.filters.providers = []
    initial.response.filters.airlines = []
    initial.response.filters.durationMinutes.max = 0
    mockSearchFlightsRequest.mockResolvedValue(initial)
    const { router } = await mountWithRouter(
      '/?origins=AMS&destinations=DUB&dates=2027-04-10&tripType=return&returnDates=2027-04-12&outboundLegId=out&outboundPriceOptionId=price&returnLegId=in&ranking=fastest&providers=KLM&airlines=KL&maxDuration=60',
    )
    expect(mockGetSearchSession).toHaveBeenCalledWith('search-1', expect.objectContaining({
      outboundLegId: 'out', outboundPriceOptionId: 'price', returnLegId: 'in', ranking: 'fastest',
      providers: ['KLM'], airlines: ['KL'], maxDuration: 60,
    }), expect.any(AbortSignal))
    expect(router.currentRoute.value.query.maxDuration).toBe('60')
  })

  it.each([true, false])('waits for pending navigation before updating the search URL (allowed: %s)', async allowed => {
    const search = Promise.withResolvers<SearchSessionResponse>()
    const destination = Promise.withResolvers<boolean>()
    mockSearchFlightsRequest.mockReturnValue(search.promise)
    const { router } = await mountWithRouter('/?origins=DUB&destinations=AMS&dates=2099-01-10')
    router.addRoute({ path: '/about', component: { template: '<main />' }, beforeEnter: () => destination.promise })

    const navigation = router.push('/about')
    await flushPromises()
    search.resolve(makeSession())
    await flushPromises()
    expect(router.currentRoute.value.query.prefill).toBe('true')

    destination.resolve(allowed)
    await navigation
    await flushPromises()
    expect(router.currentRoute.value.path).toBe(allowed ? '/about' : '/')
    expect(router.currentRoute.value.query.prefill).toBeUndefined()
    expect(mockSearchFlightsRequest).toHaveBeenCalledOnce()
  })

  it('keeps the form open if an airport is being typed when the search starts', async () => {
    const post = Promise.withResolvers<SearchSessionResponse>()
    mockSearchFlightsRequest.mockReturnValue(post.promise)
    const { wrapper } = await mountWithRouter()
    await wrapper.get('form').trigger('submit')
    await wrapper.get('input[role=combobox]').setValue('LGW')
    post.resolve(makeSession())
    await flushPromises()
    expect(wrapper.get('.collapse-toggle').attributes('aria-expanded')).toBe('true')
  })

  it('keeps results tied to the submitted route and trip type while editing', async () => {
    const post = Promise.withResolvers<SearchSessionResponse>()
    mockSearchFlightsRequest.mockReturnValue(post.promise)
    const { wrapper, router } = await mountWithRouter()
    await wrapper.get('form').trigger('submit')
    await wrapper.get('.swap-locations-button').trigger('click')
    await wrapper.get('.field-trip-type select').setValue('return')
    post.resolve(makeSession())
    await flushPromises()
    expect(router.currentRoute.value.query.prefill).toBe('true')
    expect(wrapper.find('.outbound-choice-button').exists()).toBe(false)
    expect(document.title).toContain('DUB to AMS')
    await wrapper.get('.collapse-toggle').trigger('click')
    expect(wrapper.get('.search-bar-wrap h2').text()).toContain('Dublin (DUB) to Amsterdam')
  })

  it('filters return combinations by a selected leg through the backend query', async () => {
    const session = makeSession()
    session.response.filters.providers.push({ value: 'FlightApi:Return Provider', count: 1 })
    mockGetSearchSession.mockResolvedValue(session)
    const { wrapper } = await mountWithRouter(
      '/?origins=AMS&destinations=DUB&dates=2099-06-01&tripType=return&returnDates=2099-06-10',
    )
    await wrapper.get('.outbound-choice-button').trigger('click')

    await vi.waitFor(() => {
      expect(mockGetSearchSession).toHaveBeenLastCalledWith('search-1', expect.objectContaining({
        direct: true,
        oneStop: false,
        twoPlusStop: false,
        outboundLegId: 'morning-leg',
        page: 1,
        pageSize: 100,
      }), expect.any(AbortSignal))
    })

    await wrapper.get('#filter-sources input').setValue(false)
    await wrapper.get('#filter-duration input').setValue('60')

    await vi.waitFor(() => {
      expect(mockGetSearchSession).toHaveBeenLastCalledWith('search-1', expect.objectContaining({
        outboundLegId: 'morning-leg',
        providers: ['FlightApi:Return Provider'],
        maxDuration: 60,
        page: 1,
        pageSize: 100,
      }), expect.any(AbortSignal))
    })
  })

  it('runs a search automatically when the route contains search params', async () => {
    await mountWithRouter('/?origins=DUB&destinations=AMS&dates=2026-05-15,2026-05-16,2026-05-17&adults=1')

    expect(mockSearchFlightsRequest).toHaveBeenCalledWith(expect.objectContaining({
      originAirports: ['DUB'],
      destinationAirports: ['AMS'],
      departureDates: ['2026-05-15', '2026-05-16', '2026-05-17'],
      adults: 1,
      cabinClass: 'economy',
    }), expect.any(AbortSignal))
    expect(mockGetSearchSession).toHaveBeenCalledWith('search-1', expect.objectContaining({
      direct: true,
      oneStop: false,
      twoPlusStop: false,
      page: 1,
      pageSize: 100,
    }), expect.any(AbortSignal))
  })

  it('hydrates an Explore handoff without searching until the traveler confirms', async () => {
    const { wrapper, router } = await mountWithRouter('/?origins=FRA&destinations=LHR&prefill=true')
    expect(wrapper.getComponent(FlightSearchBar).props()).toMatchObject({
      originAirports: [{ code: 'FRA' }],
      destinationAirports: [{ code: 'LHR' }],
    })
    expect(mockSearchFlightsRequest).not.toHaveBeenCalled()
    expect(router.currentRoute.value.query.prefill).toBe('true')
    expect(router.currentRoute.value.query.dates).toBe(getDefaultDepartureDates().join(','))

    await wrapper.get('form').trigger('submit')
    await flushPromises()

    expect(mockSearchFlightsRequest).toHaveBeenCalledOnce()
    expect(router.currentRoute.value.query.prefill).toBeUndefined()
  })

  it('removes the previous result count from the tab after a failed refresh until retry succeeds', async () => {
    mockGetSearchSession.mockResolvedValueOnce(makeSession())
      .mockRejectedValueOnce(Object.assign(new Error('Unavailable'), { status: 400 }))
      .mockResolvedValue(makeSession())
    const { wrapper } = await mountWithRouter('/?origins=AMS&destinations=DUB&dates=2099-01-10')
    expect(document.title).toContain('2 flights from AMS to DUB')
    await wrapper.findAll('#filter-stops input')[1].setValue(true)
    await vi.waitFor(() => expect(wrapper.get('#search-results-title').text()).toBe('Could not update results'))
    expect(document.title).toContain('Could not update results for AMS to DUB')
    await wrapper.get('.error-message button').trigger('click')
    await flushPromises()
    expect(document.title).toContain('2 flights from AMS to DUB')
    expect(mockSearchFlightsRequest).toHaveBeenCalledOnce()
  })

  it('keeps the previous page visible and retries a failed next page only on request', async () => {
    const first = makeSession()
    first.response.pagination.totalPages = 2
    mockSearchFlightsRequest.mockResolvedValue(first)
    mockGetSearchSession.mockResolvedValueOnce(first).mockRejectedValueOnce(new Error('Unavailable'))
    const { wrapper } = await mountWithRouter('/?origins=DUB&destinations=AMS&dates=2027-05-01')
    await wrapper.get('.load-more-button').trigger('click')
    await flushPromises()
    expect(wrapper.findAll('.result-card')).toHaveLength(2)
    expect(wrapper.find('.load-more-sentinel').exists()).toBe(false)
    expect(mockGetSearchSession).toHaveBeenCalledTimes(2)
    await wrapper.get('.load-more-status button').trigger('click')
    await flushPromises()
    expect(mockGetSearchSession.mock.calls[2][1].page).toBe(2)
    expect(wrapper.find('.load-more-status').exists()).toBe(false)
  })

  it('opens hidden edits for review when the previous search expires', async () => {
    const first = makeSession()
    first.response.pagination.totalPages = 2
    mockSearchFlightsRequest.mockResolvedValue(first)
    mockGetSearchSession.mockResolvedValueOnce(first).mockRejectedValueOnce(Object.assign(new Error('Missing'), { status: 404 }))
    const { wrapper } = await mountWithRouter('/?origins=DUB&destinations=AMS&dates=2099-01-10')
    await wrapper.get('.collapse-toggle').trigger('click')
    await wrapper.get('.swap-locations-button').trigger('click')
    await wrapper.get('.collapse-toggle').trigger('click')
    await wrapper.get('.load-more-button').trigger('click')
    await flushPromises()
    await wrapper.get('.error-message button').trigger('click')
    expect(mockSearchFlightsRequest).toHaveBeenCalledOnce()
    expect(wrapper.get('.collapse-toggle').attributes('aria-expanded')).toBe('true')
  })

  it.each([
    ['one-way', '&departureTime=60-720', { departureTime: [60, 720] }],
    ['return', '&tripType=return&returnDates=2099-01-20&outboundLegId=morning-leg&outboundPriceOptionId=p1&ranking=fastest',
      { outboundLegId: 'morning-leg', outboundPriceOptionId: 'p1', ranking: 'fastest' }],
  ] as const)('keeps explicit filters when restarting an expired %s search after reload', async (_, extra, expected) => {
    const { router } = await mountWithRouter(
      '/?origins=DUB&destinations=AMS&dates=2099-01-10&direct=0&oneStop=1&airlines=KLM&maxDuration=75' + extra,
    )
    mockGetSearchSession.mockRejectedValueOnce(Object.assign(new Error('Missing'), { status: 404 }))
    const { wrapper } = await mountWithRouter(router.currentRoute.value.fullPath)

    await wrapper.get('.error-message button').trigger('click')
    await flushPromises()
    expect(mockSearchFlightsRequest).toHaveBeenCalledTimes(2)
    expect(mockGetSearchSession.mock.calls.at(-1)?.[1]).toMatchObject({
      direct: false, oneStop: true, airlines: ['KLM'], maxDuration: 75, ...expected,
    })
  })

  it('retains filters if restarting an expired search from the form fails once', async () => {
    const first = makeSession()
    first.response.pagination.totalPages = 2
    mockSearchFlightsRequest.mockResolvedValueOnce(first).mockRejectedValueOnce(new Error('Offline')).mockResolvedValue(first)
    mockGetSearchSession.mockResolvedValue(first)
    const { wrapper } = await mountWithRouter()
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    await wrapper.get('#filter-duration input').setValue('75')
    await vi.waitFor(() => expect(mockGetSearchSession.mock.calls.at(-1)?.[1].maxDuration).toBe(75))

    mockGetSearchSession.mockRejectedValueOnce(Object.assign(new Error('Missing'), { status: 404 }))
    await wrapper.get('.load-more-button').trigger('click')
    await flushPromises()
    await wrapper.get('.error-message button').trigger('click')
    await flushPromises()
    expect(wrapper.get('.error-message').text()).toContain('Offline')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(mockGetSearchSession.mock.calls.at(-1)?.[1].maxDuration).toBe(75)
  })

  it('makes an expired result read-only and lets the traveler start a fresh search', async () => {
    mockGetSearchSession.mockRejectedValueOnce(Object.assign(new Error('Missing'), { status: 404 }))
    const { wrapper } = await mountWithRouter('/?origins=DUB&destinations=AMS&dates=2027-05-01')
    expect(wrapper.get('.error-message').text()).toContain('expired')
    expect(document.title).toContain('Search expired')
    expect(wrapper.get('.results-grid').attributes('inert')).toBeDefined()
    await wrapper.get('.error-message button').trigger('click')
    await flushPromises()
    expect(mockSearchFlightsRequest).toHaveBeenCalledTimes(2)
    expect(wrapper.get('.results-grid').attributes('inert')).toBeUndefined()
    expect(wrapper.find('.error-message').exists()).toBe(false)
  })

  it('ignores an in-flight polling response after a newer search starts', async () => {
    const oldPoll = Promise.withResolvers<SearchSessionResponse>()
    const newer = makeSession({ searchId: 'search-new' })
    newer.response.results[0].id = 'new-result'
    const stale = makeSession({ searchId: 'search-old' })
    stale.response.results[0].id = 'stale-result'

    mockSearchFlightsRequest
      .mockResolvedValueOnce(makeSession({ searchId: 'search-old', status: 'running' }))
      .mockResolvedValueOnce(newer)
    mockGetSearchSession.mockReturnValueOnce(oldPoll.promise).mockResolvedValueOnce(newer)

    const { wrapper } = await mountWithRouter()
    await wrapper.get('form').trigger('submit')
    await vi.waitFor(() => expect(mockGetSearchSession).toHaveBeenCalledWith(
      'search-old',
      expect.any(Object),
      expect.any(AbortSignal),
    ))
    const oldSessionSignal = mockGetSearchSession.mock.calls[0][2]
    await wrapper.get('.collapse-toggle').trigger('click')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(oldSessionSignal.aborted).toBe(true)
    expect(wrapper.getComponent(SearchResultCard).props('result').id).toBe('new-result')

    oldPoll.resolve(stale)
    await flushPromises()

    expect(wrapper.getComponent(SearchResultCard).props('result').id).toBe('new-result')
  })

  it('loads the next page automatically when the scroll sentinel is reached', async () => {
    const first = makeSession()
    first.response.pagination = { page: 1, pageSize: 100, totalResults: 220, totalPages: 3 }
    const second = makeSession()
    second.response.pagination = { ...first.response.pagination, page: 2 }
    second.response.results = [{ ...first.response.results[0], id: 'page-2-result' }]
    mockGetSearchSession.mockResolvedValueOnce(first).mockResolvedValueOnce(second)

    const { wrapper, router } = await mountWithRouter('/?origins=DUB&destinations=AMS&dates=2099-01-10')
    expect(mockGetSearchSession).toHaveBeenCalledWith('search-1', expect.objectContaining({
      page: 1,
      pageSize: 100,
    }), expect.any(AbortSignal))

    intersectionObserverCallbacks.at(-1)?.(
      [{ isIntersecting: true } as IntersectionObserverEntry],
      {} as IntersectionObserver,
    )

    await flushPromises()
    expect(mockGetSearchSession).toHaveBeenLastCalledWith('search-1', expect.objectContaining({
      page: 2,
      pageSize: 100,
    }), expect.any(AbortSignal))
    expect(wrapper.findAllComponents(SearchResultCard).map(card => card.props('result').id)).toContain('page-2-result')
    expect(wrapper.text()).toContain('Showing 3 of 220')
    expect(router.currentRoute.value.query.page).toBeUndefined()
  })

})
