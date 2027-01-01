<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, toRaw, useId, watch } from 'vue'
import { localDateWithOffset } from '../../features/explore/localDate'

const props = defineProps<{
  maxRangeDays: number
  heading?: string
}>()

const startDate = defineModel<string>('startDate', { required: true })
const endDate = defineModel<string>('endDate', { required: true })
const selectedDates = defineModel<string[]>('selectedDates', { required: true })
const popoverId = useId()

type SelectionMode = 'range' | 'specific'

const isOpen = ref(false)
const pickerRoot = ref<HTMLElement | null>(null)
const trigger = ref<HTMLButtonElement | null>(null)
const popover = ref<HTMLElement | null>(null)
const displayMonth = ref('')
const anchorDate = ref<string | null>(null)
const selectionMode = ref<SelectionMode>('range')

const monthFormatter = new Intl.DateTimeFormat(undefined, {
  month: 'long',
  year: 'numeric',
  timeZone: 'UTC',
})

const triggerFormatter = new Intl.DateTimeFormat(undefined, {
  day: '2-digit',
  month: 'short',
  year: 'numeric',
  timeZone: 'UTC',
})

const weekdayLabels = ['Mo', 'Tu', 'We', 'Th', 'Fr', 'Sa', 'Su']
const monthOptions = [
  { value: '01', label: 'January' },
  { value: '02', label: 'February' },
  { value: '03', label: 'March' },
  { value: '04', label: 'April' },
  { value: '05', label: 'May' },
  { value: '06', label: 'June' },
  { value: '07', label: 'July' },
  { value: '08', label: 'August' },
  { value: '09', label: 'September' },
  { value: '10', label: 'October' },
  { value: '11', label: 'November' },
  { value: '12', label: 'December' },
]

const parseDate = (value: string) => new Date(`${value}T00:00:00Z`)

const toDateString = (date: Date) => {
  const year = date.getUTCFullYear()
  const month = String(date.getUTCMonth() + 1).padStart(2, '0')
  const day = String(date.getUTCDate()).padStart(2, '0')
  return `${year}-${month}-${day}`
}

const today = ref(localDateWithOffset(0))
const currentMonth = computed(() => today.value.slice(0, 7))
const refreshToday = () => {
  today.value = localDateWithOffset(0)
  if (anchorDate.value && anchorDate.value < today.value) anchorDate.value = null
}

// A saved date in the past must still be reachable for removal.
const firstMonth = computed(() => startDate.value && startDate.value < today.value
  ? startDate.value.slice(0, 7)
  : currentMonth.value)

const addDays = (value: string, days: number) => {
  const date = parseDate(value)
  date.setUTCDate(date.getUTCDate() + days)
  return toDateString(date)
}

const addMonths = (monthValue: string, months: number) => {
  const [year, month] = monthValue.split('-').map(Number)
  const date = new Date(Date.UTC(year, month - 1, 1))
  date.setUTCMonth(date.getUTCMonth() + months)
  return toDateString(date).slice(0, 7)
}

const getMonthLabel = (monthValue: string) => {
  const [year, month] = monthValue.split('-').map(Number)
  return monthFormatter.format(new Date(Date.UTC(year, month - 1, 1)))
}

const getMonthDays = (monthValue: string) => {
  const [year, month] = monthValue.split('-').map(Number)
  const firstDay = new Date(Date.UTC(year, month - 1, 1))
  const startWeekday = (firstDay.getUTCDay() + 6) % 7
  const daysInMonth = new Date(Date.UTC(year, month, 0)).getUTCDate()

  const cells: Array<{ date: string; inMonth: boolean }> = []

  for (let index = 0; index < startWeekday; index += 1) {
    cells.push({ date: `blank-${monthValue}-${index}`, inMonth: false })
  }

  for (let day = 1; day <= daysInMonth; day += 1) {
    const date = new Date(Date.UTC(year, month - 1, day))
    cells.push({ date: toDateString(date), inMonth: true })
  }

  return cells
}

const months = computed(() => [
  displayMonth.value,
  addMonths(displayMonth.value, 1),
])

const selectedYear = computed({
  get: () => displayMonth.value.slice(0, 4),
  set: (value: string) => {
    const target = `${value}-${selectedMonth.value}`
    displayMonth.value = target < currentMonth.value ? currentMonth.value : target
  },
})

const selectedMonth = computed({
  get: () => displayMonth.value.slice(5, 7),
  set: (value: string) => {
    displayMonth.value = `${selectedYear.value}-${value}`
  },
})

