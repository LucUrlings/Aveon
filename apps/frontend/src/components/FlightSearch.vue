<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch, type Ref } from 'vue'
import FlightSearchBar from './flight-search/FlightSearchBar.vue'
import SearchFilters from './flight-search/SearchFilters.vue'
import SearchProgress from './flight-search/SearchProgress.vue'
import SearchResultsPanel from './flight-search/SearchResultsPanel.vue'
import { returnRankingOptions, type ReturnRanking } from '../features/flight-search/returnRanking'
import { useAirportPicker } from '../features/flight-search/useAirportPicker'
import { useSearchDates } from '../features/flight-search/useSearchDates'
import { useSearchFilters } from '../features/flight-search/useSearchFilters'
import { useSearchRouteState } from '../features/flight-search/useSearchRouteState'
import { useSearchSession } from '../features/flight-search/useSearchSession'
import { buildSearchRequestKey, getExplicitSelection, uniqueIgnoreCase } from '../features/flight-search/searchRoute'
import {
  cabinOptions,
  type AirportOption,
  type SearchFilterOptionCount,
  type SearchRequest,
  type SearchResult,
  type SearchResultsQuery,
} from '../features/flight-search/types'

const MAX_DEPARTURE_RANGE_DAYS = 10
const DEFAULT_PAGE_SIZE = 100

const originPicker = useAirportPicker([
  { code: 'DUB', name: 'Dublin', displayLabel: 'Dublin (DUB)' },
])
const destinationPicker = useAirportPicker([
  { code: 'AMS', name: 'Amsterdam Schiphol', displayLabel: 'Amsterdam Schiphol (AMS)' },
])
const originInput = originPicker.input
const destinationInput = destinationPicker.input
const originAirports = originPicker.airports
const destinationAirports = destinationPicker.airports

const adults = ref(1)
const cabinClass = ref('economy')

const originSuggestions = originPicker.suggestions
const destinationSuggestions = destinationPicker.suggestions
const originSuggestionsLoading = originPicker.suggestionsLoading
const destinationSuggestionsLoading = destinationPicker.suggestionsLoading
const originSuggestionsError = originPicker.suggestionsError
const destinationSuggestionsError = destinationPicker.suggestionsError
const originHasSearchedSuggestions = originPicker.hasSearchedSuggestions
const destinationHasSearchedSuggestions = destinationPicker.hasSearchedSuggestions

const expandedResultIds = ref<string[]>([])
const isSearchCollapsed = ref(false)

const searchFilters = useSearchFilters()
const {
  includeDirectFlights,
  includeOneStopFlights,
  includeTwoPlusStopFlights,
  selectedProviders,
  selectedAirlines,
  selectedDepartureAirports,
  selectedArrivalAirports,
  maxDurationMinutes,
  departureTimeRange,
  arrivalTimeRange,
  returnDepartureTimeRange,
  returnArrivalTimeRange,
} = searchFilters
const selectedOutboundLegId = ref<string | null>(null)
const outboundPriceOptionId = ref<string | null>(null)
const selectedOutboundResult = ref<SearchResult | null>(null)
const selectedReturnLegId = ref<string | null>(null)
const returnRanking = ref<ReturnRanking>('best')
const resultTripType = ref<'oneWay' | 'return'>('oneWay')
const compactSearchSummary = ref('')
const resultRoute = ref('')
const searchDates = useSearchDates()
const {
  tripType,
  departureDateFrom,
  departureDateTo,
  selectedDepartureDates,
  returnDateFrom,
  returnDateTo,
  selectedReturnDates,
} = searchDates
// Start with direct flights. A manual stop selection turns off automatic changes.
const automaticStops = ref<number | null>(0)
const automaticExactStops = computed(() => automaticStops.value && automaticStops.value >= 2 ? automaticStops.value : null)

const validationError = computed(() => {
  if (originInput.value.trim() || destinationInput.value.trim()) {
    return 'Select an airport from the suggestions or clear the text before searching.'
  }
  if (!selectedDepartureDates.value.length) return 'Select at least one departure date.'
  if (tripType.value === 'return' && !selectedDepartureDates.value.some(departure =>
    selectedReturnDates.value.some(date => date >= departure))) {
    return 'Select at least one return date on or after a departure date.'
  }
  if (!searchCombinationCount.value) return 'Select different origin and destination airports.'
  return null
})

