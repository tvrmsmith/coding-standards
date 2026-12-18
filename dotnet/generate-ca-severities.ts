#!/usr/bin/env node
/**
 * Generates the built-in CA severity block, and the two lists that have to agree with it,
 * from one source: the SDK's own rule metadata plus the exclusion table below.
 *
 * Why generated rather than hand-maintained. The same set of ids has to appear in three
 * places, and the three fail differently when they drift:
 *
 *   1. config/Tvrmsmith.Analyzers.globalconfig   — the severities themselves.
 *   2. local/Tvrmsmith.Analyzers.Local.props     — WarningsNotAsErrors. An id missing here
 *      becomes a build *error* wherever the adoption target sets TreatWarningsAsErrors, which is
 *      the one outcome the injection promises never to cause.
 *   3. local/tvrmsmith-scope-changed.sh          — the ids= list. An id missing here escapes
 *      changed-files scoping and reports the whole standing backlog on every build.
 *
 * Only the first announces itself. Generating all three from one list is what keeps the two
 * silent failures from happening.
 *
 * A fourth output, config/Tvrmsmith.Sonar.globalconfig, is written whole: S3776 at warning and
 * every other rule the pinned SonarAnalyzer.CSharp ships at none. Loading Sonar for its one wanted
 * rule turns hundreds of others on at warning, and Sonar's categories contain spaces, which an
 * analyzer config category key cannot express, so the mute has to be per id. Regenerate after a
 * Sonar bump as well as after an SDK bump.
 *
 * S3776 is in neither list above. Both yield it to a target that runs its own Sonar, so
 * Local.props adds it to WarningsNotAsErrors and to the scoping ids only while our copy is loaded.
 *
 * The rule set is read from the SDK, not pinned here, so a dotnet upgrade that adds CA rules
 * picks them up instead of quietly leaving them off. Run this after an SDK bump.
 *
 *   node dotnet/generate-ca-severities.ts          # write
 *   node dotnet/generate-ca-severities.ts --check  # exit 1 if the files are stale
 */

