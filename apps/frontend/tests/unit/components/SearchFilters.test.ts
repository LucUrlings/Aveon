import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import SearchFilters from '../../../src/components/flight-search/SearchFilters.vue'

const baseProps = {
  tripType: 'oneWay' as const,
  selectedOutboundLegId: null,
  providerFilters: [],
  airlineFilters: [],
  departureAirportFilters: [],
  arrivalAirportFilters: [],
  availableMaxDurationMinutes: 600,
  stopCounts: { direct: 12, oneStop: 7, twoPlusStop: 3, minimumAvailableStops: 0 },
  maxDurationMinutes: 600,
  includeDirectFlights: true,
  includeOneStopFlights: false,
  includeTwoPlusStopFlights: false,
  selectedProviders: [],
  selectedAirlines: [],
  selectedDepartureAirports: [],
  selectedArrivalAirports: [],
  departureTimeRange: [0, 1439] as [number, number],
  arrivalTimeRange: [0, 1439] as [number, number],
  returnDepartureTimeRange: [0, 1439] as [number, number],
  returnArrivalTimeRange: [0, 1439] as [number, number],
}

describe('SearchFilters', () => {
  it('keeps the start handle reachable when both handles are at the end of the day', async () => {
    const wrapper = mount(SearchFilters, { props: { ...baseProps, departureTimeRange: [1439, 1439] } })
    const start = wrapper.get<HTMLInputElement>('#filter-departure input').element
    expect(start.style.zIndex).toBe('1')

    await wrapper.setProps({ departureTimeRange: [0, 0] })
    expect(start.style.zIndex).toBe('')
  })

  it('keeps touching time sliders in sync when either handle crosses the other', async () => {
    const wrapper = mount(SearchFilters, { props: { ...baseProps, departureTimeRange: [600, 600] } })
    const [start, end] = wrapper.findAll<HTMLInputElement>('#filter-departure input')

    await start.setValue('615')
    await end.setValue('585')

    expect(start.element.value).toBe('600')
    expect(end.element.value).toBe('600')
    expect(wrapper.get('#filter-departure strong').text()).toBe('10:00 - 10:00')
  })

  it('keeps the selected duration valid when the available maximum changes', async () => {
    const wrapper = mount(SearchFilters, {
      props: { ...baseProps, availableMaxDurationMinutes: 85, maxDurationMinutes: 84 },
    })
    await wrapper.setProps({ availableMaxDurationMinutes: 90 })

    const slider = wrapper.get<HTMLInputElement>('#filter-duration input').element
    expect(slider.valueAsNumber).toBe(84)
    expect(slider.validity.stepMismatch).toBe(false)
  })

  it('shows and updates the available count beside every stop option', async () => {
    const wrapper = mount(SearchFilters, { props: baseProps })

    expect(wrapper.findAll('.stop-count').map(count => count.text())).toEqual(['12', '7', '3'])

    await wrapper.setProps({
      stopCounts: { direct: 0, oneStop: 4, twoPlusStop: 1, minimumAvailableStops: 1 },
    })

    expect(wrapper.findAll('.stop-count').map(count => count.text())).toEqual(['0', '4', '1'])
  })
})
