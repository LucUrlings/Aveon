import type { components } from '../../api/generated'
import { serializeStringListParam } from './searchRoute'
import type {
  AirportOption,
  SearchFilterOptionCount,
  SearchFiltersMetadata,
  SearchMetadata,
  SearchPagination,
  SearchRequest,
  SearchResponse,
  SearchResultsQuery,
  SearchSessionResponse,
  SearchResult,
  SearchResultLeg,
  SearchResultPriceOption,
  SearchResultSegment,
} from './types'

type ApiAirportLookupResponse = components['schemas']['AirportLookupResponse']
type ApiAirportOption = components['schemas']['AirportOption']
type ApiSearchRequest = components['schemas']['SearchRequest']
type ApiSearchResponse = components['schemas']['SearchResponse']
type ApiSearchMetadata = components['schemas']['SearchMetadata']
type ApiSearchResult = components['schemas']['SearchResult']
type ApiSearchResultLeg = components['schemas']['SearchResultLeg']
type ApiSearchResultPrice = components['schemas']['SearchResultPrice']
type ApiSearchResultPriceOption = components['schemas']['SearchResultPriceOption']
type ApiSearchResultSegment = components['schemas']['SearchResultSegment']
type ApiSearchSessionResponse = components['schemas']['SearchSessionResponse']
type ApiSearchFilterOptionCount = components['schemas']['SearchFilterOptionCount']
type ApiSearchRangeMetadata = components['schemas']['SearchRangeMetadata']
type ApiSearchFiltersMetadata = components['schemas']['SearchFiltersMetadata']
type ApiSearchPagination = components['schemas']['SearchPagination']

const configuredApiBaseUrl = import.meta.env.VITE_API_BASE_URL?.trim()
const apiBaseUrl = configuredApiBaseUrl ? configuredApiBaseUrl.replace(/\/$/, '') : ''

const normalizeAirportOption = (airport: ApiAirportOption): AirportOption => ({
  code: airport.code ?? '',
  name: airport.name ?? null,
  displayLabel: airport.displayLabel ?? airport.code ?? '',
})

const normalizeSegment = (segment: ApiSearchResultSegment): SearchResultSegment => ({
  marketingCarrierName: segment.marketingCarrierName ?? 'Unknown airline',
  marketingCarrierCode: segment.marketingCarrierCode ?? '',
  flightNumber: segment.flightNumber ?? '',
  originAirport: segment.originAirport ?? '',
  destinationAirport: segment.destinationAirport ?? '',
  departureLocalTime: segment.departureLocalTime ?? '',
  arrivalLocalTime: segment.arrivalLocalTime ?? '',
  durationMinutes: segment.durationMinutes ?? 0,
})

const normalizeLeg = (leg: ApiSearchResultLeg): SearchResultLeg => ({
  id: leg.id ?? '',
  originAirport: leg.originAirport ?? '',
  destinationAirport: leg.destinationAirport ?? '',
  departureLocalTime: leg.departureLocalTime ?? '',
  arrivalLocalTime: leg.arrivalLocalTime ?? '',
  durationMinutes: leg.durationMinutes ?? 0,
  segments: (leg.segments ?? []).map(normalizeSegment),
})

const getBrowserMarket = () => {
  if (typeof navigator === 'undefined') return null

  const locale = navigator.language
  const market = locale.match(/-([A-Z]{2})\b/i)?.[1]
  return market?.toUpperCase() ?? null
}

const getBrowserLocale = () => {
  if (typeof navigator === 'undefined') return null

  const locale = navigator.language
  return /^[a-z]{2,3}-[A-Z]{2}$/i.test(locale) ? locale : null
}

// FlightAPI supplies Skyscanner transport deeplinks containing market and locale as
// path segments. A US market can make a carrier checkout default to USD even when
// the quoted fare is EUR, so replace only those trusted path segments.
export const normalizeBookingLink = (rawUrl: string) => {
  const market = getBrowserMarket()
  const locale = getBrowserLocale()
  if (!market || !locale) return rawUrl

  try {
    const url = new URL(rawUrl)
    if (url.hostname !== 'www.skyscanner.nl') return rawUrl

    const segments = url.pathname.split('/')
    const transportDeepLinkIndex = segments.indexOf('transport_deeplink')
    const versionIndex = transportDeepLinkIndex + 1
    const marketIndex = transportDeepLinkIndex + 2
    const localeIndex = transportDeepLinkIndex + 3

    if (transportDeepLinkIndex < 0 || !/^\d+(\.\d+)*$/.test(segments[versionIndex] ?? '')) {
      return rawUrl
    }

    segments[marketIndex] = market
    segments[localeIndex] = locale
    url.pathname = segments.join('/')
    return url.toString()
  } catch {
    return rawUrl
  }
}

const normalizePrice = (price: ApiSearchResultPrice | null | undefined) => {
  const amount = price?.amount
  const currency = price?.currency?.trim()
  if (typeof amount !== 'number' || !Number.isFinite(amount) || amount < 0 || !currency) return null
  return { amount, currency }
}