const yearOptions = computed(() => {
  const currentYear = Number(today.value.slice(0, 4))
  const years = Array.from({ length: 7 }, (_, index) => String(currentYear + index))
  return years.includes(selectedYear.value) ? years : [...years, selectedYear.value].sort()
})

const availableMonthOptions = computed(() => monthOptions.filter(month =>
  month.value === selectedMonth.value || `${selectedYear.value}-${month.value}` >= currentMonth.value))

const formattedRange = computed(() => {
  if (selectedDates.value.length === 0) {
    return 'Select travel dates'
  }

  return selectedDates.value
    .map((value) => triggerFormatter.format(parseDate(value)))
    .join(', ')
})

const buildSelectedDates = (start: string, end: string) => {
  if (!start || !end) {
    return []
  }

  const first = start <= end ? start : end
  const last = start <= end ? end : start
  const dates: string[] = []

  for (let dateValue = first; dateValue <= last && dates.length < props.maxRangeDays; dateValue = addDays(dateValue, 1)) {
    dates.push(dateValue)
  }

  return dates
}

const isSelectedDate = (dateValue: string) => selectedDates.value.includes(dateValue)

const isDisabledDate = (dateValue: string) => {
  if (selectionMode.value === 'specific') {
    return !isSelectedDate(dateValue) && (dateValue < today.value || selectedDates.value.length >= props.maxRangeDays)
  }

  if (dateValue < today.value) return true
  if (!anchorDate.value) return false

  const earliest = addDays(anchorDate.value, -(props.maxRangeDays - 1))
  const latest = addDays(anchorDate.value, props.maxRangeDays - 1)
  return dateValue < earliest || dateValue > latest
}

const closePicker = () => {
  isOpen.value = false
  anchorDate.value = null
}

const togglePicker = () => {
  if (isOpen.value) return closePicker()
  refreshToday()
  displayMonth.value = (selectedDates.value[0] || startDate.value || today.value).slice(0, 7)
  isOpen.value = true
}

let lastPickerEdit: string[] | undefined
const setPickedDates = (dates: string[]) => {
  lastPickerEdit = dates
  selectedDates.value = dates
}

const selectDate = (dateValue: string) => {
  refreshToday()
  if (isDisabledDate(dateValue)) return

  if (selectionMode.value === 'specific') {
    setPickedDates(isSelectedDate(dateValue)
      ? selectedDates.value.filter(date => date !== dateValue)
      : [...selectedDates.value, dateValue].sort())
  } else if (anchorDate.value) {
    setPickedDates(buildSelectedDates(anchorDate.value, dateValue))
    closePicker()
  } else {
    anchorDate.value = dateValue
    setPickedDates([dateValue])
  }
}

const formatDateForScreenReader = (dateValue: string) => new Intl.DateTimeFormat(undefined, {
  weekday: 'long',
  day: 'numeric',
  month: 'long',
  year: 'numeric',
  timeZone: 'UTC',
}).format(new Date(`${dateValue}T00:00:00Z`))

const setSelectionMode = (mode: SelectionMode) => {
  refreshToday()
  selectionMode.value = mode
  anchorDate.value = null

  if (mode === 'range') {
    const start = startDate.value < today.value ? today.value : startDate.value
    setPickedDates(endDate.value < start ? [] : buildSelectedDates(start, endDate.value))
    if (displayMonth.value < currentMonth.value) displayMonth.value = currentMonth.value
  }
}

const moveMonth = (offset: number) => {
  displayMonth.value = addMonths(displayMonth.value, offset)
}

const dismissOutside = (event: Event) => {
  if (isOpen.value && event.target instanceof Node && !pickerRoot.value?.contains(event.target)) {
    closePicker()
  }
}

// Explicit dates are authoritative when restoring a link or reopening the editor.
if (!selectedDates.value.length && startDate.value && endDate.value) {
  selectedDates.value = buildSelectedDates(startDate.value, endDate.value)
}
watch(
  selectedDates,
  (dates) => {
    // Keep the month in view during edits across months, but follow restored dates on Back.
    if (isOpen.value && toRaw(dates) !== lastPickerEdit) {
      anchorDate.value = null
      displayMonth.value = (dates[0] ?? today.value).slice(0, 7)
    }
    if (dates.some((date, index) => index > 0 && date !== addDays(dates[index - 1], 1))) {
      selectionMode.value = 'specific'
    }
    startDate.value = dates[0] ?? ''
    endDate.value = dates.at(-1) ?? ''
  },
  { immediate: true },
)

watch(isOpen, async (open) => {
  if (open) {
    await nextTick()
    popover.value?.querySelector<HTMLElement>('button:not(:disabled), select:not(:disabled)')?.focus()
  } else if (pickerRoot.value?.contains(document.activeElement)) {
    trigger.value?.focus()
  }
})

