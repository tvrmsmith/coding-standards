/**
 * The Linter step of `bootstrap go`: when go/build.sh fails, its cause reaches the end of
 * bootstrap's stderr instead of only a generic failure line.
 *
 * bootstrap finds go/build.sh relative to its own location, so it runs from a copy in a scratch
 * hub whose go/build.sh is a stub. `go` is stubbed too, because bootstrap only checks it is on PATH.
 */
import { execFileSync, spawnSync } from 'node:child_process'
import { chmodSync, copyFileSync, existsSync, mkdirSync, mkdtempSync, realpathSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'
import test from 'node:test'
import assert from 'node:assert/strict'

const harness = realpathSync(join(dirname(fileURLToPath(import.meta.url)), '..'))

function executable(path: string, source: string): void {
  writeFileSync(path, source)
  chmodSync(path, 0o755)
}

test('a failing go/build.sh has its last lines repeated on stderr', (t) => {
  const root = realpathSync(mkdtempSync(join(tmpdir(), 'bootstrap-go-')))
  t.after(() => rmSync(root, { recursive: true, force: true }))

  const hub = join(root, 'hub')
  mkdirSync(join(hub, 'harness'), { recursive: true })
  mkdirSync(join(hub, 'go'))
  copyFileSync(join(harness, 'bootstrap'), join(hub, 'harness', 'bootstrap'))
  chmodSync(join(hub, 'harness', 'bootstrap'), 0o755)
  executable(join(hub, 'go', 'build.sh'), `#!/bin/sh
i=0
while [ $i -lt 100 ]; do echo "go: downloading example.com/module$i v1.0.0"; i=$((i + 1)); done
echo 'build: parallel golangci-lint is running' >&2
exit 1
`)

  const bin = join(root, 'bin')
  mkdirSync(bin)
  executable(join(bin, 'go'), '#!/bin/sh\nexit 0\n')

  const repo = join(root, 'repo')
  mkdirSync(repo)
  execFileSync('git', ['init', '-q'], { cwd: repo })

  const registry = join(root, 'go-repos')
  const result = spawnSync(join(hub, 'harness', 'bootstrap'), ['go', repo], {
    encoding: 'utf8',
    env: {
      PATH: `${bin}:${process.env.PATH}`,
      HOME: root,
      XDG_CONFIG_HOME: join(root, 'config'),
      TVRMSMITH_GO_REPOS: registry,
    },
  })

  assert.equal(result.status, 1)
  assert.match(result.stderr, /build: parallel golangci-lint is running/)
  assert.equal(existsSync(registry), false, 'a failed build must stop bootstrap before the registry')
})