const normalizePriceOption = (option: ApiSearchResultPriceOption): SearchResultPriceOption | null => {
  const totalPrice = normalizePrice(option.totalPrice)
  if (!totalPrice) return null

  return {
    id: option.id ?? '',
    provider: option.provider ?? '',
    totalPrice,
    bookingLinks: (option.bookingLinks ?? [])
      .map((link) => ({
        label: link.label ?? '',
        url: normalizeBookingLink(link.url ?? ''),
        price: normalizePrice(link.price),
      }))
      .filter((link) => link.url),
  }
}

const normalizeResult = (result: ApiSearchResult): SearchResult => {
  const priceOptions = (result.priceOptions ?? [])
    .map(normalizePriceOption)
    .filter((option): option is SearchResultPriceOption => option !== null)

  return {
    id: result.id ?? '',
    isRoundTrip: result.isRoundTrip ?? false,
    isBundleOnly: result.isBundleOnly ?? false,
    legs: (result.legs ?? []).map(normalizeLeg),
    totalDurationMinutes: result.totalDurationMinutes ?? 0,
    priceOptions,
  }
}

const normalizeMetadata = (metadata: ApiSearchMetadata | null | undefined): SearchMetadata => ({
  searchCombinationCount: metadata?.searchCombinationCount ?? 0,
  providerResultCount: metadata?.providerResultCount ?? 0,
  returnedResultCount: metadata?.returnedResultCount ?? 0,
  returnedDirectFlightCount: metadata?.returnedDirectFlightCount ?? 0,
  returnedOneStopFlightCount: metadata?.returnedOneStopFlightCount ?? 0,
  returnedTwoPlusStopFlightCount: metadata?.returnedTwoPlusStopFlightCount ?? 0,
})

const normalizeFilterOptionCount = (option: ApiSearchFilterOptionCount): SearchFilterOptionCount => ({
  value: option.value ?? '',
  count: option.count ?? 0,
})

const normalizeRange = (range: ApiSearchRangeMetadata | null | undefined) => ({
  min: range?.min ?? 0,
  max: range?.max ?? 0,
})

const normalizeFilters = (filters: ApiSearchFiltersMetadata | null | undefined): SearchFiltersMetadata => ({
  providers: (filters?.providers ?? []).map(normalizeFilterOptionCount),
  airlines: (filters?.airlines ?? []).map(normalizeFilterOptionCount),
  departureAirports: (filters?.departureAirports ?? []).map(normalizeFilterOptionCount),
  arrivalAirports: (filters?.arrivalAirports ?? []).map(normalizeFilterOptionCount),
  durationMinutes: normalizeRange(filters?.durationMinutes),
  departureTimeMinutes: normalizeRange(filters?.departureTimeMinutes),
  arrivalTimeMinutes: normalizeRange(filters?.arrivalTimeMinutes),
  returnDepartureTimeMinutes: normalizeRange(filters?.returnDepartureTimeMinutes),
  returnArrivalTimeMinutes: normalizeRange(filters?.returnArrivalTimeMinutes),
  stops: {
    direct: filters?.stops?.direct ?? 0,
    oneStop: filters?.stops?.oneStop ?? 0,
    twoPlusStop: filters?.stops?.twoPlusStop ?? 0,
    minimumAvailableStops: filters?.stops?.minimumAvailableStops ?? null,
  },
})

const normalizePagination = (pagination: ApiSearchPagination | null | undefined, resultCount: number): SearchPagination => ({
  page: pagination?.page ?? 1,
  pageSize: pagination?.pageSize ?? resultCount,
  totalResults: pagination?.totalResults ?? resultCount,
  totalPages: pagination?.totalPages ?? (resultCount > 0 ? 1 : 0),
})

const normalizeSearchResponse = (response: ApiSearchResponse): SearchResponse => {
  const results = (response.results ?? [])
    .map(normalizeResult)
    .filter(result => result.priceOptions.length > 0)

  return {
    results,
    metadata: normalizeMetadata(response.metadata),
    filters: normalizeFilters(response.filters),
    pagination: normalizePagination(response.pagination, results.length),
  }
}

const normalizeSearchSessionResponse = (session: ApiSearchSessionResponse): SearchSessionResponse => {
  return {
    searchId: session.searchId ?? '',
    status: session.status ?? 'running',
    totalCombinations: session.totalCombinations ?? 0,
    completedCombinations: session.completedCombinations ?? 0,
    failedCombinations: session.failedCombinations ?? 0,
    failedOutboundCombinations: session.failedOutboundCombinations ?? 0,
    failedReturnCombinations: session.failedReturnCombinations ?? 0,
    failedRoundTripCombinations: session.failedRoundTripCombinations ?? 0,
    isTruncated: session.isTruncated ?? false,
    selectedOutbound: session.selectedOutbound ? normalizeResult(session.selectedOutbound) : null,
    response: normalizeSearchResponse(session.response ?? {}),
    errorMessage: session.errorMessage ?? null,
  }
}

