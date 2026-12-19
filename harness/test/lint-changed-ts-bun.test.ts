/**
 * The opt-in Bun path of the TypeScript branch: TVRMSMITH_TS_LINTER=bun, which hands each
 * untyped package to `bun lint` through linters/bun-lint.sh and everything else to ESLint.
 *
 * Two halves. The wiring cases stub both linters and drive lint-changed.sh, so they pin what the
 * script runs, when it falls back to ESLint and how a broken run reads; they need go, like the
 * other lint-changed cases. The parity cases run the real Bun and the real ESLint over the
 * preset's own fixture cases through the harness layer and require the same findings from both,
 * which is the evidence that the bun path can stand in for ESLint on an untyped package. They need
 * Bun 1.5 or later and the preset's dependencies installed, and they skip without them unless
 * TVRMSMITH_REQUIRE_BUN=1, which CI sets so a missing Bun fails instead of passing quietly.
 */
import { execFileSync, spawnSync } from 'node:child_process'
import {
  chmodSync,
  copyFileSync,
  existsSync,
  mkdirSync,
  mkdtempSync,
  readFileSync,
  realpathSync,
  rmSync,
  symlinkSync,
  writeFileSync,
} from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'
import test, { describe } from 'node:test'
import assert from 'node:assert/strict'

const harness = realpathSync(join(dirname(fileURLToPath(import.meta.url)), '..'))
const script = join(harness, 'lint-changed.sh')
const shim = join(harness, 'linters/bun-lint.sh')
const layer = join(harness, 'eslint-layer.js')
const presetDir = join(harness, '..', 'packages/eslint-config-tvrmsmith')

const noGo = spawnSync('go', ['version'], { stdio: 'ignore' }).status !== 0

type Captured = { status: number | null; stdout: string; stderr: string }

function git(cwd: string, ...args: string[]) {
  return execFileSync('git', args, { cwd, encoding: 'utf8' })
}

function executable(path: string, source: string) {
  writeFileSync(path, source)
  chmodSync(path, 0o755)
}

/**
 * Both stubs append one line per run to $CALLS, so a case can say which linter ran and with what,
 * and both report one finding on line 3 of src/a.js, named for whichever linter wrote it.
 */
const report = (from: string) =>
  `printf '[{"filePath":"%s/src/a.js","messages":[{"ruleId":"no-unused-vars","severity":2,"message":"from ${from}","line":3,"column":7,"endLine":3,"endColumn":8}],"suppressedMessages":[]}]' "$PWD"`

const eslintStub = `#!/bin/sh
echo "eslint $*" >>"$CALLS"
${report('eslint')}
exit 1
`

/**
 * STUB_BUN_MODE picks the run: `lint` reports like the real `bun lint`, `refuse` fails at config
 * load the way bun does when eslint-layer.ts throws, and `crash` fails any other way.
 */
const bunStub = `#!/bin/sh
if [ "$1" = --version ]; then echo "\${STUB_BUN_VERSION:-1.5.0}"; exit 0; fi
echo "bun $* untyped=\${TVRMSMITH_ESLINT_UNTYPED_ONLY:-}" >>"$CALLS"
case "\${STUB_BUN_MODE:-lint}" in
  refuse)
    echo "error: Cannot load the configuration file $2:" >&2
    echo "error: [tvrmsmith] untyped-only run refused: $PWD lints with type information" >&2
    exit 2 ;;
  crash) echo "error: the linter fell over" >&2; exit 2 ;;
esac
echo "Linted 1 file [1.00ms]" >&2
case " $* " in *" --timing "*)
  echo "  wall: 0.5ms finding files and configs, 0.0ms type checking and linting, 4.0ms linting without types, 0.0ms formatting, 9.5ms total, 4 threads" >&2
  echo "  all threads: 0.1ms reading, 1.0ms parsing and binding, 3.0ms in rules" >&2
  echo "  JavaScript: 1 engines loaded 10 modules, 0.1 MB of source, in 2.0ms; peak 40 MB" >&2
  echo "  fast parser: 1 files" >&2 ;;
esac
${report('bun')}
exit 1
`

