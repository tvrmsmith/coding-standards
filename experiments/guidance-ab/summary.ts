/**
 * Reduces the per-branch measurements to the per-group statistics the report prints.
 */
import type { Metrics } from './analyze.ts'
import { formatEstimate } from './format.ts'
import type { AspectReport } from './sources/review-ab.ts'
import { bootstrapCi, bootstrapDiffCi, mean, median, shareNonzero } from './stats.ts'
import type { Interval, Statistic } from './stats.ts'

export type Cell = { n: number, median: number | null, medianCi: Interval, mean: number | null, meanCi: Interval, shareNonzero: number | null }

/** the part of a branch report a summary reads */
export type Measured = { group: string, stratum: string | null, compliance: boolean | null, aspects: Record<string, AspectReport | null>, sections: Record<string, number>, metrics: Metrics }

type Basis = { groups: string[], branches: Measured[], seed: number }

export type Diff = {
  median: number | null, medianCi: Interval, mean: number | null, meanCi: Interval, shareNonzero: number | null, shareNonzeroCi: Interval,
}

type Cells = Record<string, Record<string, Cell>>

type AspectCut = { primary: boolean, pinned: boolean, groups: Cells }

export type Summary = {
  summary: Cells, diff: Record<string, Diff>, compliance: Record<string, { loaded: number, total: number, unknown: number }>,
  byStratum: Record<string, Cells>, byAspect: Record<string, AspectCut>, byReviewAgent: Record<string, Record<string, Cells>>,
  bySection: Cells,
}

type AspectField = 'critical' | 'important' | 'suggestion' | 'cost'

/** Reads each summary metric off a branch's measurements. */
const METRICS: Record<string, (branch: Measured) => number | null | undefined> = {
  lintFirstRun: ({ metrics }) => metrics.lintFirstRun,
  lintPreCommit: ({ metrics }) => metrics.lintPreCommit,
  blockedCommits: ({ metrics }) => metrics.blockedCommits,
  reviewError: ({ metrics }) => metrics.reviewError,
  reviewWarning: ({ metrics }) => metrics.reviewWarning,
  reviewInfo: ({ metrics }) => metrics.reviewInfo,
  reviewUniqueError: ({ metrics }) => metrics.reviewUniqueError,
  reviewUniqueWarning: ({ metrics }) => metrics.reviewUniqueWarning,
  reviewUniqueInfo: ({ metrics }) => metrics.reviewUniqueInfo,
  reviewRounds: ({ metrics }) => metrics.reviewRounds,
  implCost: ({ metrics }) => metrics.implTokens?.cost,
  pipelineCost: ({ metrics }) => metrics.pipelineTokens?.cost,
  totalCost: ({ metrics }) => metrics.totalCost,
  wallSeconds: ({ metrics }) => metrics.wallSeconds,
}

const SEVERITIES: AspectField[] = ['critical', 'important', 'suggestion']

/** The review aspects the design names as primary, which the others only supplement. */
const PRIMARY_ASPECTS = new Set(['standards', 'comments', 'error-handling', 'tests-quality'])

const STRATA = ['small', 'medium', 'large']

const STATISTICS = { median, mean, shareNonzero }

export function cell(values: number[], seed: number): Cell {
  const some = values.length > 0
  const withCi = (statistic: Statistic) => (some ? bootstrapCi(values, statistic, { seed }) : null)
  return {
    n: values.length,
    median: median(values),
    medianCi: withCi(median),
    mean: mean(values),
    meanCi: withCi(mean),
    shareNonzero: shareNonzero(values),
  }
}

const present = (value: number | null | undefined): value is number => value != null

/**
 * Every summary metric's cell per group, the second group's difference from the first, and the same
 * cells within each size stratum.
 */
export function summarize({ groups, branches, seed }: Basis): Summary {
  const diff = Object.fromEntries(
    Object.keys(METRICS).map((metric) => [metric, difference(metricValues(branches, groups[0], metric), metricValues(branches, groups[1], metric), seed)]),
  )
  const compliance = Object.fromEntries(
    groups.map((group) => {
      const own = branches.filter((branch) => branch.group === group)
      return [group, { loaded: own.filter((branch) => branch.compliance === true).length, total: own.length, unknown: own.filter((branch) => branch.compliance === null).length }]
    }),
  )
  const byStratum = Object.fromEntries(
    STRATA.map((stratum) => [stratum, metricCells(groups, branches.filter((branch) => branch.stratum === stratum), seed)]),
  )
  return { summary: metricCells(groups, branches, seed), diff, compliance, byStratum, ...aspectCuts(groups, branches, seed), bySection: sectionCuts(groups, branches, seed) }
}