onMounted(() => {
  // Let the browser move focus before deciding whether to refocus the date trigger.
  document.addEventListener('click', dismissOutside)
  document.addEventListener('focusin', dismissOutside)
})

onBeforeUnmount(() => {
  document.removeEventListener('click', dismissOutside)
  document.removeEventListener('focusin', dismissOutside)
})
</script>

<template>
  <div ref="pickerRoot" class="date-range-picker" @keydown.esc="closePicker">
    <button
      ref="trigger"
      type="button"
      class="date-range-trigger"
      aria-haspopup="dialog"
      :aria-expanded="isOpen"
      :aria-controls="popoverId"
      :aria-label="`${heading ?? 'Travel dates'}: ${formattedRange}`"
      @click="togglePicker"
    >
      <span class="date-range-trigger-label">{{ formattedRange }}</span>
      <span class="date-range-trigger-meta">
        {{ selectionMode === 'range' ? `Up to ${maxRangeDays} consecutive days` : `Up to ${maxRangeDays} picked dates` }}
      </span>
    </button>

    <Transition name="date-range-popover">
      <div v-if="isOpen" :id="popoverId" ref="popover" class="date-range-popover" role="dialog" :aria-label="heading ?? 'Select travel dates'">
        <div class="date-range-popover-header">
          <div class="date-range-popover-copy">
            <p>{{ heading ?? 'Select travel dates' }}</p>
            <span>
              {{ selectionMode === 'range' ? `Range mode: up to ${maxRangeDays} consecutive days` : `Specific dates mode: up to ${maxRangeDays} picked dates` }}
            </span>
          </div>
          <div class="date-range-popover-controls">
            <button type="button" class="calendar-close" aria-label="Close date picker" @click="closePicker">Close</button>
            <div class="selection-mode-toggle">
              <button
                type="button"
                class="selection-mode-button"
                :class="{ active: selectionMode === 'range' }"
                :aria-pressed="selectionMode === 'range'"
                @click="setSelectionMode('range')"
              >
                Range
              </button>
              <button
                type="button"
                class="selection-mode-button"
                :class="{ active: selectionMode === 'specific' }"
                :aria-pressed="selectionMode === 'specific'"
                @click="setSelectionMode('specific')"
              >
                Specific dates
              </button>
            </div>
            <div class="calendar-jumpers">
              <select v-model="selectedMonth" class="calendar-jump-select" aria-label="Calendar month">
                <option v-for="month in availableMonthOptions" :key="month.value" :value="month.value">
                  {{ month.label }}
                </option>
              </select>
              <select v-model="selectedYear" class="calendar-jump-select" aria-label="Calendar year">
                <option v-for="year in yearOptions" :key="year" :value="year">
                  {{ year }}
                </option>
              </select>
            </div>
            <div class="calendar-nav-group">
              <button type="button" class="calendar-nav" aria-label="Previous month" :disabled="displayMonth <= firstMonth" @click="moveMonth(-1)">Prev</button>
              <button type="button" class="calendar-nav" aria-label="Next month" @click="moveMonth(1)">Next</button>
            </div>
          </div>
        </div>

        <div class="calendar-grid">
          <section v-for="month in months" :key="month" class="calendar-month">
            <header class="calendar-month-header">{{ getMonthLabel(month) }}</header>
            <div class="calendar-weekdays">
              <span v-for="weekday in weekdayLabels" :key="weekday">{{ weekday }}</span>
            </div>
            <div class="calendar-days">
              <template v-for="cell in getMonthDays(month)" :key="cell.date">
                <span v-if="!cell.inMonth" class="calendar-day spacer" />
                <button
                  v-else
                  type="button"
                  class="calendar-day"
                  :class="{
                    selected: isSelectedDate(cell.date),
                    'range-start': selectionMode === 'range' && startDate === cell.date,
                    'range-end': selectionMode === 'range' && endDate === cell.date,
                    anchor: selectionMode === 'range' && anchorDate === cell.date,
                    disabled: isDisabledDate(cell.date),
                  }"
                  :disabled="isDisabledDate(cell.date)"
                  :aria-label="formatDateForScreenReader(cell.date)"
                  :aria-pressed="isSelectedDate(cell.date)"
                  @click="selectDate(cell.date)"
                >
                  <span class="calendar-day-number">{{ Number(cell.date.slice(-2)) }}</span>
                </button>
              </template>
            </div>
          </section>
        </div>
      </div>
    </Transition>
  </div>
</template>

<style scoped src="./DateRangePicker.css"></style>