const sessionState = useSearchSession({
  buildQuery: () => buildSearchResultsQuery(),
  buildRequest: (): SearchRequest => ({
    originAirports: originAirports.value.map((airport) => airport.code),
    destinationAirports: destinationAirports.value.map((airport) => airport.code),
    departureDates: [...selectedDepartureDates.value],
    returnDates: tripType.value === 'return' ? [...selectedReturnDates.value] : [],
    adults: adults.value,
    cabinClass: cabinClass.value,
  }),
  getSearchKey: () => getCurrentSearchRequestKey(),
  validateRequest: () => validationError.value,
  onSearchReset: () => {
    expandedResultIds.value = []
    resultTripType.value = tripType.value
    compactSearchSummary.value = draftSummary.value
    resultRoute.value = `${uniqueAirportCodes(originAirports.value).join(', ')} to ${uniqueAirportCodes(destinationAirports.value).join(', ')}`
    isSearchCollapsed.value = false
    selectedOutboundResult.value = null
  },
  onSearchAccepted: () => {
    isSearchCollapsed.value = draftMatchesSearch.value
  },
})
const {
  loading,
  formError,
  error,
  response,
  searchSession,
  loadedResults,
  currentPage,
  isLoadingMore,
  isPolling,
  isRefreshing,
  refreshFailed,
  canRetry,
  canRetryPage,
  retry,
  isExpired,
  hasMoreResults,
  lastExecutedSearchKey,
  search: searchFlights,
  scheduleRefresh: scheduleSearchSessionRefresh,
  loadNextPage,
  dispose: disposeSearchSession,
} = sessionState

const getCurrentSearchRequestKey = () => {
  const origins = uniqueAirportCodes(originAirports.value)
  const destinations = uniqueAirportCodes(destinationAirports.value)
  const dates = selectedDepartureDates.value

  if (origins.length === 0 || destinations.length === 0 || dates.length === 0) {
    return null
  }

  return buildSearchRequestKey(
    origins,
    destinations,
    dates,
    tripType.value,
    tripType.value === 'return' ? selectedReturnDates.value : [],
    adults.value,
    cabinClass.value,
  )
}

const draftMatchesSearch = computed(() =>
  !originInput.value.trim() && !destinationInput.value.trim() && lastExecutedSearchKey.value === getCurrentSearchRequestKey())

// Keep filters usable during refreshes, but only for the leg they describe.
const filterOutboundLegId = ref<string | null>(null)
const filters = computed(() => filterOutboundLegId.value === selectedOutboundLegId.value ? response.value?.filters : undefined)
// Keep saved values last so their checkbox stays checked even if the provider changes case.
const filterChoices = (options: SearchFilterOptionCount[] = [], selected: string[]) =>
  uniqueIgnoreCase([...options.map(option => option.value), ...selected])
const providerFilters = computed(() => filterChoices(filters.value?.providers, selectedProviders.value))
const airlineFilters = computed(() => filterChoices(filters.value?.airlines, selectedAirlines.value))
const departureAirportFilters = computed(() => filterChoices(filters.value?.departureAirports, selectedDepartureAirports.value))
const arrivalAirportFilters = computed(() => filterChoices(filters.value?.arrivalAirports, selectedArrivalAirports.value))
const availableMaxDurationMinutes = computed(() => filters.value?.durationMinutes.max ?? 0)

const { initialize: initializeRouteState, isPendingLinkedSearch } = useSearchRouteState({
  originAirports,
  destinationAirports,
  ...searchDates,
  ...searchFilters,
  adults,
  cabinClass,
  selectedOutboundLegId,
  selectedReturnLegId,
  outboundPriceOptionId,
  returnRanking,
  searchId: computed(() => searchSession.value?.searchId),
  currentKey: getCurrentSearchRequestKey,
  automaticStops,
  lastExecutedSearchKey,
  search: searchFlights,
  onRouteApplied: (isDraft, fareChanged) => {
    // Text left in an airport picker belongs to the previous draft.
    originInput.value = ''
    destinationInput.value = ''
    if (isDraft) sessionState.resetSession()
    else if (fareChanged) {
      // Back can restore a different seller for the same flight.
      selectedOutboundResult.value = null
      if (searchSession.value) searchSession.value.selectedOutbound = null
    }
  },
})
const returnRankingLabel = computed(() => returnRankingOptions.find(
  (option) => option.value === returnRanking.value,
)?.label ?? 'Recommended')
const selectedOutboundSummaryResult = computed<SearchResult | null>(() => {
  if (!selectedOutboundLegId.value) {
    return null
  }

  const session = searchSession.value
  const outbound = session?.selectedOutbound ?? (session?.errorMessage ? null : selectedOutboundResult.value)
  return outbound?.legs[0]?.id === selectedOutboundLegId.value ? outbound : null
})
const paginationSummary = computed(() => {
  const total = response.value?.pagination.totalResults
  const count = loadedResults.value.length
  return total && count ? `Showing ${count} of ${total}` : 'No results'
})

