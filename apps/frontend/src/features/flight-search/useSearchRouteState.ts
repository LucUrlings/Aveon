import { onBeforeUnmount, watch, type Ref } from 'vue'
import { onBeforeRouteLeave, useRoute, useRouter, type LocationQuery, type RouteLocationNormalized } from 'vue-router'
import { fetchAirportSuggestions } from './api'
import { normalizeAdultCount } from './passengers'
import type { AirportOption } from './types'
import type { ReturnRanking } from './returnRanking'
import type { useSearchDates } from './useSearchDates'
import type { useSearchFilters } from './useSearchFilters'
import {
  getQueryString,
  parseBooleanParam,
  parseCodeListParam,
  parseDateListParam,
  parseNumberParam,
  parseRangeParam,
  parseStringListParam,
  setBooleanParam,
  setListParam,
  setRangeParam,
} from './searchRoute'

type ReadonlyRef<T> = Readonly<Ref<T>>

type SearchRouteStateOptions = ReturnType<typeof useSearchDates> & ReturnType<typeof useSearchFilters> & {
  originAirports: Ref<AirportOption[]>
  destinationAirports: Ref<AirportOption[]>
  adults: Ref<number>
  cabinClass: Ref<string>
  selectedOutboundLegId: Ref<string | null>
  selectedReturnLegId: Ref<string | null>
  outboundPriceOptionId: Ref<string | null>
  returnRanking: Ref<ReturnRanking>
  searchId: ReadonlyRef<string | undefined>
  currentKey: () => string | null
  automaticStops: Ref<number | null>
  lastExecutedSearchKey: ReadonlyRef<string | null>
  search: (resumeId?: string) => void | Promise<void>
  onRouteApplied: (isDraft: boolean, fareChanged: boolean) => void
}

const sessionStorageKey = (key: string) => `aveon.search.session:${key}`

const getSavedSessionId = (key: string) => {
  try {
    return sessionStorage.getItem(sessionStorageKey(key)) ?? undefined
  } catch {
    return undefined
  }
}

const buildAirportOption = (code: string): AirportOption => ({
  code,
  name: null,
  displayLabel: code,
})

const getCabinClass = (query: LocationQuery) => {
  const cabin = getQueryString(query.cabinClass)?.trim().toLowerCase() || 'economy'
  return cabin === 'premium economy' || cabin === 'premiumeconomy' ? 'premium_economy' : cabin
}

