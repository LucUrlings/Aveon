import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { useSearchSession } from '../../../src/features/flight-search/useSearchSession'
import type { SearchResult, SearchSessionResponse } from '../../../src/features/flight-search/types'

const { mockGetSearchSession, mockSearchFlightsRequest } = vi.hoisted(() => ({
  mockGetSearchSession: vi.fn(),
  mockSearchFlightsRequest: vi.fn(),
}))

vi.mock('../../../src/features/flight-search/api', () => ({
  getSearchSession: mockGetSearchSession,
  searchFlightsRequest: mockSearchFlightsRequest,
}))

const makeResult = (id: string, amount = 100): SearchResult => ({
  id,
  isRoundTrip: false,
  totalDurationMinutes: 90,
  legs: [{
    id: `${id}-leg`,
    originAirport: 'DUB',
    destinationAirport: 'AMS',
    departureLocalTime: '2026-08-07T09:00:00',
    arrivalLocalTime: '2026-08-07T10:30:00',
    durationMinutes: 90,
    segments: [],
  }],
  priceOptions: [{
    id: `${id}-fare`,
    provider: 'Test Air',
    totalPrice: { amount, currency: 'EUR' },
    bookingLinks: [],
  }],
})

const makeSession = (
  page: number,
  results: SearchResult[],
  totalPages = 2,
): SearchSessionResponse => ({
  searchId: 'search-1',
  status: 'completed',
  totalCombinations: 1,
  completedCombinations: 1,
  failedCombinations: 0,
  response: {
    results,
    metadata: {
      searchCombinationCount: 1,
      providerResultCount: results.length,
      returnedResultCount: results.length,
      returnedDirectFlightCount: results.length,
      returnedOneStopFlightCount: 0,
      returnedTwoPlusStopFlightCount: 0,
    },
    filters: {
      providers: [],
      airlines: [],
      departureAirports: [],
      arrivalAirports: [],
      durationMinutes: { min: 90, max: 90 },
      departureTimeMinutes: { min: 540, max: 540 },
      arrivalTimeMinutes: { min: 630, max: 630 },
      returnDepartureTimeMinutes: { min: 0, max: 0 },
      returnArrivalTimeMinutes: { min: 0, max: 0 },
      stops: { direct: results.length, oneStop: 0, twoPlusStop: 0 },
    },
    pagination: { page, pageSize: 2, totalResults: 3, totalPages },
  },
  errorMessage: null,
})

const createSessionState = (overrides: Partial<Parameters<typeof useSearchSession>[0]> = {}) => useSearchSession({
  buildQuery: () => ({ direct: true, pageSize: 2 }),
  buildRequest: () => ({
    originAirports: ['DUB'],
    destinationAirports: ['AMS'],
    departureDates: ['2026-08-07'],
    returnDates: [],
    adults: 1,
    cabinClass: 'economy',
  }),
  getSearchKey: () => 'request-key',
  validateRequest: () => null,
  onSearchReset: vi.fn(),
  onSearchAccepted: vi.fn(),
  ...overrides,
})

beforeEach(() => {
  vi.useFakeTimers()
  mockGetSearchSession.mockReset()
  mockSearchFlightsRequest.mockReset()
})

afterEach(() => {
  vi.useRealTimers()
})