const readErrorMessage = async (response: Response) => {
  const fallback = `HTTP ${response.status}`
  const contentType = response.headers.get('content-type') ?? ''

  if (contentType.includes('application/json') || contentType.includes('+json')) {
    const problem = await response.json().catch(() => null) as {
      title?: string
      detail?: string
      errors?: Record<string, string[]>
    } | null

    const validationMessage = problem?.errors
      ? Object.values(problem.errors).flat().filter(Boolean).join(' ')
      : ''

    return validationMessage || problem?.detail || problem?.title || fallback
  }

  const message = await response.text().catch(() => null)
  return message || fallback
}

export const fetchAirportSuggestions = async (query: string, signal?: AbortSignal, exact = false) => {
  const params = new URLSearchParams({ query })
  if (exact) params.set('exact', 'true')
  const res = await fetch(`${apiBaseUrl}/api/v1/airports?${params}`, { signal })
  if (!res.ok) {
    throw new Error(`Airport lookup failed with HTTP ${res.status}`)
  }

  const lookup = (await res.json()) as ApiAirportLookupResponse
  return (lookup.airports ?? []).map(normalizeAirportOption)
}

export const searchFlightsRequest = async (request: SearchRequest, signal?: AbortSignal) => {
  const res = await fetch(`${apiBaseUrl}/api/v1/search`, {
    method: 'POST',
    credentials: 'include',
    headers: {
      'Content-Type': 'application/json',
    },
    body: JSON.stringify(request satisfies ApiSearchRequest),
    signal,
  })

  if (!res.ok) {
    throw new Error(await readErrorMessage(res))
  }

  return normalizeSearchSessionResponse((await res.json()) as ApiSearchSessionResponse)
}

const buildResultsQueryParams = (query: SearchResultsQuery) => {
  const params = new URLSearchParams()

  if (query.direct !== undefined) {
    params.set('direct', query.direct ? 'true' : 'false')
  }

  if (query.oneStop !== undefined) {
    params.set('oneStop', query.oneStop ? 'true' : 'false')
  }

  if (query.twoPlusStop !== undefined) {
    params.set('twoPlusStop', query.twoPlusStop ? 'true' : 'false')
  }

  if (query.exactStops !== undefined) {
    params.set('exactStops', String(query.exactStops))
  }

  const setListParam = (key: string, values?: string[]) => {
    if (!values || values.length === 0) {
      return
    }

    params.set(key, serializeStringListParam(values))
  }

  setListParam('providers', query.providers)
  setListParam('airlines', query.airlines)
  setListParam('departureAirports', query.departureAirports)
  setListParam('arrivalAirports', query.arrivalAirports)

  if (query.maxDuration !== undefined) {
    params.set('maxDuration', String(query.maxDuration))
  }

  if (query.departureTime) {
    params.set('departureTime', `${query.departureTime[0]}-${query.departureTime[1]}`)
  }

  if (query.arrivalTime) {
    params.set('arrivalTime', `${query.arrivalTime[0]}-${query.arrivalTime[1]}`)
  }

  if (query.returnDepartureTime) {
    params.set('returnDepartureTime', `${query.returnDepartureTime[0]}-${query.returnDepartureTime[1]}`)
  }

  if (query.returnArrivalTime) {
    params.set('returnArrivalTime', `${query.returnArrivalTime[0]}-${query.returnArrivalTime[1]}`)
  }

  if (query.outboundLegId) {
    params.set('outboundLegId', query.outboundLegId)
  }

  if (query.outboundPriceOptionId) {
    params.set('outboundPriceOptionId', query.outboundPriceOptionId)
  }

  if (query.ranking) {
    params.set('ranking', query.ranking)
  }

  if (query.returnLegId) {
    params.set('returnLegId', query.returnLegId)
  }

  if (query.page !== undefined) {
    params.set('page', String(query.page))
  }

  if (query.pageSize !== undefined) {
    params.set('pageSize', String(query.pageSize))
  }

  return params
}

export const getSearchSession = async (searchId: string, query: SearchResultsQuery = {}, signal?: AbortSignal) => {
  const queryString = buildResultsQueryParams(query).toString()
  const url = queryString
    ? `${apiBaseUrl}/api/v1/search/${encodeURIComponent(searchId)}?${queryString}`
    : `${apiBaseUrl}/api/v1/search/${encodeURIComponent(searchId)}`

  const res = await fetch(url, {
    credentials: 'include',
    signal,
  })

  if (!res.ok) {
    const retryAfter = res.headers.get('retry-after')
    const retryAfterMs = retryAfter && !/^\d+$/.test(retryAfter)
      ? Date.parse(retryAfter) - Date.now()
      : Number(retryAfter) * 1000
    throw Object.assign(new Error(await readErrorMessage(res)), {
      status: res.status,
      retryAfterMs: Number.isFinite(retryAfterMs) ? Math.max(0, retryAfterMs) : 0,
    })
  }

  return normalizeSearchSessionResponse((await res.json()) as ApiSearchSessionResponse)
}
