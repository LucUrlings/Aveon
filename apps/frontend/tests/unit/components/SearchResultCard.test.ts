import { mount } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import SearchResultCard from '../../../src/components/flight-search/SearchResultCard.vue'
import SelectedOutboundSummary from '../../../src/components/flight-search/SelectedOutboundSummary.vue'
import type { SearchResult } from '../../../src/features/flight-search/types'

const clipboardWriteText = vi.fn()

const directResult: SearchResult = {
  id: 'direct-1',
  isRoundTrip: false,
  totalDurationMinutes: 95,
  legs: [
    {
      id: 'direct-leg-1',
      originAirport: 'AMS',
      destinationAirport: 'DUB',
      departureLocalTime: '2026-05-15T09:45:00',
      arrivalLocalTime: '2026-05-15T11:20:00',
      durationMinutes: 95,
      segments: [
        {
          marketingCarrierName: 'KLM',
          marketingCarrierCode: 'KL',
          flightNumber: '1137',
          originAirport: 'AMS',
          destinationAirport: 'DUB',
          departureLocalTime: '2026-05-15T09:45:00',
          arrivalLocalTime: '2026-05-15T11:20:00',
          durationMinutes: 95,
        },
      ],
    },
  ],
  priceOptions: [
    {
      id: 'price-1',
      provider: 'FlightApi:KLM',
      totalPrice: { amount: 120, currency: 'EUR' },
      bookingLinks: [{ label: 'View fare', url: 'https://example.com/direct' }],
    },
  ],
}

const multiLegResult: SearchResult = {
  ...directResult,
  id: 'multi-1',
  isRoundTrip: true,
  totalDurationMinutes: 240,
  legs: [
    {
      id: 'return-outbound-leg',
      originAirport: 'AMS',
      destinationAirport: 'CDG',
      departureLocalTime: '2026-05-15T08:00:00',
      arrivalLocalTime: '2026-05-15T09:00:00',
      durationMinutes: 60,
      segments: [
        {
          marketingCarrierName: 'KLM',
          marketingCarrierCode: 'KL',
          flightNumber: '100',
          originAirport: 'AMS',
          destinationAirport: 'CDG',
          departureLocalTime: '2026-05-15T08:00:00',
          arrivalLocalTime: '2026-05-15T09:00:00',
          durationMinutes: 60,
        },
      ],
    },
    {
      id: 'return-return-leg',
      originAirport: 'CDG',
      destinationAirport: 'AMS',
      departureLocalTime: '2026-05-18T10:30:00',
      arrivalLocalTime: '2026-05-18T12:00:00',
      durationMinutes: 90,
      segments: [
        {
          marketingCarrierName: 'Air France',
          marketingCarrierCode: 'AF',
          flightNumber: '200',
          originAirport: 'CDG',
          destinationAirport: 'AMS',
          departureLocalTime: '2026-05-18T10:30:00',
          arrivalLocalTime: '2026-05-18T12:00:00',
          durationMinutes: 90,
        },
      ],
    },
  ],
  priceOptions: [
    {
      id: 'price-1',
      provider: 'FlightApi:Air France',
      totalPrice: { amount: 140, currency: 'EUR' },
      bookingLinks: [{ label: 'View fare', url: 'https://example.com/main' }],
    },
    {
      id: 'price-2',
      provider: 'FlightApi:KLM',
      totalPrice: { amount: 150, currency: 'EUR' },
      bookingLinks: [
        { label: 'Book outbound', url: 'https://example.com/outbound', price: { amount: 80, currency: 'EUR' } },
        { label: 'Book return', url: 'https://example.com/return', price: { amount: 70, currency: 'EUR' } },
      ],
    },
  ],
}

const connectingOneWayResult: SearchResult = {
  ...directResult,
  id: 'connecting-1',
  totalDurationMinutes: 270,
  legs: [
    {
      id: 'connecting-leg-1',
      originAirport: 'DUB',
      destinationAirport: 'OTP',
      departureLocalTime: '2026-05-15T08:00:00',
      arrivalLocalTime: '2026-05-15T12:30:00',
      durationMinutes: 270,
      segments: [
        {
          marketingCarrierName: 'Aer Lingus',
          marketingCarrierCode: 'EI',
          flightNumber: '262',
          originAirport: 'DUB',
          destinationAirport: 'BHX',
          departureLocalTime: '2026-05-15T08:00:00',
          arrivalLocalTime: '2026-05-15T09:00:00',
          durationMinutes: 60,
        },
        {
          marketingCarrierName: 'Wizz Air Malta',
          marketingCarrierCode: 'W4',
          flightNumber: '3020',
          originAirport: 'BHX',
          destinationAirport: 'OTP',
          departureLocalTime: '2026-05-15T10:30:00',
          arrivalLocalTime: '2026-05-15T12:30:00',
          durationMinutes: 120,
        },
      ],
    },
  ],
}

