<script setup lang="ts">
import { computed } from 'vue'
import type { SearchResult } from '../../features/flight-search/types'
import {
  formatDateTime,
  formatDuration,
  formatProviderName,
  getAirlineSummary,
  getFareDifferenceBadges,
  getFareIdentityChips,
  getPrimaryBookingLink,
} from './SearchResultCard.shared'

const props = defineProps<{
  result: SearchResult
  expanded: boolean
  copyLabel: string
  selectedOutboundLegId?: string | null
  selectedReturnLegId?: string | null
  showOutboundSelection?: boolean
}>()

const airlineSummary = computed(() => getAirlineSummary(props.result))
const identityChips = computed(() => getFareIdentityChips(props.result))
const fareDifferenceBadges = computed(() => getFareDifferenceBadges(props.result))
const primaryBookingLink = computed(() => getPrimaryBookingLink(props.result))
const hasOtherFares = computed(() => !props.result.isBundleOnly && props.result.priceOptions.length > 1)

const emit = defineEmits<{
  toggleExpanded: [resultId: string]
  copyFare: []
  filterLeg: [payload: { legId: string; legIndex: number }]
}>()
</script>

<template>
  <article class="result-card">
    <div class="details-header">
      <div class="details-main">
        <p class="provider">{{ airlineSummary }}</p>
        <p class="route">
          {{ result.legs[0]?.originAirport }} to
          {{ result.legs[result.legs.length - 1]?.destinationAirport }}
        </p>
      </div>
      <button v-if="!result.isBundleOnly" class="copy-fare-button" type="button" :title="copyLabel" @click="emit('copyFare')">
        {{ copyLabel }}
      </button>
    </div>

    <div class="identity-chip-row" aria-label="Fare details">
      <span
        v-for="chip in identityChips"
        :key="chip"
        class="identity-chip"
      >
        {{ chip }}
      </span>
    </div>

    <div v-if="fareDifferenceBadges.length" class="difference-badge-row" aria-label="Fare notices">
      <span
        v-for="badge in fareDifferenceBadges"
        :key="`${badge.tone}-${badge.label}`"
        class="difference-badge"
        :class="`tone-${badge.tone}`"
      >
        {{ badge.label }}
      </span>
    </div>

    <div>
      <div
        v-for="(leg, legIndex) in result.legs"
        :key="`${result.id}-${legIndex}`"
        class="leg-block"
      >
        <div class="leg-summary one-way-leg-summary">
          <p class="leg-route">{{ leg.originAirport }} → {{ leg.destinationAirport }}</p>
          <span class="leg-times">{{ formatDateTime(leg.departureLocalTime) }} to {{ formatDateTime(leg.arrivalLocalTime) }}</span>
          <strong>{{ formatDuration(leg.durationMinutes) }}</strong>
        </div>

        <ul class="segment-list">
          <li
            v-for="segment in leg.segments"
            :key="segment.flightNumber + segment.departureLocalTime"
            class="segment-item"
          >
            <span class="segment-airline">{{ segment.marketingCarrierName }} ({{ segment.marketingCarrierCode }}) {{ segment.flightNumber }}</span>
            <span class="segment-route">{{ segment.originAirport }} → {{ segment.destinationAirport }}</span>
            <span class="segment-times">{{ formatDateTime(segment.departureLocalTime) }} to {{ formatDateTime(segment.arrivalLocalTime) }}</span>
          </li>
        </ul>
      </div>
    </div>

    <div class="fare-stack">
      <div class="fare-summary">
        <div class="fare-provider">
          <span class="fare-provider-label">{{ formatProviderName(result.priceOptions[0].provider) }}</span>
          <span>{{ formatDuration(result.totalDurationMinutes) }}</span>
        </div>
        <div class="price-block">
          <span v-if="result.isBundleOnly" class="price-scope-label">Round-trip fare · return included</span>
          <span v-else-if="showOutboundSelection" class="price-scope-label">Outbound only · return not included</span>
          <strong>
            {{ result.priceOptions[0].totalPrice.currency }}
            {{ result.priceOptions[0].totalPrice.amount.toFixed(2) }}
          </strong>
          <button
            v-if="showOutboundSelection && result.legs[0] && primaryBookingLink?.url"
            class="outbound-choice-button"
            :class="{ active: selectedOutboundLegId === result.legs[0].id }"
            type="button"
            @click="emit('filterLeg', { legId: result.legs[0].id, legIndex: 0 })"
          >
            {{ selectedOutboundLegId === result.legs[0].id ? 'Outbound selected' : 'Choose this outbound' }}
          </button>
          <a
            v-if="!result.isBundleOnly && primaryBookingLink?.url"
            class="primary-fare-link"
            :href="primaryBookingLink.url"
            target="_blank"
            rel="noreferrer"
          >
            {{ showOutboundSelection ? 'View outbound fare' : (primaryBookingLink.label || 'View fare') }}
          </a>
        </div>
      </div>

      <button
        v-if="hasOtherFares"
        class="expand-button attached-expand"
        type="button"
        :aria-expanded="expanded"
        :aria-controls="`seller-options-${result.id}`"
        @click="emit('toggleExpanded', result.id)"
      >
        {{ expanded ? 'Hide other fares' : `Show ${result.priceOptions.length - 1} more fare${result.priceOptions.length === 2 ? '' : 's'}` }}
      </button>
    </div>

    <Transition name="fare-expand">
      <div v-if="hasOtherFares && expanded" :id="`seller-options-${result.id}`" class="other-fares">
        <p class="other-fares-title">Other fares for the same flights</p>
        <ul class="other-fares-list">
          <li
            v-for="option in result.priceOptions.slice(1)"
            :key="option.id"
            class="other-fare-item"
          >
            <div>
              <strong>{{ formatProviderName(option.provider) }}</strong>
              <span>{{ option.totalPrice.currency }} {{ option.totalPrice.amount.toFixed(2) }}</span>
              <small v-if="showOutboundSelection" class="other-fare-scope">Outbound only · return not included</small>
            </div>
            <div class="other-fare-links">
              <a
                v-for="link in option.bookingLinks"
                :key="`${option.id}-${link.url}`"
                :href="link.url"
                target="_blank"
                rel="noreferrer"
              >
                {{ link.label || 'View fare' }}
              </a>
            </div>
          </li>
        </ul>
      </div>
    </Transition>
  </article>
</template>

<style scoped src="./SearchResultCard.css"></style>
