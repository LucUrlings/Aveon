<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue'
import type { AirportOption } from '../../features/flight-search/types'

const props = defineProps<{
  label: string
  inputAriaLabel: string
  suggestionsAriaLabel: string
  suggestionIdPrefix: string
  suggestions: AirportOption[]
  suggestionsLoading?: boolean
  suggestionsError?: string | null
  hasSearchedSuggestions?: boolean
  maxAirports?: number
}>()

const input = defineModel<string>('input', { required: true })
const airports = defineModel<AirportOption[]>('airports', { required: true })

const emit = defineEmits<{
  confirmInput: []
  removeAirport: [code: string]
  addAirport: [airport: AirportOption]
}>()

const activeIndex = ref(-1)
const listbox = ref<HTMLUListElement | null>(null)
const dismissed = ref(true)
const suggestionsId = `${props.suggestionIdPrefix}-suggestions`
const atLimit = computed(() => props.maxAirports !== undefined && airports.value.length >= props.maxAirports)
const suggestionsOpen = computed(() => !dismissed.value && input.value.trim().length >= 2 && Boolean(
  props.suggestions.length > 0 || props.suggestionsLoading || props.suggestionsError || props.hasSearchedSuggestions
))

const addAirport = (airport: AirportOption) => {
  if (!atLimit.value) emit('addAirport', airport)
}

const dismissSuggestions = () => {
  activeIndex.value = -1
  dismissed.value = true
}

watch(() => props.suggestions, (next, previous) => {
  const index = activeIndex.value
  if (next[index]?.code !== previous[index]?.code) activeIndex.value = -1
})

const handleKeydown = (event: KeyboardEvent) => {
  if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
    event.preventDefault()
    dismissed.value = false
    if (props.suggestions.length === 0) return
    if (event.key === 'ArrowDown') {
      activeIndex.value = (activeIndex.value + 1) % props.suggestions.length
    } else {
      activeIndex.value = activeIndex.value <= 0 ? props.suggestions.length - 1 : activeIndex.value - 1
    }
    void nextTick(() => listbox.value?.querySelector('[aria-selected="true"]')?.scrollIntoView?.({ block: 'nearest' }))
    return
  }

  if (event.key === 'Escape') {
    dismissSuggestions()
    return
  }

  if (event.key !== 'Enter') return

  event.preventDefault()
  const suggestion = props.suggestions[activeIndex.value]
  if (suggestion) addAirport(suggestion)
  else emit('confirmInput')
}
</script>

<template>
  <div class="field airport-group-field">
    <span>{{ label }}</span>
    <small v-if="maxAirports" class="airport-limit">Up to {{ maxAirports }} airport{{ maxAirports === 1 ? '' : 's' }}</small>
    <div class="airport-picker">
      <div class="airport-input-shell" :class="{ 'at-limit': atLimit }">
        <button
          v-for="airport in airports"
          :key="airport.code"
          type="button"
          class="airport-chip"
          :aria-label="`Remove ${airport.displayLabel} from ${label.toLowerCase()}`"
          :title="`Remove ${airport.displayLabel}`"
          @click="emit('removeAirport', airport.code)"
        >
          <span class="airport-chip-label">{{ airport.displayLabel }}</span>
          <span class="airport-chip-remove" aria-hidden="true">×</span>
        </button>
        <input
          v-model="input"
          role="combobox"
          :aria-label="inputAriaLabel"
          aria-autocomplete="list"
          :aria-expanded="suggestionsOpen"
          :aria-controls="suggestionsId"
          :aria-activedescendant="activeIndex >= 0 ? `${suggestionIdPrefix}-suggestion-${suggestions[activeIndex]?.code}` : undefined"
          :disabled="atLimit"
          :placeholder="atLimit ? '' : 'Add airport or city'"
          @blur="dismissSuggestions"
          @focus="dismissed = false"
          @input="dismissed = false"
          @keydown="handleKeydown"
        />
      </div>
      <template v-if="suggestionsOpen">
        <div v-if="suggestionsLoading" :id="suggestionsId" class="suggestions-list suggestions-status" role="status">Searching airports…</div>
        <div v-else-if="suggestionsError" :id="suggestionsId" class="suggestions-list suggestions-status suggestions-error" role="alert">{{ suggestionsError }}</div>
        <ul
          v-else-if="suggestions.length"
          :id="suggestionsId"
          ref="listbox"
          class="suggestions-list"
          role="listbox"
          :aria-label="suggestionsAriaLabel"
          tabindex="-1"
          @mousedown.prevent
          @wheel.passive="activeIndex = -1"
        >
          <li v-for="(airport, index) in suggestions" :key="airport.code" role="none">
            <button
              type="button"
              class="suggestion-button"
              role="option"
              :id="`${suggestionIdPrefix}-suggestion-${airport.code}`"
              tabindex="-1"
              :aria-selected="activeIndex === index"
              @mousemove="activeIndex = index"
              @click="addAirport(airport)"
            >
              {{ airport.displayLabel }}
            </button>
          </li>
        </ul>
        <div v-else :id="suggestionsId" class="suggestions-list suggestions-status" role="status">No matching airports found.</div>
      </template>
    </div>
  </div>
</template>

<style scoped src="./AirportGroupPicker.css"></style>