const actualReturnResult: SearchResult = {
  ...multiLegResult,
  id: 'return-1',
  priceOptions: [
    {
      id: 'price-actual',
      provider: 'FlightApi:Air France',
      totalPrice: { amount: 140, currency: 'EUR' },
      bookingLinks: [{ label: 'View fare', url: 'https://example.com/main' }],
    },
  ],
}

const syntheticReturnResult: SearchResult = {
  ...multiLegResult,
  id: 'synthetic-return-1',
  priceOptions: [
    {
      id: 'price-synthetic',
      provider: 'FlightApi:Combined one-way (KLM + Air France)',
      totalPrice: { amount: 150, currency: 'EUR' },
      bookingLinks: [
        { label: 'Book outbound', url: 'https://example.com/outbound', price: { amount: 80, currency: 'EUR' } },
        { label: 'Book return', url: 'https://example.com/return', price: { amount: 70, currency: 'EUR' } },
      ],
    },
    {
      id: 'price-other',
      provider: 'FlightApi:Combined one-way (KLM + KLM)',
      totalPrice: { amount: 170, currency: 'EUR' },
      bookingLinks: [
        { label: 'Book outbound', url: 'https://example.com/outbound-2', price: { amount: 85, currency: 'EUR' } },
        { label: 'Book return', url: 'https://example.com/return-2', price: { amount: 85, currency: 'EUR' } },
      ],
    },
  ],
}

const malformedSyntheticReturnResult: SearchResult = {
  ...multiLegResult,
  id: 'synthetic-return-malformed',
  priceOptions: [
    {
      id: 'price-malformed',
      provider: 'FlightApi:Combined one-way (eDreams + Ryanair)',
      totalPrice: { amount: 141.2, currency: 'EUR' },
      bookingLinks: [
        { label: 'Book return', url: 'https://example.com/return-only', price: { amount: 70, currency: 'EUR' } },
      ],
    },
  ],
}

