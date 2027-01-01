import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { fetchAirportSuggestions } from './api'
import type { AirportOption } from './types'

const isAbortError = (error: unknown) =>
  error instanceof Error && error.name === 'AbortError'

export const useAirportPicker = (initialAirports: AirportOption[]) => {
  const input = ref('')
  const airports = ref<AirportOption[]>([...initialAirports])
  const matches = ref<AirportOption[]>([])
  const suggestions = computed(() => matches.value.filter(airport =>
    !airports.value.some(selected => selected.code === airport.code)))
  const suggestionsLoading = ref(false)
  const suggestionsError = ref<string | null>(null)
  const hasSearchedSuggestions = ref(false)
  let requestId = 0
  let timer: number | null = null
  let controller: AbortController | null = null

  const addAirport = (airport: AirportOption) => {
    if (!airports.value.some((item) => item.code === airport.code)) {
      airports.value = [...airports.value, airport]
    }
    input.value = ''
    matches.value = []
  }

  const removeAirport = (code: string) => {
    airports.value = airports.value.filter((airport) => airport.code !== code)
  }

  const confirmInput = () => {
    const value = input.value.trim().toLowerCase()
    if (!value) {
      return
    }

    const match = suggestions.value.find((airport) =>
      airport.code.toLowerCase() === value || airport.displayLabel.toLowerCase() === value)
    if (match) {
      addAirport(match)
    }
  }

  watch(input, (query) => {
    requestId += 1
    const currentRequestId = requestId
    if (timer !== null) {
      window.clearTimeout(timer)
    }
    controller?.abort()
    matches.value = []
    suggestionsError.value = null
    hasSearchedSuggestions.value = false

    const trimmed = query.trim()
    if (trimmed.length < 2) {
      suggestionsLoading.value = false
      return
    }

    suggestionsLoading.value = true
    controller = new AbortController()
    const activeController = controller
    timer = window.setTimeout(async () => {
      timer = null
      try {
        const results = await fetchAirportSuggestions(trimmed, activeController.signal)
        if (currentRequestId === requestId) {
          matches.value = results
          hasSearchedSuggestions.value = true
        }
      } catch (error) {
        if (currentRequestId === requestId && !isAbortError(error)) {
          suggestionsError.value = 'Airport suggestions are unavailable. Try again.'
          hasSearchedSuggestions.value = true
        }
      } finally {
        if (currentRequestId === requestId) {
          suggestionsLoading.value = false
        }
      }
    }, 200)
  })

  onBeforeUnmount(() => {
    if (timer !== null) {
      window.clearTimeout(timer)
    }
    controller?.abort()
  })

  return {
    input,
    airports,
    suggestions,
    suggestionsLoading,
    suggestionsError,
    hasSearchedSuggestions,
    addAirport,
    removeAirport,
    confirmInput,
  }
}
