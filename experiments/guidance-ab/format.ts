/**
 * Number and interval text shared by the report's verdict detail and its rendering.
 */
import type { Interval } from './stats.ts'

/** A number with at most 2 decimals and no trailing zeros, or `n/a` for null. */
export function formatNumber(value: number | null | undefined) {
  return value == null ? 'n/a' : String(Number(value.toFixed(2)))
}

/** `<point> [<lo>, <hi>]`, with `n/a` for each missing part. */
export function formatEstimate(point: number | null, ci: Interval) {
  return `${formatNumber(point)} [${formatNumber(ci?.lo)}, ${formatNumber(ci?.hi)}]`
}