const loadedStopCounts = computed(() => {
  const counts = {
    direct: 0,
    oneStop: 0,
    twoPlusStop: 0,
  }

  const filterLegIndex = selectedOutboundLegId.value ? 1 : 0
  for (const result of loadedResults.value) {
    const stops = Math.max((result.legs[filterLegIndex]?.segments.length ?? 1) - 1, 0)

    if (stops <= 0) {
      counts.direct += 1
    } else if (stops === 1) {
      counts.oneStop += 1
    } else {
      counts.twoPlusStop += 1
    }
  }

  return counts
})

const displayedStopCounts = computed(() => {
  const stops = filters.value?.stops ?? { direct: 0, oneStop: 0, twoPlusStop: 0 }
  return {
    ...stops,
    twoPlusStop: automaticExactStops.value !== null
      ? response.value?.pagination.totalResults ?? 0
      : stops.twoPlusStop,
  }
})

const draftSummary = computed(() => {
  const origins = originAirports.value.map((airport) => airport.name ? `${airport.name} (${airport.code})` : airport.code).join(', ')
  const destinations = destinationAirports.value.map((airport) => airport.name ? `${airport.name} (${airport.code})` : airport.code).join(', ')
  const dateSummary = selectedDepartureDates.value.join(', ')
  const returnSummary = tripType.value === 'return' && selectedReturnDates.value.length > 0
    ? ` returning ${selectedReturnDates.value.join(', ')}`
    : ''
  return `${origins} to ${destinations} on ${dateSummary}${returnSummary}`
})

const uniqueAirportCodes = (airports: AirportOption[]) =>
  [...new Set(airports.map((airport) => airport.code.trim().toUpperCase()).filter(Boolean))]

const pageTitle = computed(() => {
  const routeSummary = resultRoute.value

  if (isExpired.value) return `Aveon · Search expired · ${routeSummary}`
  if (refreshFailed.value) return `Aveon · Could not update results for ${routeSummary}`

  if ((isPolling.value || isRefreshing.value) && routeSummary) {
    return `Aveon · Searching ${routeSummary}`
  }

  if (response.value && routeSummary) {
    return `Aveon · ${response.value.pagination.totalResults} flights from ${routeSummary}`
  }

  return 'Aveon · Flexible flight search across airports and dates'
})

const searchCombinationCount = computed(() => {
  const origins = uniqueAirportCodes(originAirports.value)
  const destinations = uniqueAirportCodes(destinationAirports.value)
  const departureDates = [...new Set(selectedDepartureDates.value)]
  const departureDateCount = departureDates.length

  if (origins.length === 0 || destinations.length === 0 || departureDateCount <= 0) {
    return 0
  }

  const routeCombinationCount = origins.reduce((count, origin) => (
    count + destinations.filter((destination) => destination !== origin).length
  ), 0)

  if (tripType.value !== 'return') {
    return routeCombinationCount * departureDateCount
  }

  const returnDates = [...new Set(selectedReturnDates.value)]
  const validRoundTripPairCount = departureDates.reduce((count, departureDate) => (
    count + returnDates.filter((returnDate) => returnDate >= departureDate).length
  ), 0)

  return routeCombinationCount * (
    departureDates.filter(date => returnDates.some(other => other >= date)).length +
    returnDates.filter(date => departureDates.some(other => other <= date)).length +
    validRoundTripPairCount
  )
})

// Empty selections mean "all", including options that arrive on a later poll.
const selectionModel = (selected: Ref<string[]>, available: Readonly<Ref<string[]>>) => computed({
  get: () => selected.value.length ? selected.value : [...available.value],
  set: (items: string[]) => { selected.value = getExplicitSelection(items, available.value) },
})
const visibleProviders = selectionModel(selectedProviders, providerFilters)
const visibleAirlines = selectionModel(selectedAirlines, airlineFilters)
const visibleDepartures = selectionModel(selectedDepartureAirports, departureAirportFilters)
const visibleArrivals = selectionModel(selectedArrivalAirports, arrivalAirportFilters)

