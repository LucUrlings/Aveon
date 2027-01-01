import { ref, watch } from 'vue'

export type TripType = 'oneWay' | 'return'

const toDateInputValue = (date: Date) => date.toISOString().slice(0, 10)

export const useSearchDates = () => {
  const today = new Date()
  const initialDepartureDates = [7, 8, 9].map((daysAhead) => toDateInputValue(new Date(Date.UTC(
    today.getFullYear(),
    today.getMonth(),
    today.getDate() + daysAhead,
  ))))

  const tripType = ref<TripType>('oneWay')
  const departureDateFrom = ref(initialDepartureDates[0])
  const departureDateTo = ref(initialDepartureDates.at(-1)!)
  const selectedDepartureDates = ref([...initialDepartureDates])
  const returnDateFrom = ref<string | null>(null)
  const returnDateTo = ref<string | null>(null)
  const selectedReturnDates = ref<string[]>([])
  let defaultReturnDates: string[] | undefined

  watch([tripType, selectedDepartureDates, returnDateFrom], ([type, departures], [previousType]) => {
    if (type === 'oneWay') {
      if (previousType === 'oneWay') return
      returnDateFrom.value = null
      returnDateTo.value = null
      selectedReturnDates.value = []
      defaultReturnDates = undefined
      return
    }

    // The picker replaces the array on edits. Only move a suggestion the traveler hasn't touched.
    const lastDeparture = departures.at(-1) ?? ''
    const invalidDefault = selectedReturnDates.value === defaultReturnDates && lastDeparture > (defaultReturnDates[0] ?? '')
    if (returnDateFrom.value === null || invalidDefault) {
      returnDateFrom.value = lastDeparture
      returnDateTo.value = lastDeparture
      selectedReturnDates.value = lastDeparture ? [lastDeparture] : []
      defaultReturnDates = selectedReturnDates.value
    }
  })

  return {
    tripType,
    departureDateFrom,
    departureDateTo,
    selectedDepartureDates,
    returnDateFrom,
    returnDateTo,
    selectedReturnDates,
  }
}
