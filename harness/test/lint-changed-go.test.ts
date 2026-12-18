/**
 * The Go branch of lint-changed.sh: which repository path it decides to look up, and whether a
 * golangci-lint finding on a changed line stops the commit.
 *
 * The linter is stubbed. What is under test is the script's own wiring — the registry lookup, the
 * flags it hands golangci, and the one `lint-changed` run it folds every module's report into —
 * not what golangci says about a file, and stubbing it keeps the cases at a git fixture and a
 * JSON file instead of a real Go linter.
 *
 * `lint-changed` itself is not stubbed, because the scoping verdict is the thing being pinned.
 * That needs go on PATH, so the cases skip without it.
 */
import { execFile, execFileSync, spawnSync } from 'node:child_process'
import { chmodSync, existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, realpathSync, rmSync, symlinkSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'
import test from 'node:test'
import assert from 'node:assert/strict'

const harness = realpathSync(join(dirname(fileURLToPath(import.meta.url)), '..'))
const script = join(harness, 'lint-changed.sh')
const noGo = spawnSync('go', ['version'], { stdio: 'ignore' }).status !== 0
const skip = noGo && 'no go on PATH'

type Env = Record<string, string | undefined>
type Captured = { status: number | null; stdout: string; stderr: string }

type RunLogLine = {
  ts: number
  findings: Record<string, number>
  repo: string
  branch: string
  head: string
  lang: string
  mode: string
  gate: boolean
  blocked: boolean
}

function git(cwd: string, ...args: string[]) {
  return execFileSync('git', args, { cwd, encoding: 'utf8' })
}

/**
 * Stands in for the personal golangci-lint binary. It writes one issue to the file named by
 * `--output.json.path`, at the line and column the case asks for, and exits `STUB_EXIT`.
 *
 * Reading the flags out of argv is deliberate coupling: pinning the spelling go.sh actually
 * passes is half of what these cases are for, and every flag checked here is one whose loss is
 * invisible to a case that reports a single issue.
 *
 * `--output.json.path FILE` in the space-separated form, because `--output.json.path=FILE` or the
 * report going to stdout leaves `out` empty and would let the branch report a clean run on a
 * report nobody wrote. `--show-stats=false`, because the stats summary real golangci prints
 * otherwise lands straight in the porcelain stream. `--max-issues-per-linter 0` and
 * `--max-same-issues 0`, because golangci's defaults of 50 and 3 truncate silently, which is the
 * silent drop the design exists to prevent. `--path-mode abs`, because a relative path resolves
 * against the wrong directory in a monorepo submodule.
 *
 * \`STUB_LOCK\` names a directory standing in for golangci's one lock per machine. The run that
 * takes it holds it until another run has found it taken, so two runs always overlap. A run that
 * finds it taken exits 3, as golangci does, unless it was passed \`--allow-serial-runners\`, in
 * which case it waits for the lock.
 *
 * The filename is absolute under $PWD because go.sh runs the linter from inside the module, which
 * is also the directory --path-mode abs makes golangci's own paths absolute against.
 */
const stubSource = `#!/bin/sh
out=
path_mode=
show_stats=
per_linter=
same_issues=
serial=
verbose=
while [ $# -gt 0 ]; do
  case "$1" in
    --allow-serial-runners) serial=1; shift ;;
    -v) verbose=1; shift ;;
    --output.json.path) out=$2; shift 2 ;;
    --path-mode) path_mode=$2; shift 2 ;;
    --show-stats=*) show_stats=\${1#--show-stats=}; shift ;;
    --max-issues-per-linter) per_linter=$2; shift 2 ;;
    --max-same-issues) same_issues=$2; shift 2 ;;
    *) shift ;;
  esac
done

[ -z "\${STUB_ENV_LOG:-}" ] || printf '{"GOGC":"%s","GOMAXPROCS":"%s","nice":%s}\\n' \\
  "\${GOGC-unset}" "\${GOMAXPROCS-unset}" "$(ps -o nice= -p $$)" >"$STUB_ENV_LOG"

[ "\${STUB_EXIT:-0}" -eq 0 ] || exit "$STUB_EXIT"

if [ -n "\${STUB_LOCK:-}" ]; then
  if mkdir "$STUB_LOCK/held" 2>/dev/null; then
    tries=0
    until [ -e "$STUB_LOCK/waiting" ] || [ "$tries" -ge 200 ]; do sleep 0.05; tries=$((tries + 1)); done
  else
    : >"$STUB_LOCK/waiting"
    if [ -z "$serial" ]; then
      echo "stub: parallel golangci-lint is running" >&2
      exit 3
    fi
    until mkdir "$STUB_LOCK/held" 2>/dev/null; do sleep 0.05; done
  fi
  trap 'rmdir "$STUB_LOCK/held"' EXIT
fi

if [ -z "$out" ]; then
  echo "stub: no --output.json.path in argv" >&2
  exit 9
fi

require() {
  [ "$2" = "$3" ] && return 0
  echo "stub: wanted $1 $3 in argv, got '$2'" >&2
  exit 9
}
require --path-mode "$path_mode" abs
require --show-stats "$show_stats" false
require --max-issues-per-linter "$per_linter" 0
require --max-same-issues "$same_issues" 0

if [ -n "$verbose" ]; then
  echo 'level=info msg="[loader] Go packages loading at mode 8767 (deps|files) took 12.5ms"' >&2
  echo 'level=info msg="[linters_context/goanalysis] analyzers took 30ms with top 10 stages: buildir: 20ms, gosec: 7ms"' >&2
  echo 'level=warning msg="stub warning"' >&2
fi

cat >"$out" <<JSON
{"Issues":[{"FromLinter":"stub","Text":"stub finding","Pos":{"Filename":"$PWD/main.go","Line":\${STUB_LINE:-3},"Column":\${STUB_COLUMN:-2}}}]}
JSON
`

/** The niceness this test process runs at, the baseline a lowered priority is measured from. */
const ownNiceness = Number(execFileSync('ps', ['-o', 'nice=', '-p', String(process.pid)], { encoding: 'utf8' }))

/**
 * A repository with one committed .go file, a linked worktree, a stub linter and an empty
 * registry. main.go is three lines, so a case changing line 3 has a line the stub's default
 * position falls on and line 1 is a line it never touched.
 */
function fixture() {
  const root = mkdtempSync(join(realpathSync(tmpdir()), 'tvrmsmith-go-'))
  const repo = join(root, 'repo')
  const worktree = join(root, 'worktree')
  const registry = join(root, 'registry')
  const stub = join(root, 'stub-gcl')

  git(root, 'init', '--quiet', '--initial-branch=main', repo)
  git(repo, 'config', 'user.email', 'test@example.com')
  git(repo, 'config', 'user.name', 'Test')
  git(repo, 'config', 'commit.gpgsign', 'false')
  writeFileSync(join(repo, 'go.mod'), 'module example.test\n\ngo 1.26.0\n')
  writeFileSync(join(repo, 'main.go'), 'package main\n\nfunc main() {}\n')
  git(repo, 'add', '.')
  git(repo, 'commit', '--quiet', '-m', 'initial')
  git(repo, 'worktree', 'add', '--quiet', '-b', 'side', worktree)

  writeFileSync(stub, stubSource)
  chmodSync(stub, 0o755)
  writeFileSync(registry, '')

  return { root, repo, worktree, registry, stub, cleanup: () => rmSync(root, { recursive: true, force: true }) }
}

/**
 * `TVRMSMITH_REGISTRY_KEY` is honoured whenever it is set, so an ambient value on the developer's
 * machine would decide which path every case below looks up, and the cases asserting a skip would
 * pass for the wrong reason. `undefined` removes it from the child's environment.
 */
const neutralised = { TVRMSMITH_REGISTRY_KEY: undefined, TVRMSMITH_GOLANGCI_CONFIG: undefined }

type Fixture = ReturnType<typeof fixture>

const runLogPath = (root: string) => join(root, 'state/coding-standards/lint-runs.jsonl')

/** Every line lint-changed has appended to the fixture's run log, parsed. */
function runLog({ root }: Fixture): RunLogLine[] {
  return existsSync(runLogPath(root))
    ? readFileSync(runLogPath(root), 'utf8').split('\n').filter(Boolean).map((line) => JSON.parse(line))
    : []
}

function lintEnv({ root, registry, stub }: Fixture, env: Env) {
  return {
    ...process.env,
    ...neutralised,
    TVRMSMITH_GO_REPOS: registry,
    TVRMSMITH_GCL: stub,
    // Both under the fixture's own root, so a case neither reads the developer's waiver log nor
    // writes a lint-changed binary into their real cache.
    TVRMSMITH_WAIVERS: join(root, 'waivers.jsonl'),
    XDG_CACHE_HOME: join(root, 'cache'),
    XDG_STATE_HOME: join(root, 'state'),
    NM_GATE: undefined,
    ...env,
  }
}

function lint(cwd: string, f: Fixture, env: Env = {}, args = ['--since', 'HEAD']): Captured {
  const result = spawnSync(script, ['--only', 'go', ...args], {
    cwd,
    encoding: 'utf8',
    env: lintEnv(f, env),
    stdio: ['ignore', 'pipe', 'pipe'],
  })
  return { status: result.status, stdout: result.stdout, stderr: result.stderr }
}

/** {@link lint}, without blocking, so two runs can be in flight at once. */
function lintAsync(cwd: string, f: Fixture, env: Env = {}) {
  return new Promise<Captured>((resolve, reject) => {
    execFile(script, ['--only', 'go', '--since', 'HEAD'], { cwd, encoding: 'utf8', env: lintEnv(f, env) }, (error, stdout, stderr) => {
      if (!error) resolve({ status: 0, stdout, stderr })
      else if (typeof error.code === 'number') resolve({ status: error.code, stdout, stderr })
      else reject(error)
    })
  })
}

/**
 * A checkout that resolves to no registered repository on its own: its own git dir, so
 * `--git-common-dir` names it rather than anything in the registry. Stands in for the detached
 * worktree of the daemon's bare gate repo that a no-mistakes run lints in.
 */
function detachedCheckout(f: Fixture) {
  const elsewhere = join(f.root, 'gate-worktree')
  git(f.root, 'init', '--quiet', '--initial-branch=main', elsewhere)
  git(elsewhere, 'config', 'user.email', 'test@example.com')
  git(elsewhere, 'config', 'user.name', 'Test')
  git(elsewhere, 'config', 'commit.gpgsign', 'false')
  writeFileSync(join(elsewhere, 'go.mod'), 'module example.test\n\ngo 1.26.0\n')
  writeFileSync(join(elsewhere, 'main.go'), 'package main\n\nfunc main() {}\n')
  git(elsewhere, 'add', '.')
  git(elsewhere, 'commit', '--quiet', '-m', 'initial')
  writeFileSync(join(elsewhere, 'main.go'), 'package main\n\nfunc main() { _ = 4 }\n')
  return elsewhere
}

test('a finding on a changed line blocks the commit', { skip }, () => {
  const f = fixture()
  try {
    writeFileSync(f.registry, `${f.repo}\n`)
    writeFileSync(join(f.repo, 'main.go'), 'package main\n\nfunc main() { _ = 1 }\n')

    const { status, stdout, stderr } = lint(f.repo, f)
    assert.equal(status, 2, `expected the blocking exit code\nstdout:\n${stdout}\nstderr:\n${stderr}`)
    // Exactly the porcelain line and nothing else. stdout is what no-mistakes reads with one
    // regex across every language, so a human summary leaking onto it is a bug, not noise.
    assert.equal(stdout, 'main.go:3:2: stub: stub finding\n')
  } finally {
    f.cleanup()
  }
})

test('a finding on a line the change never touched lets the commit through', { skip }, () => {
  const f = fixture()
  try {
    writeFileSync(f.registry, `${f.repo}\n`)
    writeFileSync(join(f.repo, 'main.go'), 'package main\n\nfunc main() { _ = 1 }\n')

    // Line 1 is `package main`, committed and untouched. Scoping is the whole reason this branch
    // can block at all: without it, one line written in a legacy file hands back its backlog.
    const { status, stdout, stderr } = lint(f.repo, f, { STUB_LINE: '1', STUB_COLUMN: '1' })
    assert.equal(status, 0, `expected a clean pass\nstdout:\n${stdout}\nstderr:\n${stderr}`)
    assert.doesNotMatch(stdout, /stub finding/)
  } finally {
    f.cleanup()
  }
})

test('a golangci run that broke fails the gate rather than blocking on a finding', { skip }, () => {
  const f = fixture()
  try {
    writeFileSync(f.registry, `${f.repo}\n`)
    writeFileSync(join(f.repo, 'main.go'), 'package main\n\nfunc main() { _ = 1 }\n')

    // 1 and not 2. A golangci run that broke wrote no report, so it says nothing at all about the
    // code it never read, and a hook told 2 would report a finding nobody found.
    const { status, stdout, stderr } = lint(f.repo, f, { STUB_EXIT: '3' })
    assert.equal(status, 1, `expected the gate to break\nstdout:\n${stdout}\nstderr:\n${stderr}`)
  } finally {
    f.cleanup()
  }
})

/**
 * One repository holding two modules, `a` and `b`, neither at the root. golangci-lint runs once
 * per module, so this is the shape that produces two reports from one commit.
 */
function twoModuleFixture() {
  const f = fixture()
  for (const name of ['a', 'b']) {
    mkdirSync(join(f.repo, name))
    writeFileSync(join(f.repo, name, 'go.mod'), `module example.test/${name}\n\ngo 1.26.0\n`)
    writeFileSync(join(f.repo, name, 'main.go'), 'package main\n\nfunc main() {}\n')
  }
  git(f.repo, 'add', '.')
  git(f.repo, 'commit', '--quiet', '-m', 'two modules')
  for (const name of ['a', 'b']) {
    writeFileSync(join(f.repo, name, 'main.go'), 'package main\n\nfunc main() { _ = 1 }\n')
  }
  writeFileSync(f.registry, `${f.repo}\n`)
  return f
}

test('two modules report through one filter run', { skip }, () => {
  const f = twoModuleFixture()
  try {
    const { status, stdout, stderr } = lint(f.repo, f)
    assert.equal(status, 2, `expected the blocking exit code\nstdout:\n${stdout}\nstderr:\n${stderr}`)
    // Both, from one lint-changed process over both reports. A process per module spends a waiver
    // on the first module's finding while the second still blocks the commit, so the permission is
    // burnt on a commit that never went through.
    assert.match(stdout, /^a\/main\.go:3:2: stub: stub finding$/m)
    assert.match(stdout, /^b\/main\.go:3:2: stub: stub finding$/m)
  } finally {
    f.cleanup()
  }
})

// A mapping that fails has to fail the branch. Read as no module at all, the changed file would be
// skipped and the commit would pass with nothing linted. A go.mod that is a symlink to itself
// cannot be stat'ed, so the module lookup fails on it rather than reading it as absent.
test('a failed module lookup fails the gate', { skip }, () => {
  const f = fixture()
  try {
    mkdirSync(join(f.repo, 'sub'))
    symlinkSync('go.mod', join(f.repo, 'sub', 'go.mod'))
    writeFileSync(join(f.repo, 'sub', 'x.go'), 'package sub\n')
    git(f.repo, 'add', '.')
    git(f.repo, 'commit', '--quiet', '-m', 'looped go.mod')
    writeFileSync(f.registry, `${f.repo}\n`)
    writeFileSync(join(f.repo, 'sub', 'x.go'), 'package sub\n\nvar _ = 1\n')

    const { status, stdout, stderr } = lint(f.repo, f)
    assert.equal(status, 1, `expected the gate to break\nstdout:\n${stdout}\nstderr:\n${stderr}`)
    assert.doesNotMatch(stdout, /stub finding/)
  } finally {
    f.cleanup()
  }
})

/**
 * Asserts a clean pass that reported nothing. Both halves matter: without the changed file the
 * changed set is empty and the branch reports nothing whatever the registry said, and without the
 * status an exit 1 with empty stdout would read as a skip.
 */
function assertSkipped(result: Captured) {
  const { status, stdout, stderr } = result
  assert.equal(status, 0, `expected a clean skip\nstdout:\n${stdout}\nstderr:\n${stderr}`)
  assert.doesNotMatch(stdout, /stub finding/)
}

test('a staged file deleted from the working tree stops the commit', { skip }, () => {
  const f = fixture()
  try {
    writeFileSync(f.registry, `${f.repo}\n`)
    writeFileSync(join(f.repo, 'main.go'), 'package main\n\nfunc main() { _ = 1 }\n')
    git(f.repo, 'add', 'main.go')
    rmSync(join(f.repo, 'main.go'))

    // golangci reads disk and the commit carries the index, so no module reaches a report at all
    // and the branch has nothing to hand the filter. ADR 0010's staged-versus-disk hard stop is
    // asked anyway, across every staged path, or this commit would ship content nothing linted.
    const { status, stdout, stderr } = lint(f.repo, f, {}, ['--staged'])
    assert.equal(status, 1, `expected the gate to stop\nstdout:\n${stdout}\nstderr:\n${stderr}`)
    assert.match(stderr, /main\.go/)
  } finally {
    f.cleanup()
  }
})

test('an unregistered repository is skipped rather than linted', { skip }, () => {
  const f = fixture()
  try {
    // The change the sibling case below is linted for. Without it there is nothing for the
    // registry lookup to gate, and the case would pass with the lookup deleted.
    writeFileSync(join(f.repo, 'main.go'), 'package main\n\nfunc main() { _ = 1 }\n')
    assertSkipped(lint(f.repo, f))
  } finally {
    f.cleanup()
  }
})

test('a registered repository is linted', { skip }, () => {
  const f = fixture()
  try {
    writeFileSync(f.registry, `${f.repo}\n`)
    writeFileSync(join(f.repo, 'main.go'), 'package main\n\nfunc main() { _ = 1 }\n')
    assert.match(lint(f.repo, f).stdout, /stub finding/)
  } finally {
    f.cleanup()
  }
})

type StubEnvironment = { GOGC?: string; GOMAXPROCS?: string; nice: number }

/** The environment and niceness the stub linter ran with, for a changed registered repo. */
function linterEnvironment(env: Env): StubEnvironment {
  const f = fixture()
  try {
    writeFileSync(f.registry, `${f.repo}\n`)
    writeFileSync(join(f.repo, 'main.go'), 'package main\n\nfunc main() { _ = 1 }\n')
    const log = join(f.root, 'env.json')
    lint(f.repo, f, { GOGC: undefined, GOMAXPROCS: undefined, ...env, STUB_ENV_LOG: log })
    return JSON.parse(readFileSync(log, 'utf8'))
  } finally {
    f.cleanup()
  }
}

test('the linter runs with GOGC=200 when the caller set none', { skip }, () => {
  assert.equal(linterEnvironment({}).GOGC, '200')
})

test("a caller's own GOGC reaches the linter unchanged", { skip }, () => {
  assert.equal(linterEnvironment({ GOGC: '100' }).GOGC, '100')
})

test('the linter runs on two cores at lowered priority when the caller set neither', { skip }, () => {
  const ran = linterEnvironment({})
  assert.equal(ran.GOMAXPROCS, '2')
  // A test runner already at the lowest priority leaves nothing to lower.
  if (ownNiceness < 19) assert.ok(ran.nice > ownNiceness, `ran at niceness ${ran.nice}, the caller at ${ownNiceness}`)
})

test("a caller's own GOMAXPROCS reaches the linter unchanged", { skip }, () => {
  assert.equal(linterEnvironment({ GOMAXPROCS: '8' }).GOMAXPROCS, '8')
})

test('two runs at once on one machine both report', { skip }, async () => {
  const f = fixture()
  try {
    writeFileSync(f.registry, `${f.repo}\n`)
    writeFileSync(join(f.repo, 'main.go'), 'package main\n\nfunc main() { _ = 1 }\n')
    writeFileSync(join(f.worktree, 'main.go'), 'package main\n\nfunc main() { _ = 2 }\n')
    const lock = join(f.root, 'gcl-lock')
    mkdirSync(lock)

    // Two worktrees committing at once. golangci lets one run hold its lock and fails the other
    // with 3 unless told to wait, and a run that broke fails the gate.
    const results = await Promise.all([f.repo, f.worktree].map((cwd) => lintAsync(cwd, f, { STUB_LOCK: lock })))
    for (const { status, stdout, stderr } of results) {
      assert.equal(status, 2, `expected the blocking exit code\nstdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.equal(stdout, 'main.go:3:2: stub: stub finding\n')
    }
  } finally {
    f.cleanup()
  }
})

test('a linked worktree is covered by the main checkout being registered', { skip }, () => {
  const f = fixture()
  try {
    // Only the main checkout is listed, which is what `bootstrap go` writes even when it is
    // pointed at a worktree. The hook is shared between them, so keying on the worktree's own
    // path would make it fire and skip.
    writeFileSync(f.registry, `${f.repo}\n`)
    writeFileSync(join(f.worktree, 'main.go'), 'package main\n\nfunc main() { _ = 2 }\n')
    assert.match(lint(f.worktree, f).stdout, /stub finding/)
  } finally {
    f.cleanup()
  }
})

test('a worktree of an unregistered repository is still skipped', { skip }, () => {
  const f = fixture()
  try {
    writeFileSync(join(f.worktree, 'main.go'), 'package main\n\nfunc main() { _ = 3 }\n')
    assertSkipped(lint(f.worktree, f))
  } finally {
    f.cleanup()
  }
})

test('TVRMSMITH_REGISTRY_KEY names the checkout a detached worktree cannot resolve to', { skip }, () => {
  const f = fixture()
  try {
    writeFileSync(f.registry, `${f.repo}\n`)
    const gate = detachedCheckout(f)
    // Resolving for itself, this checkout is in no registry, and the skip reads as clean.
    assertSkipped(lint(gate, f))
    assert.match(lint(gate, f, { TVRMSMITH_REGISTRY_KEY: f.repo }).stdout, /stub finding/)
  } finally {
    f.cleanup()
  }
})

test('an override naming an unregistered path still skips', { skip }, () => {
  const f = fixture()
  try {
    // The override moves which path is looked up. It does not bypass the lookup. Without this
    // pinned, the variable is a door into linting any repo and nothing would notice the drift.
    writeFileSync(f.registry, `${f.repo}\n`)
    const gate = detachedCheckout(f)
    assertSkipped(lint(gate, f, { TVRMSMITH_REGISTRY_KEY: gate }))
  } finally {
    f.cleanup()
  }
})

test('a blocking run appends one line to the run log', { skip }, () => {
  const f = fixture()
  try {
    git(f.repo, 'remote', 'add', 'origin', 'https://example.test/fixture.git')
    writeFileSync(f.registry, `${f.repo}\n`)
    writeFileSync(join(f.repo, 'main.go'), 'package main\n\nfunc main() { _ = 1 }\n')

    const { status, stdout, stderr } = lint(f.repo, f)
    assert.equal(status, 2, `expected the blocking exit code\nstdout:\n${stdout}\nstderr:\n${stderr}`)
    const lines = runLog(f)
    assert.equal(lines.length, 1, `expected one log line, got ${JSON.stringify(lines)}`)
    assert.ok(Number.isInteger(lines[0].ts), `ts is not an integer: ${lines[0].ts}`)
    const { ts, ...rest } = lines[0]
    assert.deepEqual(rest, {
      repo: 'https://example.test/fixture.git',
      branch: 'main',
      head: git(f.repo, 'rev-parse', 'HEAD').trim(),
      lang: 'go',
      mode: 'since',
      gate: false,
      blocked: true,
      findings: { stub: 1 },
    })
  } finally {
    f.cleanup()
  }
})

test('a clean run appends one line with no findings', { skip }, () => {
  const f = fixture()
  try {
    git(f.repo, 'remote', 'add', 'origin', 'https://example.test/fixture.git')
    writeFileSync(f.registry, `${f.repo}\n`)
    writeFileSync(join(f.repo, 'main.go'), 'package main\n\nfunc main() { _ = 1 }\n')

    const { status, stdout, stderr } = lint(f.repo, f, { STUB_LINE: '1' })
    assert.equal(status, 0, `expected a clean pass\nstdout:\n${stdout}\nstderr:\n${stderr}`)
    const lines = runLog(f)
    assert.equal(lines.length, 1, `expected one log line, got ${JSON.stringify(lines)}`)
    assert.ok(Number.isInteger(lines[0].ts), `ts is not an integer: ${lines[0].ts}`)
    const { ts, ...rest } = lines[0]
    assert.deepEqual(rest, {
      repo: 'https://example.test/fixture.git',
      branch: 'main',
      head: git(f.repo, 'rev-parse', 'HEAD').trim(),
      lang: 'go',
      mode: 'since',
      gate: false,
      blocked: false,
      findings: {},
    })
  } finally {
    f.cleanup()
  }
})

test('a branch that skipped as unregistered writes no run log', { skip }, () => {
  const f = fixture()
  try {
    writeFileSync(join(f.repo, 'main.go'), 'package main\n\nfunc main() { _ = 1 }\n')

    const { status, stdout, stderr } = lint(f.repo, f)
    assert.equal(status, 0, `expected the skip to pass\nstdout:\n${stdout}\nstderr:\n${stderr}`)
    assert.equal(existsSync(runLogPath(f.root)), false)
  } finally {
    f.cleanup()
  }
})

const timingsDir = (root: string) => join(root, 'state/coding-standards/timings')

test('--timings prints wall time and the slowest analyzers after the results', { skip }, () => {
  const f = fixture()
  try {
    writeFileSync(f.registry, `${f.repo}\n`)
    writeFileSync(join(f.repo, 'main.go'), 'package main\n\nfunc main() { _ = 1 }\n')

    const { status, stdout, stderr } = lint(f.repo, f, {}, ['--timings', '--since', 'HEAD'])
    assert.equal(status, 2, `expected the finding to still block\nstdout:\n${stdout}\nstderr:\n${stderr}`)
    assert.equal(stdout, `${join(f.repo, 'main.go').slice(f.repo.length + 1)}:3:2: stub: stub finding\n`)
    assert.match(stderr, /lint timings, wall time:\n {2}go +\S+\n {2}filter +\S+\n {2}total +\S+/)
    assert.match(stderr, /go: slowest 3 of 3 analyzers/)
    assert.match(stderr, /20ms {2}buildir\n +12ms {2}\(load packages\)\n +7ms {2}gosec/)
    assert.match(stderr, /level=warning msg="stub warning"/, 'golangci output other than its timings still reaches stderr')
    assert.doesNotMatch(stderr, /level=info/, 'the -v info lines are timing data, not output')

    const traces = readdirSync(timingsDir(f.root))
    assert.equal(traces.length, 1)
    const trace = JSON.parse(readFileSync(join(timingsDir(f.root), traces[0]), 'utf8'))
    assert.equal(trace.displayTimeUnit, 'ms')
    const slices = trace.traceEvents.filter((e: { ph: string }) => e.ph === 'X').map((e: { name: string }) => e.name)
    assert.deepEqual(slices.sort(), ['(load packages)', 'buildir', 'filter', 'go', 'go .', 'gosec'])

    const history = readFileSync(join(f.root, 'state/coding-standards/timings.jsonl'), 'utf8').trim().split('\n')
    assert.equal(history.length, 1)
    const line = JSON.parse(history[0])
    assert.equal(line.mode, 'since')
    assert.equal(line.status, 2)
    assert.equal(line.trace, join(timingsDir(f.root), traces[0]))
    assert.deepEqual(line.top.go.map((t: { name: string }) => t.name), ['buildir', '(load packages)', 'gosec'])
  } finally {
    f.cleanup()
  }
})

test('each --timings run keeps its own trace and adds a history line', { skip }, () => {
  const f = fixture()
  try {
    writeFileSync(f.registry, `${f.repo}\n`)
    writeFileSync(join(f.repo, 'main.go'), 'package main\n\nfunc main() { _ = 1 }\n')

    lint(f.repo, f, { STUB_LINE: '1' }, ['--timings', '--since', 'HEAD'])
    lint(f.repo, f, { STUB_LINE: '1' }, ['--timings', '--since', 'HEAD'])
    assert.equal(readdirSync(timingsDir(f.root)).length, 2)
    const history = readFileSync(join(f.root, 'state/coding-standards/timings.jsonl'), 'utf8').trim().split('\n')
    assert.equal(history.length, 2)
  } finally {
    f.cleanup()
  }
})

test('TVRMSMITH_LINT_TIMINGS turns timings on for a run nobody passes flags to', { skip }, () => {
  const f = fixture()
  try {
    writeFileSync(f.registry, `${f.repo}\n`)
    writeFileSync(join(f.repo, 'main.go'), 'package main\n\nfunc main() { _ = 1 }\n')

    const { stderr } = lint(f.repo, f, { STUB_LINE: '1', TVRMSMITH_LINT_TIMINGS: '1' })
    assert.match(stderr, /lint timings, wall time:/)
    assert.equal(readdirSync(timingsDir(f.root)).length, 1)
  } finally {
    f.cleanup()
  }
})

test('without --timings golangci runs without -v and nothing is timed', { skip }, () => {
  const f = fixture()
  try {
    writeFileSync(f.registry, `${f.repo}\n`)
    writeFileSync(join(f.repo, 'main.go'), 'package main\n\nfunc main() { _ = 1 }\n')

    for (const value of [undefined, '0', '']) {
      const { status, stderr } = lint(f.repo, f, { STUB_LINE: '1', TVRMSMITH_LINT_TIMINGS: value })
      assert.equal(status, 0, stderr)
      assert.doesNotMatch(stderr, /lint timings|stub warning/)
      assert.equal(existsSync(timingsDir(f.root)), false)
    }
  } finally {
    f.cleanup()
  }
})