const timeFilter = ([start, end]: [number, number]): [number, number] | undefined =>
  start !== 0 || end < 1439 ? [start, end] : undefined

const buildSearchResultsQuery = (): SearchResultsQuery => {
  const query: SearchResultsQuery = {
    direct: includeDirectFlights.value,
    oneStop: includeOneStopFlights.value,
    twoPlusStop: includeTwoPlusStopFlights.value,
    pageSize: DEFAULT_PAGE_SIZE,
  }

  if (automaticExactStops.value !== null) {
    query.exactStops = automaticExactStops.value
  }

  if (selectedProviders.value.length) query.providers = selectedProviders.value
  if (selectedAirlines.value.length) query.airlines = selectedAirlines.value
  if (selectedDepartureAirports.value.length) query.departureAirports = selectedDepartureAirports.value
  if (selectedArrivalAirports.value.length) query.arrivalAirports = selectedArrivalAirports.value
  if (maxDurationMinutes.value > 0) query.maxDuration = maxDurationMinutes.value

  if (!selectedOutboundLegId.value) {
    query.departureTime = timeFilter(departureTimeRange.value)
    query.arrivalTime = timeFilter(arrivalTimeRange.value)
  } else if (resultTripType.value === 'return') {
    query.returnDepartureTime = timeFilter(returnDepartureTimeRange.value)
    query.returnArrivalTime = timeFilter(returnArrivalTimeRange.value)
    query.outboundLegId = selectedOutboundLegId.value
    query.ranking = returnRanking.value
    if (outboundPriceOptionId.value) query.outboundPriceOptionId = outboundPriceOptionId.value
    if (selectedReturnLegId.value) query.returnLegId = selectedReturnLegId.value
  }

  return query
}

// Back can restore automatic stops without changing the current direct-only query.
watch(
  [response, () => automaticStops.value !== null],
  ([nextResponse, automatic], [previousResponse]) => {
    if (nextResponse !== previousResponse) filterOutboundLegId.value = selectedOutboundLegId.value
    const minimumStops = filters.value?.stops.minimumAvailableStops
    if (searchSession.value?.status === 'running' || !automatic || minimumStops == null) return

    automaticStops.value = minimumStops
    includeDirectFlights.value = minimumStops === 0
    includeOneStopFlights.value = minimumStops === 1
    includeTwoPlusStopFlights.value = minimumStops >= 2
  },
  { immediate: true },
)

watch(
  [includeDirectFlights, includeOneStopFlights, includeTwoPlusStopFlights],
  ([direct, oneStop, twoPlusStop]) => {
    const stops = automaticStops.value
    if (stops !== null && (direct !== (stops === 0) || oneStop !== (stops === 1) || twoPlusStop !== (stops >= 2))) {
      automaticStops.value = null
    }
  },
)

watch(buildSearchResultsQuery, scheduleSearchSessionRefresh, { deep: true })

watch(
  pageTitle,
  (value) => {
    document.title = value
  },
  { immediate: true },
)

onMounted(initializeRouteState)
onBeforeUnmount(disposeSearchSession)

const toggleExpanded = (resultId: string) => {
  if (expandedResultIds.value.includes(resultId)) {
    expandedResultIds.value = expandedResultIds.value.filter((id) => id !== resultId)
    return
  }

  expandedResultIds.value = [...expandedResultIds.value, resultId]
}

const resetFiltersForResultStage = (resetStops = true) => {
  if (resetStops) {
    automaticStops.value = 0
    includeDirectFlights.value = true
    includeOneStopFlights.value = false
    includeTwoPlusStopFlights.value = false
  }
  selectedProviders.value = []
  selectedAirlines.value = []
  selectedDepartureAirports.value = []
  selectedArrivalAirports.value = []
  maxDurationMinutes.value = 0
  departureTimeRange.value = [0, 1439]
  arrivalTimeRange.value = [0, 1439]
  returnDepartureTimeRange.value = [0, 1439]
  returnArrivalTimeRange.value = [0, 1439]
}

