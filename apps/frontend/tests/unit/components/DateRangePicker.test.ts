import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import DateRangePicker from '../../../src/components/flight-search/DateRangePicker.vue'

const mountPicker = (overrides: Record<string, unknown> = {}, attachToDocument = false) =>
  mount(DateRangePicker, {
    props: {
      maxRangeDays: 4,
      startDate: '2026-05-15',
      endDate: '2026-05-17',
      selectedDates: ['2026-05-15', '2026-05-16', '2026-05-17'],
      ...overrides,
    },
    ...(attachToDocument ? { attachTo: document.body } : {}),
  })

describe('DateRangePicker', () => {
  afterEach(() => { vi.useRealTimers() })

  it('shows all selected dates in the trigger label', () => {
    const wrapper = mountPicker()
    const formatter = new Intl.DateTimeFormat(undefined, {
      day: 'numeric',
      month: 'short',
      year: 'numeric',
      timeZone: 'UTC',
    })

    expect(wrapper.text()).toContain(formatter.format(new Date('2026-05-15T00:00:00Z')))
    expect(wrapper.text()).toContain(formatter.format(new Date('2026-05-16T00:00:00Z')))
    expect(wrapper.text()).toContain(formatter.format(new Date('2026-05-17T00:00:00Z')))
  })

  it('switches to specific dates mode', async () => {
    const wrapper = mountPicker({}, true)

    await wrapper.get('.date-range-trigger').trigger('click')
    await wrapper.get('.selection-mode-button:last-of-type').trigger('click')

    expect(wrapper.text()).toContain('Specific dates mode')
    expect(wrapper.text()).toContain('Up to 4 picked dates')
    expect(wrapper.get('.date-range-trigger').attributes('aria-expanded')).toBe('true')
    expect(wrapper.get('[role="dialog"]').exists()).toBe(true)
    expect(wrapper.get('.date-range-trigger').attributes('aria-label')).toContain('Travel dates')

    await wrapper.get('.date-range-picker').trigger('keydown.esc')
    expect(wrapper.get('.date-range-trigger').attributes('aria-expanded')).toBe('false')
    expect(document.activeElement).toBe(wrapper.get('.date-range-trigger').element)
    wrapper.unmount()
  })

  it.each(['keyboard', 'mouse'])('keeps focus on the next control when leaving via %s', async (input) => {
    const wrapper = mountPicker({}, true)
    const outside = document.createElement('button')
    document.body.append(outside)

    try {
      const trigger = wrapper.get('.date-range-trigger')
      await trigger.trigger('click')
      await wrapper.vm.$nextTick()
      expect(document.activeElement).toBe(wrapper.get('.calendar-close').element)

      if (input === 'mouse') {
        outside.dispatchEvent(new MouseEvent('mousedown', { bubbles: true }))
        await wrapper.vm.$nextTick()
        expect(document.activeElement).not.toBe(trigger.element)
      }
      outside.focus()
      await wrapper.vm.$nextTick()
      expect(trigger.attributes('aria-expanded')).toBe('false')
      expect(document.activeElement).toBe(outside)
    } finally {
      outside.remove()
      wrapper.unmount()
    }
  })

  it('emits the full consecutive date list in range mode', async () => {
    const wrapper = mountPicker({
      startDate: '2026-05-15',
      endDate: '2026-05-18',
      selectedDates: [],
    })

    expect(wrapper.emitted('update:selectedDates')?.at(-1)?.[0]).toEqual([
      '2026-05-15',
      '2026-05-16',
      '2026-05-17',
      '2026-05-18',
    ])
  })

  it('preserves non-consecutive dates and lets users toggle them in specific mode', async () => {
    const wrapper = mountPicker({
      startDate: '2099-05-15',
      endDate: '2099-05-17',
      selectedDates: ['2099-05-15', '2099-05-17'],
    })

    await wrapper.get('.date-range-trigger').trigger('click')
    expect(wrapper.text()).toContain('Specific dates mode')
    expect(wrapper.emitted('update:selectedDates')).toBeUndefined()
    await wrapper.findAll('.calendar-day').find((day) => day.text() === '16')?.trigger('click')

    expect(wrapper.emitted('update:selectedDates')?.at(-1)?.[0]).toEqual([
      '2099-05-15',
      '2099-05-16',
      '2099-05-17',
    ])
  })

  it('lets travelers remove a past date from a saved selection without allowing new past dates', async () => {
    const wrapper = mountPicker({
      startDate: '2000-05-15',
      endDate: '2099-05-17',
      selectedDates: ['2000-05-15', '2099-05-17'],
    })
    await wrapper.get('.date-range-trigger').trigger('click')
    expect(wrapper.get<HTMLSelectElement>('[aria-label="Calendar year"]').element.value).toBe('2000')
    await wrapper.get('[aria-label="Next month"]').trigger('click')
    await wrapper.get('[aria-label="Previous month"]').trigger('click')
    const pastDate = wrapper.get('button.calendar-day[aria-pressed=true]')
    await pastDate.trigger('click')
    expect(wrapper.emitted('update:selectedDates')?.at(-1)?.[0]).toEqual(['2099-05-17'])
    expect(pastDate.attributes('disabled')).toBeDefined()
  })

  it('disables yesterday when the picker is reopened after local midnight', async () => {
    vi.setSystemTime(new Date(2026, 4, 15, 23, 55))
    const wrapper = mountPicker()
    const trigger = wrapper.get('.date-range-trigger')
    await trigger.trigger('click')
    await wrapper.get('.calendar-close').trigger('click')
    vi.setSystemTime(new Date(2026, 4, 16, 0, 5))
    await trigger.trigger('click')
    const firstAvailable = wrapper.get('button.calendar-day:not(:disabled)')
    expect(firstAvailable.text()).toBe('16')
  })

  it.each(['unfinished range', 'completed range', 'specific dates'])('keeps the month during edits and follows Back after %s', async mode => {
    const saved = { startDate: '2099-01-10', endDate: '2099-01-10', selectedDates: ['2099-01-10'] }
    const wrapper = mountPicker({
      ...saved,
      'onUpdate:selectedDates': (dates: string[]) => wrapper.setProps({ selectedDates: dates }),
    })
    await wrapper.get('.date-range-trigger').trigger('click')
    if (mode === 'specific dates') await wrapper.get('.selection-mode-button:last-of-type').trigger('click')
    const month = () => wrapper.get<HTMLSelectElement>('[aria-label="Calendar month"]')
    await month().setValue('05')
    const day = wrapper.findAll('.calendar-month')[1].findAll('button.calendar-day').find(day => day.text() === '25')!
    await day.trigger('click')
    expect(month().element.value).toBe('05')
    if (mode === 'completed range') {
      await day.trigger('click')
      expect(wrapper.find('[role="dialog"]').exists()).toBe(false)
      await wrapper.get('.date-range-trigger').trigger('click')
    } else if (mode === 'specific dates') {
      await day.trigger('click')
      expect(month().element.value).toBe('05')
      await day.trigger('click')
    }

    await wrapper.setProps(saved)
    expect(month().element.value).toBe('01')
    expect(wrapper.get('button.calendar-day[aria-pressed=true]').text()).toBe('10')
    expect(wrapper.get('button.calendar-day[aria-pressed=true]').attributes('disabled')).toBeUndefined()
    await wrapper.findAll('button.calendar-day').find(day => day.text() === '24')!.trigger('click')
    expect(wrapper.emitted('update:selectedDates')?.at(-1)?.[0]).toEqual(
      mode === 'specific dates' ? ['2099-01-10', '2099-01-24'] : ['2099-01-24'],
    )
  })

  it('does not extend a range from yesterday if midnight passes while picking dates', async () => {
    vi.setSystemTime(new Date(2026, 4, 15, 23, 55))
    const wrapper = mountPicker()
    await wrapper.get('.date-range-trigger').trigger('click')
    const days = wrapper.findAll('button.calendar-day')
    await days.find(day => day.text() === '15')!.trigger('click')
    vi.setSystemTime(new Date(2026, 4, 16, 0, 5))
    await days.find(day => day.text() === '17')!.trigger('click')
    expect(wrapper.emitted('update:selectedDates')?.at(-1)?.[0]).toEqual(['2026-05-17'])
  })

  it('shows the current month when switching years would land in the past', async () => {
    vi.setSystemTime(new Date(2026, 7, 15, 12))
    const wrapper = mountPicker({
      startDate: '2027-02-20', endDate: '2027-02-20', selectedDates: ['2027-02-20'],
    })
    await wrapper.get('.date-range-trigger').trigger('click')
    await wrapper.get('[aria-label="Calendar year"]').setValue('2026')
    expect(wrapper.get<HTMLSelectElement>('[aria-label="Calendar month"]').element.value).toBe('08')
    expect(wrapper.get('[aria-label="Previous month"]').attributes('disabled')).toBeDefined()
    expect(wrapper.find('button.calendar-day:not(:disabled)').exists()).toBe(true)
    expect(wrapper.emitted('update:selectedDates')).toBeUndefined()
  })

  it.each([
    [14, ['2026-05-15', '2026-05-16', '2026-05-17']],
    [16, ['2026-05-16', '2026-05-17']],
    [18, []],
  ] as const)('fills only available dates when switching to range mode on May %i', async (day, expected) => {
    vi.setSystemTime(new Date(2026, 4, day, 12))
    const wrapper = mountPicker({
      selectedDates: ['2026-05-15', '2026-05-17'],
    })

    await wrapper.get('.date-range-trigger').trigger('click')
    await wrapper.get('.selection-mode-button:last-of-type').trigger('click')
    await wrapper.get('.selection-mode-button:first-of-type').trigger('click')

    expect(wrapper.emitted('update:selectedDates')?.at(-1)?.[0]).toEqual(expected)
  })
})
