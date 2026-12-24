/**
 * tvrmsmith-scope-changed.sh runs before CoreCompile in every project of a build, so on a stale
 * config many copies ask at once. One of them scans and the rest take what it publishes, and a
 * lock a killed build left behind must not stop the next one from printing a correct config:
 * printing nothing turns changed-files scoping off without a word.
 *
 * git is a shim that logs each untracked-files scan and can be slowed, so the number of scans is
 * counted rather than inferred from timing.
 */
import { execFileSync, spawn, spawnSync } from 'node:child_process'
import { chmodSync, existsSync, lstatSync, lutimesSync, mkdirSync, mkdtempSync, readFileSync, realpathSync, rmSync, statSync, symlinkSync, utimesSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { describe, test } from 'node:test'
import assert from 'node:assert/strict'

const hub = dirname(realpathSync(join(dirname(fileURLToPath(import.meta.url)), '..')))
const script = join(hub, 'dotnet', 'src', 'Tvrmsmith.Analyzers', 'local', 'tvrmsmith-scope-changed.sh')
const realGit = execFileSync('sh', ['-c', 'command -v git'], { encoding: 'utf8' }).trim()

function git(cwd: string, ...args: string[]) {
  return execFileSync(realGit, args, { cwd, encoding: 'utf8' })
}

/** A repository with Changed.cs edited and Untouched.cs not, and a slowable git on PATH. */
function fixture() {
  const root = mkdtempSync(join(realpathSync(tmpdir()), 'tvrmsmith-scope-'))
  const repo = join(root, 'repo')
  const bin = join(root, 'bin')
  const scanLog = join(root, 'scans')
  git(root, 'init', '--quiet', repo)
  writeFileSync(join(repo, 'Changed.cs'), 'class Changed { }\n')
  writeFileSync(join(repo, 'Untouched.cs'), 'class Untouched { }\n')
  git(repo, 'add', '.')
  git(repo, '-c', 'user.name=t', '-c', 'user.email=t@localhost', '-c', 'commit.gpgsign=false', 'commit', '--quiet', '-m', 'initial')
  writeFileSync(join(repo, 'Changed.cs'), 'class Changed { int x; }\n')

  mkdirSync(bin)
  writeFileSync(
    join(bin, 'git'),
    `#!/usr/bin/env bash\nif [ "$1" = ls-files ]; then echo scan >>"${scanLog}"; sleep "\${SCAN_DELAY:-0}"; fi\nexec "${realGit}" "$@"\n`,
  )
  chmodSync(join(bin, 'git'), 0o755)

  const env = (extra: Record<string, string>) => ({
    ...process.env,
    PATH: `${bin}:${process.env.PATH}`,
    TMPDIR: join(root, 'tmp'),
    ...extra,
  })
  mkdirSync(join(root, 'tmp'))

  const runOnce = (extra: Record<string, string> = {}) =>
    spawnSync('bash', [script, repo], { env: env(extra), encoding: 'utf8', timeout: 30_000 })

  const runMany = (count: number, extra: Record<string, string>) =>
    Promise.all(
      Array.from({ length: count }, () =>
        new Promise<string>((resolve, reject) => {
          const child = spawn('bash', [script, repo], { env: env(extra) })
          let stdout = ''
          child.stdout.on('data', (chunk: Buffer) => { stdout += chunk.toString() })
          child.on('error', reject)
          child.on('close', status => (status === 0 ? resolve(stdout) : reject(new Error(`exit ${status}`))))
        }),
      ),
    )

  const scans = () => (existsSync(scanLog) ? readFileSync(scanLog, 'utf8').split('\n').filter(Boolean).length : 0)

  /** Runs the script once so the config exists, and backdates it an hour so it is stale. */
  const staleConfig = () => {
    const config = runOnce().stdout.trim()
    assert.ok(config, 'the script printed no config path')
    const anHourAgo = Date.now() / 1000 - 3600
    utimesSync(config, anHourAgo, anHourAgo)
    rmSync(scanLog, { force: true })
    return config
  }

  const assertScopesChangedFileOnly = (config: string) => {
    const sections = readFileSync(config, 'utf8').split('\n').filter(line => line.startsWith('['))
    assert.deepEqual(sections, [`[${realpathSync(repo)}/Changed.cs]`])
  }

  return { root, runOnce, runMany, scans, staleConfig, assertScopesChangedFileOnly }
}

describe('tvrmsmith-scope-changed.sh', () => {
  test('copies started together on a stale config share one scan slower than the window', async t => {
    const f = fixture()
    t.after(() => rmSync(f.root, { recursive: true, force: true }))
    const config = f.staleConfig()

    const printed = await f.runMany(8, { TVRMSMITH_SCOPE_TTL: '1', SCAN_DELAY: '3' })

    assert.equal(f.scans(), 1)
    assert.deepEqual(printed, Array(8).fill(`${config}\n`))
    f.assertScopesChangedFileOnly(config)
  })

  const staleLocks = [
    { name: 'whose holder has exited', holder: () => String(spawnSync('true').pid), age: 0 },
    { name: 'older than any wait, whose pid now names a live process', holder: () => String(process.pid), age: 3600 },
  ]
  for (const lock of staleLocks) {
    test(`a lock ${lock.name} is taken over by one of the copies that find it`, async t => {
      const f = fixture()
      t.after(() => rmSync(f.root, { recursive: true, force: true }))
      const config = f.staleConfig()
      const lockPath = `${config}.lock`
      symlinkSync(lock.holder(), lockPath)
      const planted = Date.now() / 1000 - lock.age
      lutimesSync(lockPath, planted, planted)

      const printed = await f.runMany(8, { SCAN_DELAY: '1' })

      assert.equal(f.scans(), 1)
      assert.deepEqual(printed, Array(8).fill(`${config}\n`))
      f.assertScopesChangedFileOnly(config)
      assert.throws(() => lstatSync(lockPath), { code: 'ENOENT' })
    })
  }

  test('a scan that finds the same changed files leaves the config file in place', t => {
    const f = fixture()
    t.after(() => rmSync(f.root, { recursive: true, force: true }))
    const config = f.staleConfig()
    const before = statSync(config).ino

    f.runOnce()

    assert.equal(f.scans(), 1)
    assert.equal(statSync(config).ino, before)
  })
})