const toggleLegFilter = ({ legId, legIndex }: { legId: string; legIndex: number }) => {
  if (legIndex === 0) {
    const isClearingSelection = selectedOutboundLegId.value === legId
    const hasSellerFilter = selectedProviders.value.length > 0
    resetFiltersForResultStage()
    selectedOutboundLegId.value = isClearingSelection ? null : legId
    selectedReturnLegId.value = null
    returnRanking.value = 'best'
    selectedOutboundResult.value = isClearingSelection
      ? null
      : loadedResults.value.find((result) => result.legs[0]?.id === legId) ?? null
    const outbound = selectedOutboundResult.value
    // A round-trip preview can arrive before the flight's one-way fares.
    outboundPriceOptionId.value = outbound?.isBundleOnly && !hasSellerFilter
      ? null
      : outbound?.priceOptions[0]?.id ?? null
    return
  }

  selectedReturnLegId.value = selectedReturnLegId.value === legId ? null : legId
}

const clearLegFilters = () => {
  if (selectedOutboundLegId.value || selectedReturnLegId.value) resetFiltersForResultStage()
  selectedOutboundLegId.value = null
  outboundPriceOptionId.value = null
  selectedOutboundResult.value = null
  selectedReturnLegId.value = null
  returnRanking.value = 'best'
}

const submitSearch = () => {
  const restarting = isExpired.value && draftMatchesSearch.value
  if (!validationError.value && !isPendingLinkedSearch() && !restarting) {
    if (selectedOutboundLegId.value) clearLegFilters()
    else resetFiltersForResultStage(!draftMatchesSearch.value || automaticStops.value !== null)
  }
  return searchFlights()
}

const updateReturnRanking = (ranking: ReturnRanking) => {
  returnRanking.value = ranking
}

const removeOriginAirport = originPicker.removeAirport
const removeDestinationAirport = destinationPicker.removeAirport
const addOriginAirport = originPicker.addAirport
const addDestinationAirport = destinationPicker.addAirport
const confirmOriginInput = originPicker.confirmInput
const confirmDestinationInput = destinationPicker.confirmInput
const swapLocations = () => {
  const previousOriginAirports = [...originAirports.value]
  const previousDestinationAirports = [...destinationAirports.value]
  const previousOriginInput = originInput.value
  const previousDestinationInput = destinationInput.value

  originAirports.value = previousDestinationAirports
  destinationAirports.value = previousOriginAirports
  originInput.value = previousDestinationInput
  destinationInput.value = previousOriginInput
}

</script>

