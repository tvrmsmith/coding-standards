/**
 * Prices token counts in input-token equivalents, so the pipeline, implementation and review aspect
 * costs stay comparable.
 */

export function tokenCost(input: number, cacheWrite: number, cacheRead: number, output: number) {
  return input + cacheWrite * 1.25 + cacheRead * 0.1 + output * 5
}