/**
 * The aspects named by any branch, each reported per group, and per review agent when the aspect ran
 * under more than one arm. A branch with no result for an aspect is left out of it.
 */
function aspectCuts(groups: string[], branches: Measured[], seed: number) {
  const byAspect: Record<string, AspectCut> = {}
  const byReviewAgent: Record<string, Record<string, Cells>> = {}
  const names = new Set(branches.flatMap((branch) => Object.keys(branch.aspects)))
  for (const aspect of names) {
    const reported = branches.flatMap((branch) => (branch.aspects[aspect] ? [{ group: branch.group, ...branch.aspects[aspect] }] : []))
    const pinned = reported.some((entry) => entry.pinned)
    byAspect[aspect] = {
      primary: PRIMARY_ASPECTS.has(aspect),
      pinned,
      groups: Object.fromEntries(groups.map((group) => [group, aspectCells(reported.filter((entry) => entry.group === group), [...SEVERITIES, 'cost'], seed)])),
    }
    if (pinned) continue
    byReviewAgent[aspect] = Object.fromEntries(
      [...new Set(reported.map((entry) => entry.arm))].map((arm) => [
        arm,
        Object.fromEntries(groups.map((group) => [group, aspectCells(reported.filter((entry) => entry.group === group && entry.arm === arm), SEVERITIES, seed)])),
      ]),
    )
  }
  return { byAspect, byReviewAgent }
}

/**
 * Each review section tag's count per group, every branch in the group contributing a zero when it
 * has no finding under the tag.
 */
function sectionCuts(groups: string[], branches: Measured[], seed: number) {
  const tags = new Set(branches.flatMap((branch) => Object.keys(branch.sections)))
  return Object.fromEntries(
    [...tags].map((tag) => [
      tag,
      Object.fromEntries(groups.map((group) => [group, cell(branches.filter((branch) => branch.group === group).map((branch) => branch.sections[tag] ?? 0), seed)])),
    ]),
  )
}

function aspectCells(entries: AspectReport[], fields: AspectField[], seed: number) {
  return Object.fromEntries(fields.map((field) => [field, cell(entries.map((entry) => entry[field]).filter(present), seed)]))
}

function metricCells(groups: string[], branches: Measured[], seed: number) {
  return Object.fromEntries(
    groups.map((group) => [group, Object.fromEntries(Object.keys(METRICS).map((metric) => [metric, cell(metricValues(branches, group, metric), seed)]))]),
  )
}

/** The group's recorded values of the metric. */
function metricValues(branches: Measured[], group: string, metric: string) {
  return branches.filter((branch) => branch.group === group).map(METRICS[metric]).filter(present)
}

/**
 * The statistics of `b` minus those of `a`, null where either side has no values.
 */
function difference(a: number[], b: number[], seed: number): Diff {
  const ci = (name: keyof typeof STATISTICS) => bootstrapDiffCi(a, b, STATISTICS[name], { seed })
  const point = (name: keyof typeof STATISTICS) => {
    const pointA = STATISTICS[name](a)
    const pointB = STATISTICS[name](b)
    return pointA == null || pointB == null ? null : pointB - pointA
  }
  return {
    median: point('median'),
    medianCi: ci('median'),
    mean: point('mean'),
    meanCi: ci('mean'),
    shareNonzero: point('shareNonzero'),
    shareNonzeroCi: ci('shareNonzero'),
  }
}

export type Rule = { metric: string, statistic: 'median' | 'mean' | 'shareNonzero', favour: 'lower', margin: number }

export type Verdict = { rule: Rule | null, outcome: string, detail: string }

/**
 * Which arm the rule favours, from the interval of the second group's statistic minus the first's:
 * wholly below the negative margin favours the second group, wholly above the margin the first.
 */
export function verdict(rule: Rule | null, groups: string[], diff: Record<string, Diff>): Verdict {
  if (!rule) return { rule, outcome: 'not-set', detail: 'no decision rule is set' }
  const point = diff[rule.metric][rule.statistic]
  const ciKey: `${Rule['statistic']}Ci` = `${rule.statistic}Ci`
  const ci = diff[rule.metric][ciKey]
  const outcome = ci && ci.hi < -rule.margin ? groups[1] : ci && ci.lo > rule.margin ? groups[0] : 'inconclusive'
  const detail = `${rule.metric} ${rule.statistic}, ${groups[1]} minus ${groups[0]}: ${formatEstimate(point, ci)} against margin ${rule.margin}`
  return { rule, outcome, detail }
}