import { execFileSync } from 'node:child_process'
import { existsSync, mkdtempSync, readFileSync, writeFileSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'

const dotnetRoot = dirname(fileURLToPath(import.meta.url))
const config = join(dotnetRoot, 'src/Tvrmsmith.Analyzers/config/Tvrmsmith.Analyzers.globalconfig')
const props = join(dotnetRoot, 'src/Tvrmsmith.Analyzers/local/Tvrmsmith.Analyzers.Local.props')
const scope = join(dotnetRoot, 'src/Tvrmsmith.Analyzers/local/tvrmsmith-scope-changed.sh')
const sonarConfig = join(dotnetRoot, 'src/Tvrmsmith.Analyzers/config/Tvrmsmith.Sonar.globalconfig')
const sonarRule = 'S3776'

type SarifRule = {
  id: string
  defaultConfiguration?: { enabled?: boolean; level?: string }
  shortDescription?: { text?: string }
  fullDescription?: { text?: string }
}

type Sarif = {
  runs: { tool: { driver: { rules?: SarifRule[] }; extensions?: { rules?: SarifRule[] }[] } }[]
}

type QuietRule = { why: 'note' | 'disabled'; text: string }

/**
 * Ids this package owns, plus the four that exist only because we injected at all.
 *
 * A rule whose descriptor carries the NotConfigurable tag, TVRM0009 and every TVRM rule after it,
 * is deliberately absent from all three files. Roslyn ignores a severity entry for it, so the
 * scope list cannot scope it (ChangedFileScope does), and it never becomes an error under
 * TreatWarningsAsErrors, so WarningsNotAsErrors has nothing to demote.
 */
const ours = [
  'TVRM0001',
  'TVRM0002',
  'TVRM0003',
  'TVRM0004',
  'TVRM0005',
  'TVRM0006',
  'TVRM0007',
  'TVRM0008',
  'FAA0001',
  'FAA0002',
  'FAA0003',
  'FAA0004',
]
const injectionArtifacts = ['AD0001', 'CS8032', 'CS8034', 'CS9057']

/**
 * Every quiet CA rule is raised to warning except these. Four reasons, and the distinction
 * between them is the whole argument: "fires a lot" is not on the list, because the pre-commit
 * hook scopes reporting to changed files, so a large standing backlog costs nothing.
 *
 * Measured against the adoption target (a net10.0 monorepo, 608 projects) — see
 * dotfiles-6oy for the numbers behind each claim.
 */
const excluded = {
  // -- The advice is wrong for this code, not merely unwelcome. ------------------------------
  CA2007: 'ConfigureAwait: 62 Microsoft.NET.Sdk.Web projects, and ASP.NET Core has no SynchronizationContext, so the fix is a no-op',
  CA1812: 'uninstantiated internal class: the DI container instantiates them, so every hit is a false positive',
  CA2227: 'read-only collection properties break JSON deserialization targets',
  CA1002: 'do not expose List<T>: DTOs need it for deserialization',
  CA1819: 'properties returning arrays: same, fights the DTO shape',
  CA1062: 'validate public arguments: duplicates the compiler null analysis where nullable is on',
  CA5391: 'antiforgery on MVC controllers: 3 .cshtml files against 119 [ApiController], so no form surface to protect',
  CA1303: 'literals as localized parameters: nothing here is localized',
  CA1724: 'type name matches namespace: unavoidable and harmless in a monorepo this shape',
  CA1515: 'make public types internal: aimed at apps, wrong for cross-project consumption',
  CA1707: 'no underscores in member names: every one of the 7676 hits is a test method, and the naming convention it objects to is the one test-best-practices teaches',

  // -- Obsolete advice. ----------------------------------------------------------------------
  CA1014: 'CLSCompliant attribute: dead concern for modern C#',
  CA1017: 'ComVisible attribute: same',
  CA1716: 'identifiers should not match keywords: the keywords are VB ones, so this is CLS interop again',
  CA2235: 'non-serializable fields: legacy ISerializable',
  CA2237: 'mark ISerializable types: legacy ISerializable',

  // -- Right in principle, wrong too often in practice. ---------------------------------------
  CA2000: 'dispose before losing scope: misreads ownership transfer throughout DI and builder code',

  // -- Style whose recommendation is sometimes actively wrong. --------------------------------
  // Style rules are otherwise kept: an opinion that never misfires is cheap guidance.
  CA1024: 'use properties where appropriate: a GetX() method often signals expense on purpose',
  CA1027: 'mark enums with Flags: guesses intent from values happening to be powers of two',
  CA1028: 'enum storage Int32: wrong whenever byte was chosen for a wire format',
  CA1030: 'use events where appropriate: a naming heuristic on Fire*/Raise*',
  CA1814: 'jagged over multidimensional arrays: situational',
  CA2225: 'operator named alternates: CLS/VB interop, effectively dead',
  CA1711: 'incorrect type-name suffix: 54 of 58 hits demand renaming a *EventHandler, which is the right name for a domain event handler',
  CA1720: 'identifier contains type name: half the hits are the substring misfire on Signed',
}

/**
 * Ask the compiler which CA rules exist and which of them are *quiet*: reporting nothing a build
 * shows unless this config raises them.
 *
 * Two default configurations are quiet, and reading only the first is a bug this generator shipped
 * with. `enabled: false` is the obvious one. `level: "note"` is the subtle one: the rule runs, but
 * note is SARIF's spelling of DiagnosticSeverity.Info, which MSBuild does not print and
 * TreatWarningsAsErrors never touches. Enabled in name, silent in practice. That is the same
 * position FAA0001-0004 are in, and the block above them raises those for exactly this reason.
 */
function probeSdk() {
  const dir = mkdtempSync(join(tmpdir(), 'ca-probe-'))
  try {
    writeFileSync(
      join(dir, 'p.csproj'),
      `<Project Sdk="Microsoft.NET.Sdk">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n    <ErrorLog>$(MSBuildThisFileDirectory)rules.sarif,version=2.1</ErrorLog>\n  </PropertyGroup>\n</Project>\n`,
    )
    writeFileSync(join(dir, 'c.cs'), 'public class C { public void M() { } }\n')
    execFileSync('dotnet', ['build', '-v', 'q', '--nologo'], { cwd: dir, stdio: 'pipe' })

    const rules = rulesIn(join(dir, 'rules.sarif'))

    const quiet = new Map<string, QuietRule>()
    for (const rule of rules) {
      if (!rule.id.startsWith('CA')) continue
      const { enabled = true, level = 'warning' } = rule.defaultConfiguration ?? {}
      if (enabled && level !== 'none' && level !== 'note') continue
      const text = (rule.shortDescription ?? rule.fullDescription ?? {}).text ?? ''
      quiet.set(rule.id, {
        why: enabled ? 'note' : 'disabled',
        text: text.replace(/\s+/g, ' ').trim(),
      })
    }
    return quiet
  } finally {
    rmSync(dir, { recursive: true, force: true })
  }
}

function rulesIn(sarifPath: string) {
  const sarif: Sarif = JSON.parse(readFileSync(sarifPath, 'utf8'))
  return sarif.runs.flatMap((run) => [
    ...(run.tool.driver.rules ?? []),
    ...(run.tool.extensions ?? []).flatMap((e) => e.rules ?? []),
  ])
}

function sonarVersion() {
  const buildProps = readFileSync(join(dotnetRoot, 'Directory.Build.props'), 'utf8')
  const version = /<SonarAnalyzerCSharpVersion>([^<]+)<\/SonarAnalyzerCSharpVersion>/.exec(buildProps)?.[1]
  if (!version) throw new Error('no <SonarAnalyzerCSharpVersion> in Directory.Build.props')
  return version
}

/**
 * Every Sonar rule id the pinned package ships, enabled or not, so a release that flips a
 * rule's default cannot leak a new blocking rule before this is rerun.
 */
function probeSonar() {
  const dir = mkdtempSync(join(tmpdir(), 'sonar-probe-'))
  try {
    writeFileSync(
      join(dir, 'p.csproj'),
      `<Project Sdk="Microsoft.NET.Sdk">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n    <ErrorLog>$(MSBuildThisFileDirectory)rules.sarif,version=2.1</ErrorLog>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageReference Include="SonarAnalyzer.CSharp" Version="${sonarVersion()}" />\n  </ItemGroup>\n</Project>\n`,
    )
    writeFileSync(join(dir, 'c.cs'), 'public class C { public void M() { } }\n')
    execFileSync('dotnet', ['build', '-v', 'q', '--nologo'], { cwd: dir, stdio: 'pipe' })

    const ids = new Set(rulesIn(join(dir, 'rules.sarif')).map((rule) => rule.id))
    return [...ids].filter((id) => /^S\d+$/.test(id) && id !== sonarRule).sort((a, b) => Number(a.slice(1)) - Number(b.slice(1)))
  } finally {
    rmSync(dir, { recursive: true, force: true })
  }
}

const quietByDefault = probeSdk()
const sonarMuted = probeSonar()
const enabled = [...quietByDefault.keys()].filter((id) => !(id in excluded)).sort()
const skipped = Object.keys(excluded).filter((id) => !quietByDefault.has(id))
const raisedFrom = (why: QuietRule['why']) => enabled.filter((id) => quietByDefault.get(id)!.why === why).length

const START = '# --- BEGIN generated: built-in CA severities (node dotnet/generate-ca-severities.ts) ---'
const END = '# --- END generated: built-in CA severities ---'

function severityBlock() {
  const byReason: string[] = []
  for (const id of enabled) {
    byReason.push(`# ${id} ${quietByDefault.get(id)!.text}\ndotnet_diagnostic.${id}.severity = warning`)
  }

  return [
    START,
    '#',
    `# The ${enabled.length} CA rules the .NET SDK ships *quiet*, minus ${Object.keys(excluded).length} exclusions.`,
    `# Quiet means the build shows nothing without this file: ${raisedFrom('disabled')} of them are disabled`,
    `# outright, and ${raisedFrom('note')} are enabled at note (DiagnosticSeverity.Info), which MSBuild does not`,
    '# print and TreatWarningsAsErrors never touches. Both are raised the same way and for the same',
    '# reason the FAA block above raises its four.',
    '#',
    '# The CA rules that already report at warning or error are deliberately left alone: raising',
    '# them here would also let the changed-files scoping mute them, which would reduce what the',
    '# target repo already reports. A quiet rule reports nothing today, so scoping it costs nothing.',
    '#',
    '# No <Analyzer Include> backs these. The SDK already loads the analyzers; a globalconfig',
    '# configures severity by id and does not care which assembly emits the diagnostic. Setting',
    '# an explicit severity is also what *enables* a rule that ships disabled, which is why this',
    '# reaches the same rules as <AnalysisMode>All</AnalysisMode> without injecting that property.',
    '#',
    '# Warning, never error, for the same reason as every block above.',
    '#',
    '# Excluded, and why:',
    ...Object.entries(excluded).map(([id, why]) => `#   ${id}  ${why}`),
    '',
    ...byReason,
    '',
    END,
  ].join('\n')
}

function sonarFile() {
  return [
    '# Generated by node dotnet/generate-ca-severities.ts from the SonarAnalyzer.CSharp version pinned',
    '# in Directory.Build.props. Do not edit; rerun the script.',
    '#',
    `# ${sonarRule} cognitive complexity on, every other Sonar rule off. ${sonarRule} ships disabled; the line`,
    '# below enables it at Sonar\'s default threshold of 15 for the pinned version, the same default as',
    '# sonarjs/cognitive-complexity. Warning like the rest, which the pre-commit lint blocks on when the',
    '# method touches a changed line (ADR 0010). dotnet/README.md says why this one complexity rule is',
    '# an exception to complexity being the metric gate\'s job.',
    '#',
    '# Loading the package turns hundreds of other rules on at warning, each of which the pre-commit',
    '# lint would block on. Muted per id because Sonar categories contain spaces, which a',
    '# dotnet_analyzer_diagnostic.category key cannot express. Disabled rules are listed too, so a',
    '# release that enables one by default cannot slip past.',
    '#',
    '# Dropped whole when the target repo brings its own Sonar, which then owns every Sonar rule,',
    `# ${sonarRule} included.`,
    '',
    'is_global = true',
    '',
    `dotnet_diagnostic.${sonarRule}.severity = warning`,
    '',
    ...sonarMuted.map((id) => `dotnet_diagnostic.${id}.severity = none`),
    '',
  ].join('\n')
}

function readOrEmpty(path: string) {
  return existsSync(path) ? readFileSync(path, 'utf8') : ''
}

function replaceBetween(text: string, start: string, end: string, body: string) {
  const from = text.indexOf(start)
  if (from === -1) return `${text.trimEnd()}\n\n${body}\n`
  const to = text.indexOf(end, from)
  if (to === -1) throw new Error(`found ${start} with no matching ${end}`)
  return text.slice(0, from) + body + text.slice(to + end.length)
}

const allIds = [...ours, ...enabled]

const edits: [string, string][] = [
  [config, replaceBetween(readFileSync(config, 'utf8'), START, END, severityBlock())],
  [
    props,
    readFileSync(props, 'utf8').replace(
      /(<WarningsNotAsErrors>)[^<]*(<\/WarningsNotAsErrors>)/,
      `$1$(WarningsNotAsErrors);${[...allIds, ...injectionArtifacts].join(';')}$2`,
    ),
  ],
  [
    scope,
    readFileSync(scope, 'utf8').replace(
      /^ids=.*$/m,
      `ids='${allIds.join(' ')}'`,
    ),
  ],
  [sonarConfig, sonarFile()],
]

if (process.argv.includes('--check')) {
  const stale = edits.filter(([path, next]) => readOrEmpty(path) !== next)
  for (const [path] of stale) console.error(`stale: ${path}`)
  console.error(stale.length ? 'run: node dotnet/generate-ca-severities.ts' : 'up to date')
  process.exit(stale.length ? 1 : 0)
}

for (const [path, next] of edits) writeFileSync(path, next)

console.log(`quiet in this SDK: ${quietByDefault.size}`)
console.log(`enabled: ${enabled.length} (${raisedFrom('disabled')} disabled, ${raisedFrom('note')} note)   excluded: ${Object.keys(excluded).length}`)
console.log(`ids carried through all three files: ${allIds.length}`)
console.log(`Sonar rules muted: ${sonarMuted.length}`)
if (skipped.length) {
  console.log(`\nexclusions that no longer match a quiet rule (prune them): ${skipped.join(', ')}`)
}