<template>
  <main id="main-content" class="search-page" tabindex="-1">
    <section class="hero-panel">
      <div class="hero-copy">
        <div class="hero-heading">
          <h1>Flight discovery across nearby airports</h1>
          <p class="lead">
            Compare grouped fares, expand flexible dates, and refine results without leaving the page.
          </p>
        </div>
      </div>
    </section>

    <div class="search-bar-wrap">
      <FlightSearchBar
        v-model:origin-input="originInput"
        v-model:destination-input="destinationInput"
        v-model:origin-airports="originAirports"
        v-model:destination-airports="destinationAirports"
        v-model:trip-type="tripType"
        v-model:departure-date-from="departureDateFrom"
        v-model:departure-date-to="departureDateTo"
        v-model:selected-departure-dates="selectedDepartureDates"
        v-model:return-date-from="returnDateFrom"
        v-model:return-date-to="returnDateTo"
        v-model:selected-return-dates="selectedReturnDates"
        v-model:adults="adults"
        v-model:cabin-class="cabinClass"
        :response-exists="Boolean(response)"
        :is-collapsed="isSearchCollapsed"
        :compact-summary="compactSearchSummary"
        :search-combination-count="searchCombinationCount"
        :max-departure-range-days="MAX_DEPARTURE_RANGE_DAYS"
        :loading="loading"
        :origin-suggestions="originSuggestions"
        :destination-suggestions="destinationSuggestions"
        :origin-suggestions-loading="originSuggestionsLoading"
        :destination-suggestions-loading="destinationSuggestionsLoading"
        :origin-suggestions-error="originSuggestionsError"
        :destination-suggestions-error="destinationSuggestionsError"
        :origin-has-searched-suggestions="originHasSearchedSuggestions"
        :destination-has-searched-suggestions="destinationHasSearchedSuggestions"
        :cabin-options="cabinOptions"
        @submit="submitSearch"
        @toggle-collapse="isSearchCollapsed = !isSearchCollapsed"
        @confirm-origin-input="confirmOriginInput"
        @confirm-destination-input="confirmDestinationInput"
        @remove-origin-airport="removeOriginAirport"
        @remove-destination-airport="removeDestinationAirport"
        @swap-locations="swapLocations"
        @add-origin-airport="addOriginAirport"
        @add-destination-airport="addDestinationAirport"
      />
    </div>

    <p v-if="formError && validationError && !isSearchCollapsed" class="error-message" role="alert">{{ validationError }}</p>
    <p v-if="error && !canRetryPage" class="error-message" role="alert">
      {{ error }}
      <button v-if="canRetry" type="button" @click="retry">Retry</button>
      <button v-else-if="isExpired && draftMatchesSearch" type="button" @click="submitSearch">Search again</button>
      <button v-else-if="isExpired && isSearchCollapsed" type="button" @click="isSearchCollapsed = false">Edit search</button>
    </p>
    <p v-if="searchSession?.status === 'completed' && searchSession.failedCombinations" class="error-message warning" role="status">
      Results may be incomplete. {{ searchSession.failedCombinations }} of {{ searchSession.totalCombinations }} searches failed.
      <template v-if="searchSession.failedOutboundCombinations">{{ searchSession.failedOutboundCombinations }} outbound.</template>
      <template v-if="searchSession.failedReturnCombinations">{{ searchSession.failedReturnCombinations }} return.</template>
      <template v-if="searchSession.failedRoundTripCombinations">{{ searchSession.failedRoundTripCombinations }} round trip.</template>
    </p>
    <p v-if="searchSession?.isTruncated" class="error-message warning" role="status">
      This search reached the fare limit. Narrow the dates or airports to see more options.
    </p>

    <Transition name="progress-shell">
      <SearchProgress v-if="isPolling && searchSession" :session="searchSession" />
    </Transition>

    <section class="results-grid" :inert="isExpired || undefined" :class="{ 'results-only': !response }">
      <SearchFilters
        v-if="response"
        :trip-type="resultTripType"
        :selected-outbound-leg-id="selectedOutboundLegId"
        :automatic-exact-stops="automaticExactStops"
        :stop-counts="displayedStopCounts"
        v-model:include-direct-flights="includeDirectFlights"
        v-model:include-one-stop-flights="includeOneStopFlights"
        v-model:include-two-plus-stop-flights="includeTwoPlusStopFlights"
        v-model:selected-providers="visibleProviders"
        v-model:selected-airlines="visibleAirlines"
        v-model:selected-departure-airports="visibleDepartures"
        v-model:selected-arrival-airports="visibleArrivals"
        v-model:departure-time-range="departureTimeRange"
        v-model:arrival-time-range="arrivalTimeRange"
        v-model:return-departure-time-range="returnDepartureTimeRange"
        v-model:return-arrival-time-range="returnArrivalTimeRange"
        v-model:max-duration-minutes="maxDurationMinutes"
        :available-max-duration-minutes="availableMaxDurationMinutes"
        :airline-filters="airlineFilters"
        :departure-airport-filters="departureAirportFilters"
        :arrival-airport-filters="arrivalAirportFilters"
        :provider-filters="providerFilters"
      />

      <SearchResultsPanel
        v-if="response"
        :trip-type="resultTripType"
        :response="response"
        :results="loadedResults"
        :is-polling="isPolling"
        :is-refreshing="isRefreshing"
        :refresh-failed="refreshFailed"
        :is-loading-more="isLoadingMore"
        :can-retry-page="canRetryPage"
        :selected-outbound-leg-id="selectedOutboundLegId"
        :selected-return-leg-id="selectedReturnLegId"
        :selected-outbound-summary-result="selectedOutboundSummaryResult"
        :selected-ranking="returnRanking"
        :ranking-label="returnRankingLabel"
        :expanded-result-ids="expandedResultIds"
        :current-page="currentPage"
        :has-more-results="hasMoreResults"
        :pagination-summary="paginationSummary"
        :loaded-stop-counts="loadedStopCounts"
        @clear-leg-filters="clearLegFilters"
        @select-ranking="updateReturnRanking"
        @toggle-expanded="toggleExpanded"
        @filter-leg="toggleLegFilter"
        @load-more="loadNextPage"
        @retry-page="retry"
      />
    </section>
  </main>
</template>

<style scoped src="./FlightSearch.css"></style>