describe('useSearchSession', () => {
  it('loads subsequent pages and merges results without duplicating matching IDs', async () => {
    const initial = makeSession(1, [makeResult('first'), makeResult('shared', 120)])
    const second = makeSession(2, [makeResult('shared', 95), makeResult('third')])
    mockSearchFlightsRequest.mockResolvedValue(initial)
    mockGetSearchSession.mockResolvedValueOnce(initial).mockResolvedValueOnce(second)
    const state = createSessionState()

    await state.search()
    await state.loadNextPage()

    expect(mockGetSearchSession).toHaveBeenLastCalledWith(
      'search-1',
      expect.objectContaining({ page: 2, pageSize: 2 }),
      expect.any(AbortSignal),
    )
    expect(state.loadedResults.value.map((result) => result.id)).toEqual(['first', 'shared', 'third'])
    expect(state.loadedResults.value.find((result) => result.id === 'shared')?.priceOptions[0].totalPrice.amount).toBe(95)
    expect(state.currentPage.value).toBe(2)
    expect(state.hasMoreResults.value).toBe(false)
  })

  it('does not start a request when validation fails', async () => {
    const state = createSessionState({ validateRequest: () => 'Choose a valid return date.' })

    await state.search()

    expect(state.formError.value).toBe('Choose a valid return date.')
    expect(mockSearchFlightsRequest).not.toHaveBeenCalled()
  })

  it('aborts an active search when disposed', () => {
    let signal: AbortSignal | undefined
    mockSearchFlightsRequest.mockImplementation((_request, requestSignal: AbortSignal) => {
      signal = requestSignal
      return new Promise(() => {})
    })
    const state = createSessionState()

    void state.search()
    state.dispose()

    expect(signal?.aborted).toBe(true)
  })

  it('resumes an existing session without submitting again and accepts it only once', async () => {
    const onSearchAccepted = vi.fn()
    const state = createSessionState({ onSearchAccepted, buildQuery: () => ({ outboundLegId: 'out' }) })
    mockGetSearchSession
      .mockResolvedValueOnce({ ...makeSession(1, []), status: 'running' })
      .mockResolvedValueOnce(makeSession(1, [makeResult('done')]))

    await state.search('search-1')
    expect(mockGetSearchSession).toHaveBeenCalledWith(
      'search-1', { outboundLegId: 'out', page: 1 }, expect.any(AbortSignal))
    expect(state.isPolling.value).toBe(true)
    await vi.advanceTimersByTimeAsync(1000)
    expect(mockSearchFlightsRequest).not.toHaveBeenCalled()
    expect(onSearchAccepted).toHaveBeenCalledTimes(1)
    expect(state.loadedResults.value[0].id).toBe('done')
    expect(state.isPolling.value).toBe(false)
  })

  it('uses the latest filters if they change while a saved search is loading', async () => {
    let direct = true
    const state = createSessionState({ buildQuery: () => ({ direct }) })
    mockGetSearchSession.mockResolvedValueOnce(makeSession(1, [makeResult('old')]))
      .mockResolvedValueOnce(makeSession(1, [makeResult('new')]))
    const loading = state.search('search-1')
    direct = false
    state.scheduleRefresh()
    await loading
    await vi.runAllTimersAsync()

    expect(state.loadedResults.value[0].id).toBe('new')
    expect(mockGetSearchSession).toHaveBeenLastCalledWith('search-1', { direct: false, page: 1 }, expect.any(AbortSignal))
    expect(mockSearchFlightsRequest).not.toHaveBeenCalled()
  })

  it('bounds transient poll retries, stops the spinner, then retries the same session manually', async () => {
    const state = createSessionState()
    const running = { ...makeSession(1, [makeResult('partial')]), status: 'running' }
    mockSearchFlightsRequest.mockResolvedValue(running)
    mockGetSearchSession.mockRejectedValue(Object.assign(new Error('Unavailable'), { status: 503 }))

    await state.search()
    await vi.advanceTimersByTimeAsync(60_000)
    expect(mockGetSearchSession).toHaveBeenCalledTimes(3)
    expect(state.isPolling.value).toBe(false)
    expect(state.canRetry.value).toBe(true)
    expect(state.error.value).toBe('Unavailable')
    expect(state.loadedResults.value[0].id).toBe('partial')

    mockGetSearchSession.mockResolvedValue(makeSession(1, [makeResult('final')]))
    await state.retry()
    expect(mockSearchFlightsRequest).toHaveBeenCalledTimes(1)
    expect(state.loadedResults.value[0].id).toBe('final')
    expect(state.error.value).toBeNull()
    expect(state.canRetry.value).toBe(false)
  })

  it('respects retry-after and cancels pending recovery on disposal', async () => {
    const state = createSessionState()
    mockGetSearchSession.mockRejectedValue(Object.assign(new Error('Wait'), { status: 429, retryAfterMs: 4000 }))
    await state.search('search-1')
    await vi.advanceTimersByTimeAsync(3999)
    expect(mockGetSearchSession).toHaveBeenCalledTimes(1)
    await vi.advanceTimersByTimeAsync(1)
    expect(mockGetSearchSession).toHaveBeenCalledTimes(2)
    state.dispose()
    await vi.runAllTimersAsync()
    expect(mockGetSearchSession).toHaveBeenCalledTimes(2)
  })

  it('does not present an interrupted first poll as a completed empty result', async () => {
    const state = createSessionState()
    mockSearchFlightsRequest.mockResolvedValue({ ...makeSession(1, []), status: 'running' })
    mockGetSearchSession.mockRejectedValue(new Error('Offline'))
    await state.search()
    await vi.runAllTimersAsync()
    expect(state.refreshFailed.value).toBe(true)
    expect(state.isPolling.value).toBe(false)
    expect(state.canRetry.value).toBe(true)
  })

  it.each([404, 410])('requires explicit restart for expired session status %s', async status => {
    const state = createSessionState()
    mockGetSearchSession.mockRejectedValueOnce(Object.assign(new Error('Not found'), { status }))
    await state.search('expired')
    state.scheduleRefresh()
    await state.retry()
    await vi.runAllTimersAsync()
    expect(state.isExpired.value).toBe(true)
    expect(state.error.value).toContain('expired')
    expect(state.canRetry.value).toBe(false)
    expect(state.loading.value).toBe(false)
    expect(mockGetSearchSession).toHaveBeenCalledTimes(1)
    expect(mockSearchFlightsRequest).not.toHaveBeenCalled()

    mockSearchFlightsRequest.mockResolvedValue(makeSession(1, []))
    mockGetSearchSession.mockResolvedValue(makeSession(1, [makeResult('new')]))
    await state.search()
    expect(state.isExpired.value).toBe(false)
    expect(state.loadedResults.value[0].id).toBe('new')
  })

  it('times out a stalled POST without duplicating paid work', async () => {
    const state = createSessionState()
    mockSearchFlightsRequest.mockImplementation(() => new Promise(() => {}))
    const pending = state.search()
    await vi.advanceTimersByTimeAsync(60_000)
    await pending
    expect(state.error.value).toContain('timed out')
    expect(state.loading.value).toBe(false)
    expect(mockSearchFlightsRequest).toHaveBeenCalledTimes(1)
    expect(mockSearchFlightsRequest.mock.calls[0][1].aborted).toBe(true)
  })

  it('recovers a timed-out filter refresh without polling the old query', async () => {
    let direct = true
    const state = createSessionState({ buildQuery: () => ({ direct }) })
    mockGetSearchSession
      .mockResolvedValueOnce({ ...makeSession(1, []), status: 'running' })
      .mockImplementationOnce(() => new Promise(() => {}))
      .mockResolvedValueOnce(makeSession(1, [makeResult('filtered')]))
    await state.search('search-1')
    state.scheduleRefresh()
    await vi.advanceTimersByTimeAsync(250)
    expect(mockGetSearchSession).toHaveBeenCalledTimes(1)

    direct = false
    state.scheduleRefresh()
    await vi.advanceTimersByTimeAsync(15_200)
    expect(mockGetSearchSession).toHaveBeenCalledTimes(2)
    expect(mockGetSearchSession.mock.calls[1][2].aborted).toBe(true)
    await vi.advanceTimersByTimeAsync(1000)
    expect(mockGetSearchSession).toHaveBeenLastCalledWith(
      'search-1', { direct: false, page: 1 }, expect.any(AbortSignal))
    expect(state.loadedResults.value[0].id).toBe('filtered')
    expect(state.isRefreshing.value).toBe(false)
    expect(state.isPolling.value).toBe(false)
  })

  it('does not re-arm infinite scrolling after a failed page until the user retries', async () => {
    const state = createSessionState()
    mockGetSearchSession
      .mockResolvedValueOnce(makeSession(1, [makeResult('one')]))
      .mockRejectedValueOnce(new Error('Offline'))
      .mockResolvedValueOnce(makeSession(2, [makeResult('two')]))
    await state.search('search-1')
    await state.loadNextPage()
    expect(state.hasMoreResults.value).toBe(false)
    expect(state.isLoadingMore.value).toBe(false)
    expect(state.canRetry.value).toBe(true)
    await state.loadNextPage()
    await vi.runAllTimersAsync()
    expect(mockGetSearchSession).toHaveBeenCalledTimes(2)
    await state.retry()
    expect(state.loadedResults.value.map(r => r.id)).toEqual(['one', 'two'])
    expect(state.currentPage.value).toBe(2)
  })

  it('cancels a page immediately when a new filter is selected and blocks appends until refreshed', async () => {
    let outboundLegId: string | undefined
    const state = createSessionState({ buildQuery: () => ({ outboundLegId }) })
    mockGetSearchSession
      .mockResolvedValueOnce(makeSession(1, [makeResult('old')]))
      .mockImplementationOnce(() => new Promise(() => {}))
      .mockRejectedValueOnce(Object.assign(new Error('Bad filter'), { status: 400 }))
      .mockResolvedValueOnce(makeSession(1, [makeResult('new')]))
    await state.search('search-1')
    const append = state.loadNextPage()
    outboundLegId = 'outbound'
    state.scheduleRefresh()
    expect(mockGetSearchSession.mock.calls[1][2].aborted).toBe(true)
    expect(state.isRefreshing.value).toBe(true)
    expect(state.loadedResults.value).toEqual([])
    await state.loadNextPage()
    await append
    await vi.advanceTimersByTimeAsync(200)
    expect(mockGetSearchSession).toHaveBeenCalledTimes(3)
    expect(state.refreshFailed.value).toBe(true)
    expect(state.isRefreshing.value).toBe(false)
    await state.retry()
    expect(state.loadedResults.value.map(r => r.id)).toEqual(['new'])
    expect(state.refreshFailed.value).toBe(false)
    expect(state.currentPage.value).toBe(1)
  })
})
