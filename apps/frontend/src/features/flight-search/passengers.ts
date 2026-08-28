export const MIN_ADULTS = 1
export const MAX_ADULTS = 8
export const adultOptions = Array.from(
  { length: MAX_ADULTS - MIN_ADULTS + 1 },
  (_, index) => MIN_ADULTS + index,
)

export const normalizeAdultCount = (value: number, fallback = MIN_ADULTS) => {
  if (!Number.isFinite(value)) return fallback
  return Math.min(MAX_ADULTS, Math.max(MIN_ADULTS, Math.trunc(value)))
}
