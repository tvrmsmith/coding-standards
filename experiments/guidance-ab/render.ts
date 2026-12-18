/**
 * Renders the guidance A/B report as plain text for a terminal.
 */
import type { Report } from './analyze.ts'
import { formatEstimate, formatNumber } from './format.ts'
import type { Source } from './sources/transcripts.ts'
import type { Interval } from './stats.ts'
import type { Cell } from './summary.ts'

/**
 * @param report an `analyze` report
 */
export function render(report: Report): string {
  const { mode, groups, caveat, compliance, summary, diff, excluded, armCheck, verdict, sources } = report
  const totals = Object.keys(diff).map((metric) => [
    metric,
    ...groups.map((group) => cellText(summary[group][metric])),
    formatEstimate(diff[metric].median, diff[metric].medianCi),
  ])
  const sections = [
    [`guidance A/B report, mode: ${mode}`],
    caveat ? [caveat] : [],
    ['Sources', ...sourceLines(sources)],
    groups.map((group) => `${group}: ${compliance[group].loaded}/${compliance[group].total} loaded (${compliance[group].unknown} unknown)`),
    ['Totals', ...table(['metric', ...groups, `diff (${groups[1]} - ${groups[0]})`], totals)],
    ...cuts(report),
    ['Excluded', ...excludedLines(excluded, groups)],
    armCheck ? armCheckLines(armCheck) : [],
    [verdict && verdict.outcome !== 'not-set' ? `Decision rule: ${verdict.outcome}: ${verdict.detail}` : 'Decision rule: not set'],
  ]
  return `${sections.filter((lines) => lines.length).map((lines) => lines.join('\n')).join('\n\n')}\n`
}

function cellText({ median, medianCi }: { median: number | null, medianCi: Interval }) {
  return formatEstimate(median, medianCi)
}

/**
 * Left-aligned columns under a header row.
 */
function table(header: string[], rows: string[][]) {
  const all = [header, ...rows]
  const widths = header.map((_, column) => Math.max(...all.map((row) => row[column].length)))
  return all.map((row) => row.map((text, column) => text.padEnd(widths[column])).join('  ').trimEnd())
}

/**
 * One table per cut, each row a label and the median of each group's cell. An empty cut prints nothing.
 */
function cuts({ groups, byStratum, byAspect, byReviewAgent, bySection }: Report): string[][] {
  const row = (label: string, perGroup: Record<string, Cell>): string[] => [label, ...groups.map((group) => cellText(perGroup[group]))]
  const fieldRows = (label: string, perGroup: Record<string, Record<string, Cell>>): string[][] =>
    Object.keys(perGroup[groups[0]]).map((field) => row(`${label} ${field}`, Object.fromEntries(groups.map((group) => [group, perGroup[group][field]]))))
  const stratum = Object.entries(byStratum).flatMap(([name, perGroup]) => fieldRows(name, perGroup))
  const aspect = Object.entries(byAspect).flatMap(([name, { primary, pinned, groups: perGroup }]) =>
    fieldRows(`${name}${primary ? ' (primary)' : ''}${pinned ? ' (pinned)' : ''}`, perGroup),
  )
  const agent = Object.entries(byReviewAgent).flatMap(([name, arms]) =>
    Object.entries(arms).flatMap(([arm, perGroup]) => fieldRows(`${name} ${arm}`, perGroup)),
  )
  const section = Object.entries(bySection).map(([tag, perGroup]) => row(tag, perGroup))
  const titled: [string, string[][]][] = [
    ['By stratum', stratum],
    ['By aspect', aspect],
    ['By review agent', agent],
    ['By section', section],
  ]
  return titled
    .filter(([, rows]) => rows.length)
    .map(([title, rows]) => [title, ...table(['', ...groups], rows)])
}

function excludedLines(excluded: { group: string | null, reason: string }[], groups: string[]) {
  if (!excluded.length) return ['none']
  const reasons = [...new Set(excluded.map(({ reason }) => reason))]
  return reasons.map((reason) => {
    const counts = [...groups, null].map((group): [string, number] => [group ?? 'no group', excluded.filter((e) => e.reason === reason && e.group === group).length])
    return `${reason}: ${counts.filter(([, n]) => n).map(([name, n]) => `${name} ${n}`).join(', ')}`
  })
}

/**
 * One line per input: `not found`, or how many rows it yielded and how many it skipped.
 */
function sourceLines(sources: Record<string, Source>) {
  return Object.entries(sources).map(([name, { present, rows, skipped }]) => {
    if (!present) return `${name}: not found`
    return `${name}: ${rows} rows${skipped ? `, ${skipped} skipped` : ''}`
  })
}

function armCheckLines({ ratio, hashMismatches }: { ratio: Record<string, number>, hashMismatches: unknown[] }) {
  const arms = Object.entries(ratio).map(([arm, n]) => `${arm} ${formatNumber(n)}`).join(', ')
  return ['Arm check', `arm ratio: ${arms}`, `hash mismatches: ${hashMismatches.length}`]
}
