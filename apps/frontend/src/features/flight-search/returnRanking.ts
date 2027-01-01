import type { SearchResult } from './types'

export type ReturnRanking = 'best' | 'cheapest' | 'fastest'

export const returnRankingOptions: Array<{ value: ReturnRanking; label: string }> = [
  { value: 'best', label: 'Recommended' },
  { value: 'cheapest', label: 'Cheapest' },
  { value: 'fastest', label: 'Fastest' },
]

const getPrice = (result: SearchResult) => result.priceOptions[0]?.totalPrice.amount ?? Number.POSITIVE_INFINITY
const getStopCount = (result: SearchResult) => result.legs.reduce(
  (count, leg) => count + Math.max(leg.segments.length - 1, 0),
  0,
)

export const returnDuration = (result: SearchResult) =>
  result.legs[result.legs.length - 1]?.durationMinutes ?? result.totalDurationMinutes

const knownDurationFirst = (left: SearchResult, right: SearchResult) =>
  Number(returnDuration(left) === 0) - Number(returnDuration(right) === 0)

const byDuration = (left: SearchResult, right: SearchResult) =>
  knownDurationFirst(left, right) || returnDuration(left) - returnDuration(right)

const byPriceThenDuration = (left: SearchResult, right: SearchResult) =>
  getPrice(left) - getPrice(right) || byDuration(left, right)

export const rankReturnOptions = (results: SearchResult[], ranking: ReturnRanking) => {
  const ranked = [...results]

  if (ranking === 'cheapest') return ranked.sort(byPriceThenDuration)
  if (ranking === 'fastest') {
    return ranked.sort((left, right) => byDuration(left, right) || getPrice(left) - getPrice(right))
  }

  const lowestPrice = Math.min(...ranked.map(getPrice))
  // Treat an extra hour as meaningful, but scale the penalty to the price range of the trip.
  // This prevents a small saving from promoting a dramatically longer itinerary.
  const timeValuePerHour = Math.min(30, Math.max(10, lowestPrice * 0.1))

  const score = (result: SearchResult) =>
    getPrice(result) +
    returnDuration(result) * timeValuePerHour / 60 +
    getStopCount(result) * timeValuePerHour * 0.75

  return ranked.sort((left, right) => {
    const availability = knownDurationFirst(left, right)
    if (availability) return availability
    const difference = score(left) - score(right)
    // Ignore floating-point noise in ties that are exact in the server's decimal arithmetic.
    return Math.abs(difference) < 1e-9 ? byPriceThenDuration(left, right) : difference
  })
}