describe('SearchResultCard', () => {
  beforeEach(() => {
    clipboardWriteText.mockReset()
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: {
        writeText: clipboardWriteText,
      },
    })
  })

  it('renders a direct one-way flight using local-time formatting', () => {
    const wrapper = mount(SearchResultCard, {
      props: {
        result: directResult,
        expanded: false,
      },
    })

    expect(wrapper.text()).toContain('Fr 15 May 09:45')
    expect(wrapper.text()).toContain('Fr 15 May 11:20')
    expect(wrapper.text()).toContain('KLM')
    expect(wrapper.text()).toContain('EUR')
    expect(wrapper.text()).toContain('View fare')

    const chips = wrapper.findAll('.identity-chip').map((chip) => chip.text())
    expect(chips).toEqual(['Fr 15 May', '09:45', 'Direct', '1h 35m'])
    expect(wrapper.find('.difference-badge').exists()).toBe(false)
  })

  it('does not display missing flight durations as zero minutes', () => {
    const result = structuredClone(directResult)
    result.totalDurationMinutes = result.legs[0].durationMinutes = result.legs[0].segments[0].durationMinutes = 0
    const wrapper = mount(SearchResultCard, { props: { result, expanded: false } })
    expect(wrapper.text()).toContain('Duration unavailable')
    expect(wrapper.text()).not.toContain('0h 0m')
  })

  it('summarizes connecting one-way fares with the stop and layover', () => {
    const wrapper = mount(SearchResultCard, {
      props: {
        result: connectingOneWayResult,
        expanded: false,
      },
    })

    const chips = wrapper.findAll('.identity-chip').map((chip) => chip.text())
    expect(chips).toContain('via BHX, 1h 30m')
    expect(chips).not.toContain('Aer Lingus, Wizz Air Malta')

    expect(wrapper.find('.difference-badge').exists()).toBe(false)
  })

  it('keeps the stop without inventing a layover when the connection time is missing', () => {
    const result = structuredClone(connectingOneWayResult)
    const first = result.legs[0].segments[0]
    first.arrivalLocalTime = '0001-01-01T00:00:00'
    first.durationMinutes = 0

    const wrapper = mount(SearchResultCard, { props: { result, expanded: false } })
    expect(wrapper.get('.segment-times').text()).toContain('Time unavailable')
    expect(wrapper.findAll('.identity-chip').map(chip => chip.text())).toContain('via BHX')
    expect(wrapper.text()).not.toContain('Long layover')
  })

  it('uses elapsed flight durations for a connection across a clock change', () => {
    const result = structuredClone(connectingOneWayResult)
    const leg = result.legs[0]
    const [first, second] = leg.segments
    // At BHX the clocks go back an hour, so 30 minutes on the clock is a 90-minute wait.
    leg.departureLocalTime = first.departureLocalTime = '2028-10-29T00:30:00'
    first.arrivalLocalTime = '2028-10-29T01:30:00'
    second.departureLocalTime = '2028-10-29T02:00:00'
    leg.arrivalLocalTime = second.arrivalLocalTime = '2028-10-29T06:00:00'

    const wrapper = mount(SearchResultCard, { props: { result, expanded: false } })
    expect(wrapper.text()).toContain('via BHX, 1h 30m')
    expect(wrapper.text()).not.toContain('Short connection')
  })

  it('lets return searches choose a one-way result as the outbound leg', async () => {
    const wrapper = mount(SearchResultCard, {
      props: {
        result: directResult,
        expanded: false,
        allowOutboundSelection: true,
        selectedOutboundLegId: null,
      },
    })

    expect(wrapper.text()).toContain('Choose this outbound')
    expect(wrapper.text()).toContain('Outbound only · return not included')
    expect(wrapper.text()).toContain('View outbound fare')
    expect(wrapper.get('.price-block').find('.outbound-choice-button').exists()).toBe(true)
    expect(wrapper.find('.leg-summary .outbound-choice-button').exists()).toBe(false)
    await wrapper.get('.outbound-choice-button').trigger('click')

    expect(wrapper.emitted('filterLeg')).toEqual([
      [{ legId: 'direct-leg-1', legIndex: 0 }],
    ])
  })

  it.each([false, true])('does not offer an unbookable outbound (bundle only: %s)', (isBundleOnly) => {
    const fare = { ...directResult.priceOptions[0], bookingLinks: [{ label: 'View fare', url: '' }] }
    const wrapper = mount(SearchResultCard, {
      props: { result: { ...directResult, isBundleOnly, priceOptions: [fare] }, expanded: false, allowOutboundSelection: true },
    })
    expect(wrapper.find('.outbound-choice-button').exists()).toBe(false)
    expect(wrapper.find('a').exists()).toBe(false)
  })

  it.each([directResult, actualReturnResult])('keeps multiple prices from one seller distinct for $id', (result) => {
    const fare = result.priceOptions[0]
    const other = { ...fare, id: 'other', totalPrice: { amount: 155, currency: 'EUR' } }
    const wrapper = mount(SearchResultCard, {
      props: { result: { ...result, priceOptions: [fare, other] }, expanded: false, compactReturn: result.isRoundTrip },
    })
    expect(wrapper.text()).not.toContain('2 sellers')
    expect(wrapper.text()).toContain('1 more fare')
  })

  it('renders an actual return fare using the round-trip layout', () => {
    const wrapper = mount(SearchResultCard, {
      props: {
        result: actualReturnResult,
        expanded: false,
      },
    })

    expect(wrapper.text()).toContain('Round trip')
    expect(wrapper.text()).toContain('Outbound')
    expect(wrapper.text()).toContain('Return')
    expect(wrapper.text()).toContain('Single round-trip booking')
  })

  it('lets the user select an outbound sold only as a bundle without offering a one-way booking', async () => {
    const result = { ...directResult, isBundleOnly: true, priceOptions: actualReturnResult.priceOptions }
    const wrapper = mount(SearchResultCard, {
      props: { result, expanded: false, allowOutboundSelection: true },
    })

    expect(wrapper.text()).toContain('Round-trip fare · return included')
    expect(wrapper.text()).toContain('EUR 140.00')
    expect(wrapper.text()).not.toContain('Outbound only')
    expect(wrapper.find('a').exists()).toBe(false)
    expect(wrapper.find('.copy-fare-button').exists()).toBe(false)
    await wrapper.get('.outbound-choice-button').trigger('click')
    expect(wrapper.emitted('filterLeg')).toEqual([[{ legId: 'direct-leg-1', legIndex: 0 }]])

    const summary = mount(SelectedOutboundSummary, { props: { result } })
    expect(summary.text()).toContain('AMS → DUB')
    expect(summary.text()).not.toContain('EUR')
    expect(summary.find('a').exists()).toBe(false)
  })

  it('renders the selected outbound once in a dedicated summary', async () => {
    const wrapper = mount(SelectedOutboundSummary, {
      props: { result: directResult },
    })

    expect(wrapper.text()).toContain('Selected outbound')
    expect(wrapper.text()).toContain('AMS → DUB')
    expect(wrapper.text()).toContain('Outbound only · return not included')
    expect(wrapper.text()).toContain('EUR 120.00')

    await wrapper.get('button').trigger('click')
    expect(wrapper.emitted('clear')).toHaveLength(1)
  })

  it('flags a change of airport between separate tickets', () => {
    const [outbound, inbound] = syntheticReturnResult.legs
    const wrapper = mount(SearchResultCard, {
      props: {
        result: { ...syntheticReturnResult, legs: [outbound, { ...inbound, originAirport: 'ORY' }] },
        expanded: false,
        compactReturn: true,
      },
    })
    expect(wrapper.text()).toContain('You arrive at CDG and fly back from ORY')
  })

  it('renders selected-outbound return options as compact inbound rows', async () => {
    const wrapper = mount(SearchResultCard, {
      props: {
        result: syntheticReturnResult,
        expanded: false,
        compactReturn: true,
        selectedOutboundLegId: 'return-outbound-leg',
      },
    })

    expect(wrapper.find('.compact-return-card').exists()).toBe(true)
    expect(wrapper.text()).toContain('CDG → AMS')
    expect(wrapper.text()).not.toContain('AMS → CDG')
    const links = wrapper.findAll('.compact-return-links a')
    expect(links.map((link) => link.attributes('href'))).toEqual([
      'https://example.com/outbound', 'https://example.com/return',
    ])
    expect(links[0].text()).toContain('Book outbound')
    expect(links[1].text()).toContain('Book return')
    expect(wrapper.text()).toContain('Total trip')

    await wrapper.get('.compact-return-actions button').trigger('click')
    expect(wrapper.emitted('filterLeg')).toEqual([
      [{ legId: 'return-return-leg', legIndex: 1 }],
    ])

    await wrapper.setProps({ expanded: true })
    const otherLinks = wrapper.findAll('.compact-other-fares a')
    expect(otherLinks.map((link) => link.attributes('href'))).toEqual([
      'https://example.com/outbound-2', 'https://example.com/return-2',
    ])
    expect(otherLinks[0].text()).toContain('Book outbound')
    expect(otherLinks[1].text()).toContain('Book return')
  })

  it('renders synthetic return booking links and emits fare toggle for multi-option results', async () => {
    const wrapper = mount(SearchResultCard, {
      props: {
        result: syntheticReturnResult,
        expanded: false,
      },
    })

    expect(wrapper.text()).toContain('Separate bookings')
    expect(wrapper.text()).toContain('Outbound')
    expect(wrapper.text()).toContain('Return')
    expect(wrapper.find('.difference-badge.tone-sellers').text()).toBe('2 sellers')

    await wrapper.get('.expand-button').trigger('click')
    await wrapper.setProps({ expanded: true })

    expect(wrapper.emitted('toggleExpanded')).toEqual([['synthetic-return-1']])
    expect(wrapper.text()).toContain('Sellers for the same flights')
    expect(wrapper.text()).toContain('Book outbound')
    expect(wrapper.text()).toContain('Book return')
    expect(wrapper.text()).toContain('EUR 80.00')
    expect(wrapper.text()).toContain('EUR 70.00')
  })

  it('emits a leg filter selection from return cards', async () => {
    const wrapper = mount(SearchResultCard, {
      props: {
        result: syntheticReturnResult,
        expanded: false,
        selectedOutboundLegId: null,
        selectedReturnLegId: null,
      },
    })

    await wrapper.get('.leg-filter-button').trigger('click')

    expect(wrapper.emitted('filterLeg')).toEqual([
      [{ legId: 'return-outbound-leg', legIndex: 0 }],
    ])
  })

  it('still renders malformed combined one-way fares as separate bookings', () => {
    const wrapper = mount(SearchResultCard, {
      props: {
        result: malformedSyntheticReturnResult,
        expanded: false,
      },
    })

    expect(wrapper.text()).toContain('Separate bookings')
    expect(wrapper.text()).not.toContain('Single round-trip booking')
    expect(wrapper.text()).toContain('Book return')
  })

  it('copies a single fare into a shareable message from the corner button', async () => {
    const wrapper = mount(SearchResultCard, {
      props: {
        result: syntheticReturnResult,
        expanded: false,
      },
    })

    await wrapper.get('.copy-fare-button').trigger('click')

    expect(clipboardWriteText).toHaveBeenCalledWith(expect.stringContaining('1. Round trip | KLM, Air France'))
    expect(clipboardWriteText).toHaveBeenCalledWith(expect.stringContaining('Outbound: AMS -> CDG'))
    expect(clipboardWriteText).toHaveBeenCalledWith(expect.stringContaining('Book outbound: https://example.com/outbound'))
  })
})