function fixture() {
  const root = mkdtempSync(join(realpathSync(tmpdir()), 'tvrmsmith-ts-bun-'))
  const repo = join(root, 'repo')
  git(root, 'init', '--quiet', '--initial-branch=main', repo)
  git(repo, 'config', 'user.email', 'test@example.com')
  git(repo, 'config', 'user.name', 'Test')
  git(repo, 'config', 'commit.gpgsign', 'false')
  writeFileSync(join(repo, 'package.json'), '{"name":"example","type":"module"}\n')
  writeFileSync(join(repo, 'eslint.config.js'), 'export default []\n')
  mkdirSync(join(repo, 'src'))
  writeFileSync(join(repo, 'src/a.js'), 'export const a = 1\nexport const b = 2\nconst x = 3\n')
  mkdirSync(join(repo, 'node_modules/.bin'), { recursive: true })
  executable(join(repo, 'node_modules/.bin/eslint'), eslintStub)
  executable(join(root, 'bun'), bunStub)
  writeFileSync(join(repo, '.gitignore'), 'node_modules\n')
  git(repo, 'add', '.')
  git(repo, 'commit', '--quiet', '-m', 'initial')
  writeFileSync(join(repo, 'src/a.js'), 'export const a = 1\nexport const b = 2\nconst x = 4\n')

  const calls = join(root, 'calls')
  writeFileSync(calls, '')
  return {
    root,
    repo,
    calls: () => readFileSync(calls, 'utf8').split('\n').filter(Boolean),
    /** Every line --timings appended to the fixture's timings history, parsed. */
    timings(): { top: Record<string, { name: string; ms: number }[] | undefined> }[] {
      const path = join(root, 'state/coding-standards/timings.jsonl')
      if (!existsSync(path)) return []
      return readFileSync(path, 'utf8')
        .split('\n')
        .filter(Boolean)
        .map((line) => JSON.parse(line))
    },
    lint(env: Record<string, string | undefined>): Captured {
      const result = spawnSync(script, ['--only', 'ts', '--since', 'HEAD'], {
        cwd: repo,
        encoding: 'utf8',
        env: {
          ...process.env,
          TVRMSMITH_REGISTRY_KEY: undefined,
          TVRMSMITH_WAIVERS: join(root, 'waivers.jsonl'),
          XDG_CACHE_HOME: join(root, 'cache'),
          XDG_STATE_HOME: join(root, 'state'),
          NM_GATE: undefined,
          TVRMSMITH_TS_LINTER: 'bun',
          TVRMSMITH_BUN: join(root, 'bun'),
          CALLS: calls,
          ...env,
        },
        stdio: ['ignore', 'pipe', 'pipe'],
      })
      return { status: result.status, stdout: result.stdout, stderr: result.stderr }
    },
    cleanup: () => rmSync(root, { recursive: true, force: true }),
  }
}

