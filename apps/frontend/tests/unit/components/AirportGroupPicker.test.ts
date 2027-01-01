import { mount } from '@vue/test-utils'
import { describe, expect, it, vi } from 'vitest'
import AirportGroupPicker from '../../../src/components/flight-search/AirportGroupPicker.vue'

describe('AirportGroupPicker', () => {
  it('supports keyboard selection and accessible removal', async () => {
    const airport = { code: 'DUB', name: 'Dublin', displayLabel: 'Dublin (DUB)' }
    const last = { code: 'DXB', name: 'Dubai', displayLabel: 'Dubai (DXB)' }
    const wrapper = mount(AirportGroupPicker, {
      props: {
        label: 'Airport group', inputAriaLabel: 'Add airport', suggestionsAriaLabel: 'Airport suggestions',
        suggestionIdPrefix: 'test', suggestions: [airport, last], input: 'du', airports: [],
        'onUpdate:input': () => {}, 'onUpdate:airports': () => {},
      },
    })
    const input = wrapper.get('[role="combobox"]')
    await input.trigger('focus')
    const scrollToLast = vi.fn()
    wrapper.get('#test-suggestion-DXB').element.scrollIntoView = scrollToLast
    await input.trigger('keydown', { key: 'ArrowUp' })
    expect(input.attributes('aria-activedescendant')).toBe('test-suggestion-DXB')
    expect(scrollToLast).toHaveBeenCalledWith({ block: 'nearest' })
    // Resolving a selected airport's label can refresh the same suggestion list.
    await wrapper.setProps({ suggestions: [airport, last] })
    expect(input.attributes('aria-activedescendant')).toBe('test-suggestion-DXB')
    await wrapper.get('[role="listbox"]').trigger('wheel')
    await input.trigger('keydown', { key: 'Enter' })
    expect(wrapper.emitted('addAirport')).toBeUndefined()
    await input.trigger('keydown', { key: 'ArrowUp' })
    await input.trigger('keydown', { key: 'Escape' })
    expect(input.attributes('aria-expanded')).toBe('false')
    expect(input.attributes('aria-activedescendant')).toBeUndefined()
    expect(wrapper.find('[role="listbox"]').exists()).toBe(false)
    expect(wrapper.get('input').element.value).toBe('du')
    await input.trigger('keydown', { key: 'ArrowDown' })
    expect(input.attributes('aria-expanded')).toBe('true')
    await input.trigger('keydown', { key: 'Enter' })
    expect(wrapper.emitted('addAirport')?.[0]?.[0]).toEqual(airport)

    await wrapper.setProps({ airports: [airport], suggestions: [] })
    expect(wrapper.get('.airport-input-shell').find('.airport-chip').exists()).toBe(true)
    expect(wrapper.get('.airport-chip-label').text()).toBe('Dublin (DUB)')
    expect(wrapper.get('.airport-chip').attributes('aria-label')).toContain('Remove Dublin')
    expect(wrapper.get('.airport-chip-remove').text()).toBe('×')
    expect(wrapper.get('.airport-chip-remove').attributes('aria-hidden')).toBe('true')
    await wrapper.get('.airport-chip').trigger('click')
    expect(wrapper.emitted('removeAirport')?.[0]).toEqual(['DUB'])
  })

  it('keeps suggestions closed after Escape or a swap until the traveler types or focuses the field', async () => {
    const wrapper = mount(AirportGroupPicker, {
      props: {
        label: 'Airport group', inputAriaLabel: 'Add airport', suggestionsAriaLabel: 'Airport suggestions',
        suggestionIdPrefix: 'pending', suggestions: [], input: 'du', airports: [], suggestionsLoading: true,
      },
    })

    const input = wrapper.get('input')
    await input.trigger('focus')
    await input.trigger('keydown', { key: 'Escape' })
    expect(wrapper.find('[role="status"]').exists()).toBe(false)
    await wrapper.setProps({
      suggestionsLoading: false, suggestions: [{ code: 'DUB', name: 'Dublin', displayLabel: 'Dublin (DUB)' }],
    })
    expect(wrapper.find('[role="listbox"]').exists()).toBe(false)
    await input.setValue('dub')
    expect(wrapper.get('[role="option"]').text()).toBe('Dublin (DUB)')
    await input.trigger('blur')
    await wrapper.setProps({ input: 'dubl' })
    expect(wrapper.find('[role="listbox"]').exists()).toBe(false)
    await input.trigger('focus')
    expect(wrapper.get('[role="option"]').text()).toBe('Dublin (DUB)')
  })

  it('enforces the configured airport-group limit', async () => {
    const selected = { code: 'DUB', name: 'Dublin', displayLabel: 'Dublin (DUB)' }
    const suggestion = { code: 'SNN', name: 'Shannon', displayLabel: 'Shannon (SNN)' }
    const wrapper = mount(AirportGroupPicker, {
      props: {
        label: 'Airport group', inputAriaLabel: 'Add airport', suggestionsAriaLabel: 'Airport suggestions',
        suggestionIdPrefix: 'limited', suggestions: [suggestion], input: 'sh', airports: [], maxAirports: 1,
        'onUpdate:input': () => {}, 'onUpdate:airports': () => {},
      },
    })

    await wrapper.get('input').trigger('focus')
    await wrapper.setProps({ airports: [selected] })
    expect(wrapper.get('[role="combobox"]').attributes('disabled')).toBeDefined()
    await wrapper.get('.suggestion-button').trigger('click')
    expect(wrapper.emitted('addAirport')).toBeUndefined()
    expect(wrapper.text()).toContain('Up to 1 airport')
  })

  it('shows loading, empty, and error feedback instead of silently hiding autocomplete', async () => {
    const wrapper = mount(AirportGroupPicker, {
      props: {
        label: 'Airport group', inputAriaLabel: 'Add airport', suggestionsAriaLabel: 'Airport suggestions',
        suggestionIdPrefix: 'status', suggestions: [], input: 'dub', airports: [], suggestionsLoading: true,
        'onUpdate:input': () => {}, 'onUpdate:airports': () => {},
      },
    })

    await wrapper.get('input').trigger('focus')
    expect(wrapper.get('[role="status"]').text()).toBe('Searching airports…')
    expect(wrapper.get('[role="combobox"]').attributes('aria-expanded')).toBe('true')

    await wrapper.setProps({ suggestionsLoading: false, hasSearchedSuggestions: true })
    expect(wrapper.get('[role="status"]').text()).toBe('No matching airports found.')

    await wrapper.setProps({ suggestionsError: 'Airport suggestions are unavailable. Try again.' })
    expect(wrapper.get('[role="alert"]').text()).toContain('unavailable')
  })
})
