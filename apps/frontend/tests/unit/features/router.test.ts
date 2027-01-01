import { describe, expect, it } from 'vitest'
import type { LocationQuery } from 'vue-router'
import { isLegacyRootSearch, router } from '../../../src/router'

Object.defineProperty(window, 'scrollTo', { value: () => {}, writable: true })

describe('frontend routes', () => {
  it('keeps the product index and flight search on separate routes', () => {
    expect(router.resolve('/').name).toBe('home')
    expect(router.resolve('/search').name).toBe('search')
    expect(router.resolve('/explore').name).toBe('explore')
    expect(router.resolve('/build-route').name).toBe('build-route')
    expect(router.resolve('/optimize-trip').name).toBe('optimize-trip')
    expect(typeof router.resolve('/explore').matched[0]?.components?.default).toBe('function')
  })

  it('keeps the selected trip when the active Search link is clicked', async () => {
    const trip = '/search?origins=AMS&destinations=DUB&dates=2099-04-10&tripType=return&returnDates=2099-04-20&adults=2&cabinClass=business&outboundLegId=out'
    await router.push(trip)
    document.title = 'Aveon · 26 flights from AMS to DUB'
    await router.push('/search')
    expect(router.currentRoute.value.fullPath).toBe(trip)
    expect(document.title).toBe('Aveon · 26 flights from AMS to DUB')
  })

  it('keeps the results title while editing the search draft', async () => {
    await router.push('/search?origins=DUB&destinations=AMS&dates=2099-04-10')
    document.title = 'Aveon · 12 flights from DUB to AMS'
    await router.replace({ query: { ...router.currentRoute.value.query, adults: '2', prefill: 'true' } })
    expect(document.title).toBe('Aveon · 12 flights from DUB to AMS')
  })

  it('redirects old multi-destination links to the matching standalone page', async () => {
    await router.push('/multi-destination?searchId=optimizer-1')
    expect(router.currentRoute.value.path).toBe('/optimize-trip')
    expect(router.currentRoute.value.query).toEqual({ searchId: 'optimizer-1' })

    await router.push('/multi-destination?mode=optimize&campaign=shared')
    expect(router.currentRoute.value.path).toBe('/optimize-trip')
    expect(router.currentRoute.value.query).toEqual({ campaign: 'shared' })

    await router.push('/multi-destination?mode=ordered&route=DUB,AMS&prefill=true')
    expect(router.currentRoute.value.path).toBe('/build-route')
    expect(router.currentRoute.value.query).toEqual({ route: 'DUB,AMS', prefill: 'true' })

    await router.push('/multi-destination')
    expect(router.currentRoute.value.path).toBe('/build-route')
    expect(router.currentRoute.value.query).toEqual({})
  })

  it('redirects legacy root search URLs while leaving ordinary index queries alone', async () => {
    expect(isLegacyRootSearch('/', { origins: 'DUB', dates: '2026-09-01' } as LocationQuery)).toBe(true)
    expect(isLegacyRootSearch('/', { campaign: 'launch' } as LocationQuery)).toBe(false)
    expect(isLegacyRootSearch('/search', { origins: 'DUB' } as LocationQuery)).toBe(false)

    await router.push('/?origins=DUB&destinations=AMS&dates=2026-09-01')
    expect(router.currentRoute.value.path).toBe('/search')
    expect(router.currentRoute.value.query).toMatchObject({
      origins: 'DUB',
      destinations: 'AMS',
      dates: '2026-09-01',
    })

    await router.push('/?campaign=launch')
    expect(router.currentRoute.value.path).toBe('/')
    expect(router.currentRoute.value.query.campaign).toBe('launch')
  })
})
