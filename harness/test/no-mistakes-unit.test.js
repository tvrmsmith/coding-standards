/**
 * Which root-module packages tools/no-mistakes-unit.sh tests for a change, read through its
 * `select` mode, which prints the set `root` would hand to go test and runs nothing.
 *
 * A wrong selection still exits 0, only with fewer packages tested, so the set itself is pinned.
 * The cases run against this repository's own module, which needs go on PATH, so they skip
 * without it.
 *
 * Also which reports a node unit asks node --test for: the step refuses a profile with no data,
 * which is all harness can write, so harness asks for none while the other node units keep theirs.
 */
import { execFileSync, spawnSync } from 'node:child_process'
import { mkdtempSync, realpathSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'
import test from 'node:test'
import assert from 'node:assert/strict'

const repo = realpathSync(join(dirname(fileURLToPath(import.meta.url)), '..', '..'))
const script = join(repo, 'tools', 'no-mistakes-unit.sh')
const module = 'github.com/tvrmsmith/coding-standards'
const skip = spawnSync('go', ['version'], { stdio: 'ignore' }).status !== 0 && 'no go on PATH'

/**
 * @param {string} unit
 * @param {string[]} files the changed paths no-mistakes lists
 * @param {number} count the changed-file count, larger than `files` when the list was dropped
 */
function select(unit, files, count = files.length) {
  const out = execFileSync(script, ['select', unit], {
    cwd: repo,
    encoding: 'utf8',
    env: {
      ...process.env,
      NO_MISTAKES_CHANGED_FILES: files.join('\n'),
      NO_MISTAKES_CHANGED_FILE_COUNT: String(count),
    },
  })
  return out.split('\n').filter(Boolean)
}

const pkg = (/** @type {string} */ path) => `${module}/${path}`

test('a dropped changed list selects the whole module', { skip }, () => {
  assert.deepEqual(select('gate', [], 3), ['./...'])
})

test('a changed file in no package selects every package under the unit', { skip }, () => {
  assert.deepEqual(select('internal', ['internal/notes.txt']), ['./internal/...'])
})

test('a changed package selects itself, its importers, and the tests that build them', { skip }, () => {
  const selected = select('internal', ['internal/gitscope/gitscope.go'])
  for (const expected of ['internal/gitscope', 'lint/cmd/lint-changed', 'lint/test', 'gate/test']) {
    assert.ok(selected.includes(pkg(expected)), `${expected} missing from ${selected}`)
  }
  assert.ok(!selected.includes(pkg('internal/srcpath')), 'srcpath does not import gitscope')
})

test('test variant names reduce to the package they test', { skip }, () => {
  const selected = select('gate', ['gate/test/stub/main.go'])
  assert.deepEqual(selected, [pkg('gate/test'), pkg('gate/test/stub')])
})

test('two changed packages select the union of their dependents', { skip }, () => {
  const toon = select('gate', ['gate/internal/toon/a.go'])
  const scope = select('gate', ['gate/internal/scope/b.go'])
  assert.ok(!toon.includes(pkg('gate/internal/scope')), 'toon alone must not select scope')
  assert.ok(!scope.includes(pkg('gate/internal/toon')), 'scope alone must not select toon')
  const union = [...new Set([...toon, ...scope])].sort()
  assert.deepEqual(select('gate', ['gate/internal/toon/a.go', 'gate/internal/scope/b.go']), union)
  assert.deepEqual(select('gate', ['gate/internal/scope/b.go', 'gate/internal/toon/a.go']), union)
})

test('a change to metric-gate selects gate/test, which builds it', { skip }, () => {
  assert.deepEqual(select('gate', ['gate/cmd/metric-gate/main.go']), [
    pkg('gate/cmd/metric-gate'),
    pkg('gate/test'),
  ])
})

test('changed files outside the unit do not widen its selection', { skip }, () => {
  assert.deepEqual(
    select('internal', ['README.md', 'gate/internal/join/join.go', 'internal/srcpath/b.go']),
    select('internal', ['internal/srcpath/b.go']),
  )
})

/**
 * The arguments `node <package>` hands to node --test, read from a stand-in node on PATH, with
 * pnpm stubbed out, so nothing installs and no suite runs.
 *
 * @param {string} pkgDir
 */
function nodeTestArgs(pkgDir) {
  const bin = mkdtempSync(join(tmpdir(), 'no-mistakes-unit-'))
  try {
    writeFileSync(join(bin, 'node'), '#!/bin/sh\nprintf "%s\\n" "$@"\n', { mode: 0o755 })
    writeFileSync(join(bin, 'pnpm'), '#!/bin/sh\n', { mode: 0o755 })
    const out = execFileSync(script, ['node', pkgDir], {
      cwd: repo,
      encoding: 'utf8',
      env: { ...process.env, PATH: `${bin}:${process.env.PATH}`, NO_MISTAKES_COVERAGE_DIR: bin },
    })
    return out.split('\n').filter(Boolean)
  } finally {
    rmSync(bin, { recursive: true, force: true })
  }
}

test('the harness unit reports JUnit and asks for no coverage profile', () => {
  const args = nodeTestArgs('harness')
  assert.ok(args.includes('--test-reporter=junit'), `no JUnit report in ${args}`)
  assert.ok(!args.includes('--experimental-test-coverage'), `coverage asked for in ${args}`)
  assert.ok(!args.includes('--test-reporter=lcov'), `lcov asked for in ${args}`)
})

test('the other node units still write an lcov profile beside JUnit', () => {
  for (const pkgDir of [
    'packages/eslint-plugin-tvrmsmith',
    'packages/eslint-config-tvrmsmith',
    'experiments/guidance-ab',
  ]) {
    const args = nodeTestArgs(pkgDir)
    for (const flag of ['--experimental-test-coverage', '--test-reporter=lcov', '--test-reporter=junit']) {
      assert.ok(args.includes(flag), `${pkgDir}: ${flag} missing from ${args}`)
    }
  }
})