export const useSearchRouteState = (options: SearchRouteStateOptions) => {
  const route = useRoute()
  const router = useRouter()
  let linkedSearchKey: string | null = null
  watch(options.searchId, id => {
    // Keep the last accepted session while a new submission is pending or rejected.
    const key = options.lastExecutedSearchKey.value
    if (!id || !key) return
    linkedSearchKey = key
    try {
      sessionStorage.setItem(sessionStorageKey(key), id)
    } catch {
      // A shared link can still start a fresh search when browser storage is disabled.
    }
  })
  let isReady = false
  let isSyncingRoute = false
  let disposed = false
  const airportLookupController = new AbortController()
  const airportOptionCache = new Map<string, AirportOption>()
  const pendingAirportLookups = new Map<string, Promise<AirportOption | null>>()

  const lookupAirport = (code: string) => {
    const cached = airportOptionCache.get(code)
    if (cached) return Promise.resolve(cached)
    const pending = pendingAirportLookups.get(code)
    if (pending) return pending

    const lookup = fetchAirportSuggestions(code, airportLookupController.signal, true)
      .then(matches => matches.find(airport => airport.code === code) ?? null)
      .catch(() => null)
      .then(airport => {
        pendingAirportLookups.delete(code)
        if (airport) airportOptionCache.set(code, airport)
        return airport
      })
    pendingAirportLookups.set(code, lookup)
    return lookup
  }

  const applyAirportCodes = (codes: string[], airports: Ref<AirportOption[]>) => {
    const existing = new Map(airports.value.map(airport => [airport.code, airport]))
    airports.value = codes.map(code => airportOptionCache.get(code) ?? existing.get(code) ?? buildAirportOption(code))
    const unresolvedCodes = codes.filter(code => !airportOptionCache.has(code) && !existing.get(code)?.name)
    if (unresolvedCodes.length === 0) return

    void Promise.all(unresolvedCodes.map(lookupAirport)).then(() => {
      if (disposed) return
      airports.value = airports.value.map(airport => airportOptionCache.get(airport.code) ?? airport)
    })
  }

  const applyUrlState = () => {
    const query = route.query
    const origins = parseCodeListParam(getQueryString(query.origins))
    const destinations = parseCodeListParam(getQueryString(query.destinations))
    const departureDates = parseDateListParam(getQueryString(query.dates))

    // Missing fields use the form defaults. Empty fields were cleared in a draft.
    if (query.origins !== undefined) applyAirportCodes(origins, options.originAirports)
    if (query.destinations !== undefined) applyAirportCodes(destinations, options.destinationAirports)
    if (query.dates !== undefined) {
      options.selectedDepartureDates.value = departureDates
      options.departureDateFrom.value = departureDates[0] ?? ''
      options.departureDateTo.value = departureDates.at(-1) ?? ''
    }

    options.tripType.value = getQueryString(query.tripType) === 'return' ? 'return' : 'oneWay'
    const returnDatesParam = options.tripType.value === 'return' ? query.returnDates : undefined
    const returnDates = parseDateListParam(getQueryString(returnDatesParam))
    const emptyReturnDate = returnDatesParam === undefined ? null : ''
    options.selectedReturnDates.value = returnDates
    options.returnDateFrom.value = returnDates[0] ?? emptyReturnDate
    options.returnDateTo.value = returnDates.at(-1) ?? emptyReturnDate
    options.adults.value = normalizeAdultCount(
      parseNumberParam(getQueryString(query.adults), 1),
    )
    options.cabinClass.value = getCabinClass(query)
    options.automaticStops.value = query.direct == null && query.oneStop == null && query.twoPlusStop == null ? 0 : null
    options.includeDirectFlights.value = parseBooleanParam(getQueryString(query.direct), true)
    options.includeOneStopFlights.value = parseBooleanParam(getQueryString(query.oneStop), false)
    options.includeTwoPlusStopFlights.value = parseBooleanParam(getQueryString(query.twoPlusStop), false)
    options.selectedProviders.value = parseStringListParam(getQueryString(query.providers))
    options.selectedAirlines.value = parseStringListParam(getQueryString(query.airlines))
    options.selectedDepartureAirports.value = parseCodeListParam(getQueryString(query.departureAirports))
    options.selectedArrivalAirports.value = parseCodeListParam(getQueryString(query.arrivalAirports))
    options.maxDurationMinutes.value = parseNumberParam(getQueryString(query.maxDuration), 0)
    options.departureTimeRange.value = parseRangeParam(getQueryString(query.departureTime), [0, 1439])
    options.arrivalTimeRange.value = parseRangeParam(getQueryString(query.arrivalTime), [0, 1439])
    options.returnDepartureTimeRange.value = parseRangeParam(getQueryString(query.returnDepartureTime), [0, 1439])
    options.returnArrivalTimeRange.value = parseRangeParam(getQueryString(query.returnArrivalTime), [0, 1439])
    const outbound = options.tripType.value === 'return' ? getQueryString(query.outboundLegId) : null
    const priceOption = outbound && getQueryString(query.outboundPriceOptionId)
    const fareChanged = outbound !== options.selectedOutboundLegId.value || priceOption !== options.outboundPriceOptionId.value
    options.selectedOutboundLegId.value = outbound
    options.selectedReturnLegId.value = outbound && getQueryString(query.returnLegId)
    options.outboundPriceOptionId.value = priceOption
    const ranking = getQueryString(query.ranking)
    options.returnRanking.value = ranking === 'fastest' || ranking === 'cheapest' ? ranking : 'best'

    // Form defaults must never turn an incomplete link into a paid search.
    linkedSearchKey = origins.length && destinations.length && departureDates.length ? options.currentKey() : null
    const isDraft = getQueryString(query.prefill) === 'true'
    options.onRouteApplied(isDraft, fareChanged)
    if (!isDraft && linkedSearchKey && linkedSearchKey !== options.lastExecutedSearchKey.value) {
      void options.search(getSavedSessionId(linkedSearchKey))
    }
  }

  // Keep filters through a failed start or restart, and discard them for an edited trip.
  const isPendingLinkedSearch = () => !options.lastExecutedSearchKey.value &&
    linkedSearchKey !== null && linkedSearchKey === options.currentKey()

  const buildQuery = () => {
    const query: Record<string, string> = {
      origins: options.originAirports.value.map(airport => airport.code).join(','),
      destinations: options.destinationAirports.value.map(airport => airport.code).join(','),
      dates: options.selectedDepartureDates.value.join(','),
    }
    if (options.tripType.value === 'return') {
      query.tripType = 'return'
      query.returnDates = options.selectedReturnDates.value.join(',')
    }
    query.adults = String(options.adults.value)
    if (options.cabinClass.value !== 'economy') query.cabinClass = options.cabinClass.value

    if (!options.lastExecutedSearchKey.value || options.currentKey() !== options.lastExecutedSearchKey.value) {
      query.prefill = 'true'
      if (!isPendingLinkedSearch()) return query
    }

    if (options.automaticStops.value === null) {
      // An explicit direct-only choice must survive a reload even if there are no direct flights.
      query.direct = options.includeDirectFlights.value ? '1' : '0'
      setBooleanParam(query, 'oneStop', options.includeOneStopFlights.value, false)
      setBooleanParam(query, 'twoPlusStop', options.includeTwoPlusStopFlights.value, false)
    }
    setListParam(query, 'providers', options.selectedProviders.value)
    setListParam(query, 'airlines', options.selectedAirlines.value)
    setListParam(query, 'departureAirports', options.selectedDepartureAirports.value)
    setListParam(query, 'arrivalAirports', options.selectedArrivalAirports.value)
    if (options.maxDurationMinutes.value > 0) query.maxDuration = String(options.maxDurationMinutes.value)
    setRangeParam(query, 'departureTime', options.departureTimeRange.value, [0, 1439])
    setRangeParam(query, 'arrivalTime', options.arrivalTimeRange.value, [0, 1439])

    if (options.selectedOutboundLegId.value) {
      setRangeParam(query, 'returnDepartureTime', options.returnDepartureTimeRange.value, [0, 1439])
      setRangeParam(query, 'returnArrivalTime', options.returnArrivalTimeRange.value, [0, 1439])
      query.outboundLegId = options.selectedOutboundLegId.value
      if (options.outboundPriceOptionId.value) query.outboundPriceOptionId = options.outboundPriceOptionId.value
      if (options.returnRanking.value !== 'best') query.ranking = options.returnRanking.value
      if (options.selectedReturnLegId.value) query.returnLegId = options.selectedReturnLegId.value
    }
    return query
  }

  // Replacing the query while the next page loads would cancel the navigation.
  let leavingFor: RouteLocationNormalized | undefined
  onBeforeRouteLeave(to => { leavingFor = to })

  const updateRouteState = async () => {
    if (!isReady || isSyncingRoute || leavingFor) return
    const query = buildQuery()
    isSyncingRoute = true
    try {
      await router.replace({ query })
    } finally {
      isSyncingRoute = false
      if (!disposed && JSON.stringify(query) !== JSON.stringify(buildQuery())) void updateRouteState()
    }
  }

  const resumeRouteSync = (to: RouteLocationNormalized) => {
    if (leavingFor !== to) return
    leavingFor = undefined
    void updateRouteState()
  }
  const removeAfterEach = router.afterEach((to, _, failure) => {
    if (failure) resumeRouteSync(to)
  })
  const removeOnError = router.onError((_, to) => resumeRouteSync(to))

  watch(buildQuery, updateRouteState)
  watch(
    // Hash-only navigation creates a new query object without changing the trip.
    () => JSON.stringify(route.query),
    () => {
      if (isSyncingRoute) return
      applyUrlState()
    },
  )

  const initialize = () => {
    applyUrlState()
    isReady = true
    void updateRouteState()
  }

  onBeforeUnmount(() => {
    disposed = true
    removeAfterEach()
    removeOnError()
    airportLookupController.abort()
  })

  return { initialize, isPendingLinkedSearch }
}