describe('TVRMSMITH_TS_LINTER=bun, wired through lint-changed.sh', { skip: noGo && 'no go on PATH' }, () => {
  test('lints an untyped package with bun, and its finding blocks', () => {
    const f = fixture()
    try {
      const { status, stdout, stderr } = f.lint({})
      assert.equal(status, 2, `stdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.match(stdout, /^src\/a\.js:3:7: no-unused-vars: from bun$/m)
      // The flags ESLint gets, plus the two that keep bun to the linter and off typed rules, and
      // the variable that has the layer refuse a typed package.
      assert.deepEqual(f.calls(), [
        `bun lint --no-script --no-type-aware --config ${layer} --format json --no-warn-ignored src/a.js untyped=1`,
      ])
      // bun's own one-line summary is dropped: ESLint says nothing on a run like this.
      assert.doesNotMatch(stderr, /Linted 1 file/)
    } finally {
      f.cleanup()
    }
  })

  test('hands a package that lints with types to ESLint, quietly', () => {
    const f = fixture()
    try {
      const { status, stdout, stderr } = f.lint({ STUB_BUN_MODE: 'refuse' })
      assert.equal(status, 2, `stdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.match(stdout, /^src\/a\.js:3:7: no-unused-vars: from eslint$/m)
      assert.equal(f.calls().length, 2)
      assert.match(f.calls()[1], /^eslint --config \S+ --format json --no-warn-ignored src\/a\.js$/)
      // The refusal is the expected cue here, not an error for the reader.
      assert.doesNotMatch(stderr, /refused|Cannot load/)
    } finally {
      f.cleanup()
    }
  })

  test('falls back to ESLint, and says so, with a bun older than 1.5', () => {
    const f = fixture()
    try {
      const { status, stdout, stderr } = f.lint({ STUB_BUN_VERSION: '1.4.5' })
      assert.equal(status, 2, `stdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.match(stdout, /from eslint$/m)
      assert.deepEqual(
        f.calls().map((line) => line.split(' ')[0]),
        ['eslint'],
      )
      assert.match(stderr, /needs bun 1\.5 or later \(found: 1\.4\.5\); linting with ESLint/)
    } finally {
      f.cleanup()
    }
  })

  test('falls back to ESLint, and says so, with no bun at all', () => {
    const f = fixture()
    try {
      const { status, stdout, stderr } = f.lint({ TVRMSMITH_BUN: join(f.root, 'no-such-bun') })
      assert.equal(status, 2, `stdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.match(stdout, /from eslint$/m)
      assert.match(stderr, /needs bun 1\.5 or later \(found: none\)/)
    } finally {
      f.cleanup()
    }
  })

  test('breaks the gate, not ESLint, when bun fails some other way', () => {
    const f = fixture()
    try {
      const { status, stdout, stderr } = f.lint({ STUB_BUN_MODE: 'crash' })
      // 1: nothing was linted. Falling back here would hide a broken bun behind a passing run.
      assert.equal(status, 1, `stdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.equal(f.calls().length, 1)
      assert.match(stderr, /the linter fell over/)
    } finally {
      f.cleanup()
    }
  })

  test('--timings asks bun for its phases and they reach the breakdown, not stderr', () => {
    const f = fixture()
    try {
      const { status, stdout, stderr } = f.lint({ TVRMSMITH_LINT_TIMINGS: '1' })
      assert.equal(status, 2, `stdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.match(f.calls()[0], /^bun lint --no-script --no-type-aware --timing /)
      assert.doesNotMatch(stderr, /^ {2}(wall|all threads|JavaScript|fast parser):/m)
      assert.match(stderr, /ts: slowest 7 of 7 bun lint phases/)
      assert.doesNotMatch(stderr, /older than 9/, 'bun ran the package, so ESLint\'s version says nothing')
      const [line] = f.timings()
      assert.deepEqual(
        line.top['ts/bun']?.map((e) => e.name),
        ['(not in a named phase)', 'linting without types', 'in rules (threads)'],
      )
      assert.equal(line.top.ts, undefined, 'bun gives no per-rule times to list under ts')
    } finally {
      f.cleanup()
    }
  })

  test('without --timings bun is not asked for its phases', () => {
    const f = fixture()
    try {
      f.lint({})
      assert.doesNotMatch(f.calls()[0], /--timing/)
      assert.equal(f.timings().length, 0)
    } finally {
      f.cleanup()
    }
  })

  test('--timings on a package ESLint takes over records no bun phases', () => {
    const f = fixture()
    try {
      const { status, stdout, stderr } = f.lint({ TVRMSMITH_LINT_TIMINGS: '1', STUB_BUN_MODE: 'refuse' })
      assert.equal(status, 2, `stdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.match(stdout, /from eslint$/m)
      const [line] = f.timings()
      assert.equal(line.top['ts/bun'], undefined)
      assert.doesNotMatch(stderr, /bun lint phases/)
    } finally {
      f.cleanup()
    }
  })

  test('leaves ESLint the default: unset, bun never runs', () => {
    const f = fixture()
    try {
      const { status, stdout } = f.lint({ TVRMSMITH_TS_LINTER: undefined })
      assert.equal(status, 2)
      assert.match(stdout, /from eslint$/m)
      assert.deepEqual(
        f.calls().map((line) => line.split(' ')[0]),
        ['eslint'],
      )
    } finally {
      f.cleanup()
    }
  })
})

const bun = process.env.TVRMSMITH_BUN || 'bun'
const bunVersion = spawnSync(bun, ['--version'], { encoding: 'utf8' }).stdout?.trim() ?? ''
const [bunMajor = 0, bunMinor = 0] = bunVersion.split('.').map(Number)
const hasBun = bunMajor > 1 || (bunMajor === 1 && bunMinor >= 5)
const presetEslint = join(presetDir, 'node_modules/.bin/eslint')
const presetInstalled = existsSync(presetEslint)
const requireBun = process.env.TVRMSMITH_REQUIRE_BUN === '1'
const realSkip =
  !requireBun &&
  ((!hasBun && `no bun 1.5 or later (found: ${bunVersion || 'none'})`) ||
    (!presetInstalled && 'packages/eslint-config-tvrmsmith has no node_modules'))

type Case = {
  rule: string
  selector?: { message: string }
  scope: 'test' | 'source'
  compliantScope?: 'e2e'
  violating: string
  compliant: string
}
type Message = {
  ruleId: string | null
  severity: number
  message: string
  line?: number
  column?: number
  endLine?: number
  endColumn?: number
}
type Result = { filePath: string; messages: Message[] }
type Config = { rules?: Record<string, unknown> }

/** The rule ids the layer gives the preset, as eslint-layer.ts's namespacePreset renames them. */
function layered(rule: string) {
  const slash = rule.lastIndexOf('/')
  if (slash === -1) return rule
  const plugin = rule.slice(0, slash)
  return plugin === 'tvrmsmith' ? rule : `tvrmsmith-${plugin.replace(/^@/, '').replace(/\//g, '-')}${rule.slice(slash)}`
}

const fileFor = (scope: 'test' | 'source' | 'e2e', id: string) =>
  scope === 'test' ? `src/c${id}.test.tsx` : scope === 'e2e' ? `e2e/c${id}.spec.ts` : `src/C${id}.tsx`

/**
 * A package of the preset's fixture cases, each sample in its own file, linking the preset's own
 * node_modules for ESLint, the parser and the types the samples import.
 */
function casePackage(typed: boolean) {
  const root = mkdtempSync(join(realpathSync(tmpdir()), 'tvrmsmith-bun-parity-'))
  mkdirSync(join(root, 'src'))
  mkdirSync(join(root, 'e2e'))
  symlinkSync(join(presetDir, 'node_modules'), join(root, 'node_modules'))
  writeFileSync(join(root, 'package.json'), '{"name":"bun-parity","private":true,"type":"module"}\n')
  copyFileSync(join(presetDir, 'test/fixture-package/tsconfig.json'), join(root, 'tsconfig.json'))
  const types = typed ? ', projectService: true, tsconfigRootDir: import.meta.dirname' : ''
  writeFileSync(
    join(root, 'eslint.config.js'),
    `import tsParser from '@typescript-eslint/parser'
export default [
  { ignores: ['eslint.config.js'] },
  {
    files: ['**/*.{ts,tsx}'],
    languageOptions: { parser: tsParser, parserOptions: { ecmaFeatures: { jsx: true }, sourceType: 'module'${types} } },
  },
]
`,
  )
  return root
}

function run(cmd: string, args: string[], cwd: string, env: Record<string, string> = {}) {
  const result = spawnSync(cmd, args, {
    cwd,
    encoding: 'utf8',
    maxBuffer: 256 * 1024 * 1024,
    env: { ...process.env, ESLINT_USE_FLAT_CONFIG: 'true', ...env },
  })
  return { status: result.status, results: parse(result.stdout), stderr: result.stderr }
}

function parse(stdout: string): Result[] {
  try {
    return JSON.parse(stdout) as Result[]
  } catch {
    return []
  }
}

/** Every finding as one comparable line, path relative to the package, in a stable order. */
function findings(results: Result[], root: string) {
  return results
    .flatMap((r) =>
      r.messages.map((m) =>
        [r.filePath.slice(root.length + 1), m.line, m.column, m.endLine, m.endColumn, m.ruleId, m.severity, m.message].join(' | '),
      ),
    )
    .sort()
}

/** A stand-in ESLint that fails the case if bun-lint.sh falls back when it should not. */
function noFallback(root: string) {
  const path = join(root, 'no-fallback')
  executable(path, '#!/bin/sh\necho "bun-lint.sh fell back to ESLint" >&2\nexit 3\n')
  return path
}

const flags = (files: string[]) => ['--config', layer, '--format', 'json', '--no-warn-ignored', ...files]

describe('bun lint against ESLint, on the preset’s own cases', { skip: realSkip }, async () => {
  const { cases, preambles } = (await import(join(presetDir, 'test/cases.ts'))) as {
    cases: Case[]
    preambles: Record<string, string>
  }
  const typedConfigs = (await import(join(presetDir, 'typed.ts'))).default as Config[]
  const typedRules = new Set(
    typedConfigs.flatMap((c) =>
      Object.entries(c.rules ?? {})
        .filter(([, setting]) => (Array.isArray(setting) ? setting[0] : setting) !== 'off')
        .map(([rule]) => rule),
    ),
  )

  test('untyped: the same findings from both, and every case upheld', (t) => {
    assert.ok(hasBun, `TVRMSMITH_REQUIRE_BUN=1 but no bun 1.5 or later (found: ${bunVersion || 'none'})`)
    assert.ok(presetInstalled, 'TVRMSMITH_REQUIRE_BUN=1 but packages/eslint-config-tvrmsmith has no node_modules')
    const root = casePackage(false)
    try {
      const expected: { file: string; rule: string; message?: string; fires: boolean }[] = []
      cases.forEach((c, i) => {
        if (typedRules.has(c.rule)) return
        const samples = [
          [c.violating, c.scope, 'v', true],
          [c.compliant, c.compliantScope ?? c.scope, 'c', false],
        ] as const
        for (const [code, scope, kind, fires] of samples) {
          const file = fileFor(scope, `${i}${kind}`)
          writeFileSync(join(root, file), preambles[scope] + code)
          expected.push({ file, rule: layered(c.rule), message: c.selector?.message, fires })
        }
      })
      const files = expected.map((e) => e.file)

      const eslint = run(presetEslint, flags(files), root)
      const viaBun = run(shim, flags(files), root, {
        TVRMSMITH_BUN: bun,
        TVRMSMITH_BUN_LINT_ESLINT: noFallback(root),
      })
      assert.ok(eslint.status === 0 || eslint.status === 1, `ESLint failed:\n${eslint.stderr}`)
      assert.ok(viaBun.status === 0 || viaBun.status === 1, `bun-lint.sh failed:\n${viaBun.stderr}`)

      const fromEslint = findings(eslint.results, root)
      const fromBun = findings(viaBun.results, root)
      assert.ok(fromEslint.length > files.length / 2, `ESLint found only ${fromEslint.length} problems`)
      assert.deepEqual(fromBun, fromEslint)

      // Matching ESLint is the claim; this is what it buys. Every case the preset suite pins holds
      // under bun too: the rule fires on its violating sample and stays quiet on its compliant one.
      const byFile = new Map(viaBun.results.map((r) => [r.filePath.slice(root.length + 1), r.messages]))
      const wrong = expected.filter(({ file, rule, message, fires }) => {
        const hit = (byFile.get(file) ?? []).some((m) => m.ruleId === rule && (!message || m.message === message))
        return hit !== fires
      })
      assert.deepEqual(wrong, [])
      t.diagnostic(`${files.length} files, ${fromBun.length} findings, identical from both`)
    } finally {
      rmSync(root, { recursive: true, force: true })
    }
  })

  test('timing: bun lint --timing still prints the phase lines the breakdown reads', () => {
    assert.ok(hasBun, `TVRMSMITH_REQUIRE_BUN=1 but no bun 1.5 or later (found: ${bunVersion || 'none'})`)
    assert.ok(presetInstalled, 'TVRMSMITH_REQUIRE_BUN=1 but packages/eslint-config-tvrmsmith has no node_modules')
    const root = casePackage(false)
    try {
      const file = fileFor('source', 'timing')
      writeFileSync(join(root, file), preambles.source + 'export const a = 1\n')
      const timing = join(root, 'phases')
      const viaBun = run(shim, flags([file]), root, {
        TVRMSMITH_BUN: bun,
        TVRMSMITH_BUN_LINT_ESLINT: noFallback(root),
        TVRMSMITH_BUN_LINT_TIMING: timing,
      })
      assert.ok(viaBun.status === 0 || viaBun.status === 1, `bun-lint.sh failed:\n${viaBun.stderr}`)
      const phases = readFileSync(timing, 'utf8')
      // The shapes parseBunTiming in lint/cmd/lint-changed/timings.go reads.
      assert.match(phases, /^ {2}wall: [0-9.]+ms finding files and configs, .*, [0-9.]+ms total, /m)
      assert.match(phases, /^ {2}all threads: .*[0-9.]+ms in rules$/m)
      assert.match(phases, /^ {2}JavaScript: .* in [0-9.]+ms/m)
      assert.doesNotMatch(viaBun.stderr, /wall:/)
    } finally {
      rmSync(root, { recursive: true, force: true })
    }
  })

  test('typed: the package goes to ESLint, so no typed finding is lost', () => {
    assert.ok(hasBun, `TVRMSMITH_REQUIRE_BUN=1 but no bun 1.5 or later (found: ${bunVersion || 'none'})`)
    const root = casePackage(true)
    try {
      // The sonarjs typed rules are the ones bun drops without a word, so they make the case.
      const sonar = cases
        .map((c, i) => ({ c, i }))
        .filter(({ c }) => typedRules.has(c.rule) && c.rule.startsWith('sonarjs/'))
      assert.ok(sonar.length > 0, 'the preset has no typed sonarjs case left to test with')
      const files = sonar.map(({ c, i }) => {
        const file = fileFor(c.scope, `${i}v`)
        writeFileSync(join(root, file), preambles[c.scope === 'test' ? 'typedTest' : 'typedSource'] + c.violating)
        return file
      })

      const eslint = run(presetEslint, flags(files), root)
      const viaBun = run(shim, flags(files), root, { TVRMSMITH_BUN: bun, TVRMSMITH_BUN_LINT_ESLINT: presetEslint })
      assert.ok(eslint.status === 0 || eslint.status === 1, `ESLint failed:\n${eslint.stderr}`)
      assert.ok(viaBun.status === 0 || viaBun.status === 1, `bun-lint.sh failed:\n${viaBun.stderr}`)
      assert.deepEqual(findings(viaBun.results, root), findings(eslint.results, root))

      const fired = new Set(viaBun.results.flatMap((r) => r.messages.map((m) => m.ruleId)))
      const missing = sonar.map(({ c }) => layered(c.rule)).filter((rule) => !fired.has(rule))
      assert.deepEqual(missing, [], 'every typed sonarjs case fires through the bun path')
    } finally {
      rmSync(root, { recursive: true, force: true })
    }
  })
})
