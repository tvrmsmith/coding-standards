/**
 * The installed pre-commit hook's broken-gate arm: it says when the coding-standards checkout is
 * behind its upstream, says it may be stale when the fetch fails, and never changes the verdict.
 *
 * The hub is a clone of a bare upstream whose lint-changed.sh is a stub exiting STUB_STATUS. The
 * commit runs from a linked worktree of the adopted repo, the path where git exports GIT_DIR into
 * the hook, so a hub git command that inherits it reads the wrong repository.
 */
import { execFileSync, spawnSync } from 'node:child_process'
import { chmodSync, mkdirSync, mkdtempSync, readFileSync, realpathSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'
import test, { type TestContext } from 'node:test'
import assert from 'node:assert/strict'

const template = join(dirname(fileURLToPath(import.meta.url)), '..', 'hooks', 'pre-commit')

const gitEnv: NodeJS.ProcessEnv = {
  ...Object.fromEntries(Object.entries(process.env).filter(([key]) => !key.startsWith('GIT_'))),
  GIT_CONFIG_GLOBAL: '/dev/null',
  GIT_CONFIG_SYSTEM: '/dev/null',
  GIT_AUTHOR_NAME: 'test',
  GIT_AUTHOR_EMAIL: 'test@example.com',
  GIT_COMMITTER_NAME: 'test',
  GIT_COMMITTER_EMAIL: 'test@example.com',
}

function git(cwd: string, ...args: string[]): void {
  execFileSync('git', ['-c', 'init.defaultBranch=main', ...args], { cwd, env: gitEnv, stdio: 'ignore' })
}

interface Fixture {
  root: string
  hub: string
  worktree: string
}

function fixture(t: TestContext): Fixture {
  const root = realpathSync(mkdtempSync(join(tmpdir(), 'pre-commit-hook-')))
  t.after(() => rmSync(root, { recursive: true, force: true }))

  git(root, 'init', '-q', '--bare', 'up.git')
  git(root, 'clone', '-q', 'up.git', 'hub')
  const hub = join(root, 'hub')
  mkdirSync(join(hub, 'harness'))
  writeFileSync(join(hub, 'harness', 'lint-changed.sh'), '#!/bin/sh\nexit "${STUB_STATUS:-0}"\n')
  chmodSync(join(hub, 'harness', 'lint-changed.sh'), 0o755)
  git(hub, 'add', '.')
  git(hub, 'commit', '-q', '-m', 'hub')
  git(hub, 'push', '-q', '-u', 'origin', 'HEAD:main')

  const adopted = join(root, 'adopted')
  git(root, 'init', '-q', 'adopted')
  git(adopted, 'commit', '-q', '--allow-empty', '-m', 'adopted')
  git(adopted, 'worktree', 'add', '-q', '-b', 'wt', join(root, 'wt'))
  const hook = readFileSync(template, 'utf8')
    .replace('@HARNESS@', `'${join(hub, 'harness')}'`)
    .replace('@CHAINED@', "''")
  writeFileSync(join(adopted, '.git', 'hooks', 'pre-commit'), hook)
  chmodSync(join(adopted, '.git', 'hooks', 'pre-commit'), 0o755)

  return { root, hub, worktree: join(root, 'wt') }
}

function commit(f: Fixture, stubStatus: number, env: NodeJS.ProcessEnv = {}): { status: number | null; stderr: string } {
  writeFileSync(join(f.worktree, 'file.txt'), `${Math.random()}\n`)
  git(f.worktree, 'add', 'file.txt')
  const result = spawnSync('git', ['commit', '-q', '-m', 'x'], {
    cwd: f.worktree,
    encoding: 'utf8',
    env: { ...gitEnv, STUB_STATUS: String(stubStatus), ...env },
  })
  return { status: result.status, stderr: result.stderr }
}

function assertUpdateSteps(f: Fixture, stderr: string): void {
  assert.ok(stderr.includes(`git -C '${f.hub}' pull`), stderr)
  assert.ok(stderr.includes(`'${join(f.hub, 'harness')}/bootstrap' <lang> '${f.worktree}'`), stderr)
}

test('a crash from a checkout behind its upstream says so with the update steps', (t) => {
  const f = fixture(t)
  git(f.hub, 'commit', '-q', '--allow-empty', '-m', 'newer')
  git(f.hub, 'push', '-q')
  git(f.hub, 'reset', '-q', '--hard', 'HEAD~1')

  const { status, stderr } = commit(f, 1)

  assert.notEqual(status, 0)
  assert.match(stderr, /could not run to completion/)
  assert.match(stderr, /1 commit\(s\) behind origin\/main/)
  assertUpdateSteps(f, stderr)
})

test('a crash from an up-to-date checkout prints no stale-checkout message', (t) => {
  const f = fixture(t)

  const { status, stderr } = commit(f, 1)

  assert.notEqual(status, 0)
  assert.match(stderr, /could not run to completion/)
  assert.doesNotMatch(stderr, /behind|may be stale/)
})

test('a crash whose fetch fails says the checkout may be stale with the update steps', (t) => {
  const f = fixture(t)
  git(f.hub, 'remote', 'set-url', 'origin', join(f.root, 'missing.git'))

  const { status, stderr } = commit(f, 1)

  assert.notEqual(status, 0)
  assert.match(stderr, /may be stale/)
  assertUpdateSteps(f, stderr)
})

test('an unreachable upstream leaves a finding and a clean run as they were', (t) => {
  const f = fixture(t)
  git(f.hub, 'remote', 'set-url', 'origin', join(f.root, 'missing.git'))

  const finding = commit(f, 2)
  assert.notEqual(finding.status, 0)
  assert.match(finding.stderr, /found errors in the staged changes/)
  assert.doesNotMatch(finding.stderr, /behind|may be stale/)

  const clean = commit(f, 0)
  assert.equal(clean.status, 0)
  assert.doesNotMatch(clean.stderr, /behind|may be stale/)
})

test('a hung fetch is cut off and reported as may be stale', (t) => {
  const f = fixture(t)
  const bin = join(f.root, 'bin')
  mkdirSync(bin)
  writeFileSync(join(bin, 'git-remote-hang'), '#!/bin/sh\nsleep 60\n')
  chmodSync(join(bin, 'git-remote-hang'), 0o755)
  git(f.hub, 'remote', 'set-url', 'origin', 'hang::x')

  const started = performance.now()
  const { status, stderr } = commit(f, 1, { PATH: `${bin}:${process.env.PATH}` })

  assert.notEqual(status, 0)
  assert.match(stderr, /may be stale/)
  assert.ok(performance.now() - started < 15_000, 'the fetch must be bounded')
})
