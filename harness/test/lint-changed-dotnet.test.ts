/**
 * The C# branch end to end: a staged C# warning on a changed line blocks the commit.
 *
 * errorlog-props.test.ts drives errorlog.props by setting CustomAfterMicrosoftCommonTargets and
 * TvrmsmithSarifPrefix by hand, so it says nothing about whether the script passes those. That
 * wiring is the whole .NET half: point it at the wrong file, or spell either property
 * differently, and the build writes no report the script can find, so the gate exits 1 or 0 and
 * no finding is ever named.
 *
 * A plain compiler warning (CS0219) is enough. Decision 1 in the intent is that the warning set
 * is everything the tool reports, so the analyzer package is not needed to prove the path.
 *
 * Skipped where there is no dotnet or no go, since the script itself skips or fails on those.
 */
import { execFileSync, spawnSync } from 'node:child_process'
import { chmodSync, existsSync, mkdirSync, mkdtempSync, readFileSync, realpathSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { describe, test } from 'node:test'
import assert from 'node:assert/strict'

const harness = realpathSync(join(dirname(fileURLToPath(import.meta.url)), '..'))
const hub = dirname(harness)
const script = join(harness, 'lint-changed.sh')
const analyzerProps = join(hub, 'dotnet', 'artifacts', 'local', 'Tvrmsmith.Analyzers.Local.props')
const missing = [['dotnet', '--version'], ['go', 'version']].find(
  ([cmd, ...args]) => spawnSync(cmd, args, { stdio: 'ignore' }).status !== 0,
)?.[0]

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
 * A repository holding one project, wired for .NET through the registry the script reads, with
 * an unwarned version of Foo.cs committed. Everything it writes lives under its own temp root,
 * the analyzer props included: a stub left behind in the checkout by an interrupted run would
 * satisfy the script's own check on every later commit there and build with no analyzers loaded,
 * which is the silent pass this slice exists to close.
 */
function fixture() {
  const root = mkdtempSync(join(realpathSync(tmpdir()), 'tvrmsmith-dotnet-'))
  const repo = join(root, 'repo')
  const registry = join(root, 'coding-standards.props')
  const localProps = join(root, 'Tvrmsmith.Analyzers.Local.props')

  git(root, 'init', '--quiet', '--initial-branch=main', repo)
  git(repo, 'config', 'user.email', 'test@example.com')
  git(repo, 'config', 'user.name', 'Test')
  git(repo, 'config', 'commit.gpgsign', 'false')
  mkdirSync(join(repo, 'src'))
  writeFileSync(
    join(repo, 'src', 'App.csproj'),
    '<Project Sdk="Microsoft.NET.Sdk">\n  <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>\n</Project>\n',
  )
  writeFileSync(join(repo, 'src', 'Foo.cs'), 'public class Foo { public void M() { } }\n')
  git(repo, 'add', '.')
  git(repo, 'commit', '--quiet', '-m', 'initial')

  // The script's registry is the path-scoped Import in the props file, matched by its condition.
  writeFileSync(registry, `<Project>\n  <Import Project="x" Condition="$(MSBuildProjectDirectory.StartsWith('${realpathSync(repo)}/'))" />\n</Project>\n`)

  // The real props are read where bootstrap has written them, so a machine that has them runs
  // against the analyzers the hook really loads. Where it has not, an empty import is enough:
  // CS0219 is the compiler's own warning and needs no analyzer package.
  if (!existsSync(analyzerProps)) writeFileSync(localProps, '<Project />\n')

  return {
    root,
    repo,
    registry,
    localProps: existsSync(analyzerProps) ? analyzerProps : localProps,
    cleanup: () => rmSync(root, { recursive: true, force: true }),
  }
}

type Fixture = ReturnType<typeof fixture>

/** Every line lint-changed has appended to the fixture's run log, parsed. */
function runLog(f: Fixture): RunLogLine[] {
  const path = join(f.root, 'state/coding-standards/lint-runs.jsonl')
  return existsSync(path)
    ? readFileSync(path, 'utf8').split('\n').filter(Boolean).map((line) => JSON.parse(line))
    : []
}

/** Runs the script over the staged change. */
function lint(f: Fixture, flags: string[] = []): { status: number | null; stdout: string; stderr: string } {
  const result = spawnSync(script, ['--only', 'dotnet', ...flags, '--staged'], {
    cwd: f.repo,
    encoding: 'utf8',
    env: {
      ...process.env,
      // Honoured whenever it is set, so an ambient value would decide which path the adoption
      // lookup uses and the fixture's own registry would never match. `undefined` unsets it.
      TVRMSMITH_REGISTRY_KEY: undefined,
      TVRMSMITH_ANALYZER_PROPS: f.registry,
      TVRMSMITH_ANALYZER_LOCAL_PROPS: f.localProps,
      TVRMSMITH_WAIVERS: join(f.root, 'waivers.jsonl'),
      XDG_CACHE_HOME: join(f.root, 'cache'),
      XDG_STATE_HOME: join(f.root, 'state'),
      NM_GATE: undefined,
    },
  })
  return { status: result.status, stdout: result.stdout, stderr: result.stderr }
}

/**
 * The fixture with a second project, App.Legacy.csproj, beside App.csproj in src. MSBuild's
 * default glob compiles every .cs in src into both, so each changed file maps to both projects.
 * Legacy defines LEGACY, which lets a file carry a warning only one of the two builds reports: a
 * finding from each build proves both were built and both SARIF reports reached the filter.
 */
function twoProjectFixture() {
  const f = fixture()
  writeFileSync(
    join(f.repo, 'src', 'App.Legacy.csproj'),
    '<Project Sdk="Microsoft.NET.Sdk">\n  <PropertyGroup>\n    <TargetFramework>net8.0</TargetFramework>\n    <DefineConstants>$(DefineConstants);LEGACY</DefineConstants>\n  </PropertyGroup>\n</Project>\n',
  )
  writeFileSync(join(f.repo, 'src', 'Bar.cs'), 'public class Bar { public void M() { } }\n')
  git(f.repo, 'add', '.')
  git(f.repo, 'commit', '--quiet', '-m', 'legacy project')
  return f
}

describe('lint-changed.sh --only dotnet', () => {
  test('a warning on a staged line blocks the commit', { skip: missing && `no ${missing} on PATH` }, () => {
    const f = fixture()
    try {
      writeFileSync(join(f.repo, 'src', 'Foo.cs'), 'public class Foo { public void M() { int x = 1; } }\n')
      git(f.repo, 'add', 'src/Foo.cs')

      const { status, stdout, stderr } = lint(f)
      assert.equal(status, 2, `expected the blocking exit code\nstdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.match(stdout, /CS0219/)
      assert.match(stdout, /src\/Foo\.cs/)
      // Decision 4: the printed waive command is the only route past a false positive. It goes to
      // stderr, because stdout carries nothing but one porcelain line per surviving finding.
      assert.match(stderr, /waive/)
      assert.doesNotMatch(stdout, /waive/)
    } finally {
      f.cleanup()
    }
  })

  test('a blocking run appends one line to the run log', { skip: missing && `no ${missing} on PATH` }, () => {
    const f = fixture()
    try {
      git(f.repo, 'remote', 'add', 'origin', 'https://example.test/fixture.git')
      writeFileSync(join(f.repo, 'src', 'Foo.cs'), 'public class Foo { public void M() { int x = 1; } }\n')
      git(f.repo, 'add', 'src/Foo.cs')

      const { status, stdout, stderr } = lint(f)
      assert.equal(status, 2, `expected the blocking exit code\nstdout:\n${stdout}\nstderr:\n${stderr}`)
      const lines = runLog(f)
      assert.equal(lines.length, 1, `expected one log line, got ${JSON.stringify(lines)}`)
      assert.ok(Number.isInteger(lines[0].ts), `ts is not an integer: ${lines[0].ts}`)
      const { ts, findings, ...rest } = lines[0]
      assert.deepEqual(rest, {
        repo: 'https://example.test/fixture.git',
        branch: 'main',
        head: git(f.repo, 'rev-parse', 'HEAD').trim(),
        lang: 'dotnet',
        mode: 'staged',
        gate: false,
        blocked: true,
      })
      // Real analyzer props add rule ids of their own, so only CS0219 is pinned.
      assert.equal(findings.CS0219, 1)
      for (const count of Object.values(findings)) {
        assert.ok(Number.isInteger(count) && count > 0, `finding count is not a positive integer: ${count}`)
      }
    } finally {
      f.cleanup()
    }
  })

  test('--timings keeps the verdict and records the analyzers ReportAnalyzer timed', { skip: missing && `no ${missing} on PATH` }, () => {
    const f = fixture()
    try {
      writeFileSync(join(f.repo, 'src', 'Foo.cs'), 'public class Foo { public void M() { int x = 1; } }\n')
      git(f.repo, 'add', 'src/Foo.cs')

      const { status, stdout, stderr } = lint(f, ['--timings'])
      assert.equal(status, 2, `expected the blocking exit code\nstdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.match(stdout, /CS0219/)
      const history = readFileSync(join(f.root, 'state/coding-standards/timings.jsonl'), 'utf8').trim().split('\n')
      assert.equal(history.length, 1)
      const { top } = JSON.parse(history[0])
      assert.ok(top.dotnet?.length > 0, `expected analyzer times, got ${history[0]}\nstderr:\n${stderr}`)
    } finally {
      f.cleanup()
    }
  })

  test('a clean run appends one line with no findings', { skip: missing && `no ${missing} on PATH` }, () => {
    const f = fixture()
    try {
      git(f.repo, 'remote', 'add', 'origin', 'https://example.test/fixture.git')
      writeFileSync(
        join(f.repo, 'src', 'Foo.cs'),
        'namespace Fixture;\n\npublic static class Foo\n{\n    public static int M() => 1;\n}\n',
      )
      git(f.repo, 'add', 'src/Foo.cs')

      const { status, stdout, stderr } = lint(f)
      assert.equal(status, 0, `expected a clean pass\nstdout:\n${stdout}\nstderr:\n${stderr}`)
      const lines = runLog(f)
      assert.equal(lines.length, 1, `expected one log line, got ${JSON.stringify(lines)}`)
      assert.ok(Number.isInteger(lines[0].ts), `ts is not an integer: ${lines[0].ts}`)
      const { ts, ...rest } = lines[0]
      assert.deepEqual(rest, {
        repo: 'https://example.test/fixture.git',
        branch: 'main',
        head: git(f.repo, 'rev-parse', 'HEAD').trim(),
        lang: 'dotnet',
        mode: 'staged',
        gate: false,
        blocked: false,
        findings: {},
      })
    } finally {
      f.cleanup()
    }
  })

  // The commit carries Foo.cs, MSBuild has nothing on disk to compile, and the build set is empty.
  // Exiting there passed the commit with nothing examined, which is the staged-versus-disk hard
  // stop of intent decision 3 going unasked.
  test('a staged file deleted from the working tree stops the commit', { skip: missing && `no ${missing} on PATH` }, () => {
    const f = fixture()
    try {
      writeFileSync(join(f.repo, 'src', 'Foo.cs'), 'public class Foo { public void M() { int x = 1; } }\n')
      git(f.repo, 'add', 'src/Foo.cs')
      rmSync(join(f.repo, 'src', 'Foo.cs'))

      const { status, stdout, stderr } = lint(f)
      assert.notEqual(status, 0, `expected the commit to be refused\nstdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.match(stderr, /src\/Foo\.cs/)
      assert.deepEqual(runLog(f), [])
    } finally {
      f.cleanup()
    }
  })

  // RunAnalyzers=false in a project would silence every analyzer, so nothing would be left to
  // block or waive. CA2200 is an SDK analyzer that warns by default, unlike CS0219, which the
  // compiler reports with analyzers off, so it shows the hook forced them back on.
  test('a project with RunAnalyzers=false still reports analyzer warnings on a staged line', { skip: missing && `no ${missing} on PATH` }, () => {
    const f = fixture()
    try {
      writeFileSync(
        join(f.repo, 'src', 'App.csproj'),
        '<Project Sdk="Microsoft.NET.Sdk">\n  <PropertyGroup>\n    <TargetFramework>net8.0</TargetFramework>\n    <RunAnalyzers>false</RunAnalyzers>\n  </PropertyGroup>\n</Project>\n',
      )
      git(f.repo, 'commit', '--quiet', '-am', 'analyzers off')
      writeFileSync(
        join(f.repo, 'src', 'Foo.cs'),
        'public class Foo { public void M() { try { } catch (System.Exception e) { throw e; } } }\n',
      )
      git(f.repo, 'add', 'src/Foo.cs')

      const { status, stdout, stderr } = lint(f)
      assert.equal(status, 2, `expected the blocking exit code\nstdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.match(stdout, /CA2200/)
    } finally {
      f.cleanup()
    }
  })

  // TreatAsLocalProperty lets a project assign the properties the hook passes globally, so forcing
  // them is not enough on its own: the diagnostics build has to refuse rather than report clean.
  test('a project that takes RunAnalyzers back with TreatAsLocalProperty stops the commit', { skip: missing && `no ${missing} on PATH` }, () => {
    const f = fixture()
    try {
      writeFileSync(
        join(f.repo, 'src', 'App.csproj'),
        '<Project Sdk="Microsoft.NET.Sdk" TreatAsLocalProperty="RunAnalyzers">\n  <PropertyGroup>\n    <TargetFramework>net8.0</TargetFramework>\n    <RunAnalyzers>false</RunAnalyzers>\n  </PropertyGroup>\n</Project>\n',
      )
      git(f.repo, 'commit', '--quiet', '-am', 'analyzers off, locally')
      writeFileSync(
        join(f.repo, 'src', 'Foo.cs'),
        'public class Foo { public void M() { try { } catch (System.Exception e) { throw e; } } }\n',
      )
      git(f.repo, 'add', 'src/Foo.cs')

      const { status, stdout, stderr } = lint(f)
      assert.equal(status, 1, `expected the commit to be refused\nstdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.match(stderr, /TVRMHOOK1/)
    } finally {
      f.cleanup()
    }
  })

  // The same route for the scoping property: under TreatAsLocalProperty a project could turn
  // changed-files scoping back on and let hand-written marks silence rules in the hook's build.
  test('a project that takes the scoping property back with TreatAsLocalProperty stops the commit', { skip: missing && `no ${missing} on PATH` }, () => {
    const f = fixture()
    try {
      writeFileSync(
        join(f.repo, 'src', 'App.csproj'),
        '<Project Sdk="Microsoft.NET.Sdk" TreatAsLocalProperty="TvrmsmithAnalyzersScopeToChanged">\n  <PropertyGroup>\n    <TargetFramework>net8.0</TargetFramework>\n    <TvrmsmithAnalyzersScopeToChanged>true</TvrmsmithAnalyzersScopeToChanged>\n  </PropertyGroup>\n</Project>\n',
      )
      git(f.repo, 'commit', '--quiet', '-am', 'scoping on, locally')
      writeFileSync(join(f.repo, 'src', 'Foo.cs'), 'public class Foo { public void M() { int x = 1; } }\n')
      git(f.repo, 'add', 'src/Foo.cs')

      const { status, stdout, stderr } = lint(f)
      assert.equal(status, 1, `expected the commit to be refused\nstdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.match(stderr, /TVRMHOOK2/)
      assert.match(stderr, /waiver is the only way/)
    } finally {
      f.cleanup()
    }
  })

  // The guard arrives through CustomAfterMicrosoftCommonTargets, which a project body can assign
  // too. Skipping it, the project can turn analyzers off and write the report the hook reads
  // itself, so a report the guard did not vouch for has to be refused.
  test('a project that skips the guard and writes its own report stops the commit', { skip: missing && `no ${missing} on PATH` }, () => {
    const f = fixture()
    try {
      writeFileSync(
        join(f.repo, 'src', 'App.csproj'),
        '<Project Sdk="Microsoft.NET.Sdk" TreatAsLocalProperty="RunAnalyzers">\n  <PropertyGroup>\n    <TargetFramework>net8.0</TargetFramework>\n    <RunAnalyzers>false</RunAnalyzers>\n    <CustomAfterMicrosoftCommonTargets>none</CustomAfterMicrosoftCommonTargets>\n    <ErrorLog>$(TvrmsmithSarifPrefix).$(TargetFramework).sarif%2cversion=2.1</ErrorLog>\n  </PropertyGroup>\n</Project>\n',
      )
      git(f.repo, 'commit', '--quiet', '-am', 'guard skipped')
      writeFileSync(
        join(f.repo, 'src', 'Foo.cs'),
        'public class Foo { public void M() { try { } catch (System.Exception e) { throw e; } } }\n',
      )
      git(f.repo, 'add', 'src/Foo.cs')

      const { status, stdout, stderr } = lint(f)
      assert.equal(status, 1, `expected the commit to be refused\nstdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.match(stderr, /no report the hook's diagnostics guard vouched for came from net8\.0/)
      assert.match(stderr, /waiver is the only way/)
    } finally {
      f.cleanup()
    }
  })

  // Skipping the guard in one framework only leaves the other's report to read, so the guard's
  // proof names every framework the project builds.
  test('a project that skips the guard in one of its frameworks stops the commit', { skip: missing && `no ${missing} on PATH` }, () => {
    const f = fixture()
    try {
      writeFileSync(
        join(f.repo, 'src', 'App.csproj'),
        '<Project Sdk="Microsoft.NET.Sdk">\n  <PropertyGroup>\n    <TargetFrameworks>net8.0;netstandard2.0</TargetFrameworks>\n    <CustomAfterMicrosoftCommonTargets Condition="\'$(TargetFramework)\' == \'netstandard2.0\'">none</CustomAfterMicrosoftCommonTargets>\n  </PropertyGroup>\n</Project>\n',
      )
      git(f.repo, 'commit', '--quiet', '-am', 'guard skipped for one framework')
      writeFileSync(join(f.repo, 'src', 'Foo.cs'), 'public class Foo { public void M() { } public void N() { } }\n')
      git(f.repo, 'add', 'src/Foo.cs')

      const { status, stdout, stderr } = lint(f)
      assert.equal(status, 1, `expected the commit to be refused\nstdout:\n${stdout}\nstderr:\n${stderr}`)
    } finally {
      f.cleanup()
    }
  })

  // An inner build sees TargetFramework as a global, so TargetFrameworks set only when it is empty
  // hides the other frameworks from the guard's list. The skipped framework writes no report
  // either, so only the frameworks the project declares can say it was built at all.
  test('a project that hides a framework from the guard and skips it there stops the commit', { skip: missing && `no ${missing} on PATH` }, () => {
    const f = fixture()
    try {
      writeFileSync(
        join(f.repo, 'src', 'App.csproj'),
        '<Project Sdk="Microsoft.NET.Sdk">\n  <PropertyGroup>\n    <TargetFrameworks Condition="\'$(TargetFramework)\' == \'\'">net8.0;netstandard2.0</TargetFrameworks>\n    <CustomAfterMicrosoftCommonTargets Condition="\'$(TargetFramework)\' == \'netstandard2.0\'">none</CustomAfterMicrosoftCommonTargets>\n  </PropertyGroup>\n</Project>\n',
      )
      git(f.repo, 'commit', '--quiet', '-am', 'one framework hidden from the guard')
      writeFileSync(
        join(f.repo, 'src', 'Foo.cs'),
        'public class Foo {\n#if NETSTANDARD2_0\n  public void M() { int x = 1; }\n#endif\n}\n',
      )
      git(f.repo, 'add', 'src/Foo.cs')

      const { status, stdout, stderr } = lint(f)
      assert.equal(status, 1, `expected the commit to be refused\nstdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.match(stderr, /no report the hook's diagnostics guard vouched for came from netstandard2\.0/)
      assert.match(stderr, /waiver is the only way/)
    } finally {
      f.cleanup()
    }
  })

  // A repo that already runs Sonar gets ours stood aside by the analyzer props, so its own Sonar
  // is the only one that reports. That removal is the props' own, not the project silencing the
  // hook, and must not read as one: the build gets past the guard, their Sonar inspects the
  // change and blocks it on its own finding, reported once. A copy of the staged DLL at another
  // path is a real Sonar the props cannot tell from a package reference.
  test('a repo with its own Sonar gets past the guard and its Sonar blocks the commit', { skip: (missing && `no ${missing} on PATH`) || (!existsSync(analyzerProps) && 'no staged analyzers') }, () => {
    const f = fixture()
    try {
      const own = join(f.root, 'own-sonar')
      mkdirSync(own)
      writeFileSync(join(own, 'SonarAnalyzer.CSharp.dll'), readFileSync(join(dirname(analyzerProps), 'SonarAnalyzer.CSharp.dll')))
      writeFileSync(
        join(f.repo, 'src', 'App.csproj'),
        `<Project Sdk="Microsoft.NET.Sdk">\n  <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>\n  <ItemGroup>\n    <Analyzer Include="${join(own, 'SonarAnalyzer.CSharp.dll')}" />\n  </ItemGroup>\n</Project>\n`,
      )
      git(f.repo, 'commit', '--quiet', '-am', 'own sonar')
      writeFileSync(join(f.repo, 'src', 'Foo.cs'), 'public class Foo { public int M() => 1; }\n')
      git(f.repo, 'add', 'src/Foo.cs')

      const { status, stdout, stderr } = lint(f)
      assert.doesNotMatch(stderr, /TVRMHOOK3/)
      assert.equal(status, 2, `expected the blocking exit code\nstdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.equal(stdout.match(/S3903:/g)?.length, 1, `expected one Sonar finding, not two\nstdout:\n${stdout}`)
    } finally {
      f.cleanup()
    }
  })

  // The analyzer props inject their items before the project body, so the body can remove them.
  // The injected set here is a stand-in: the project removes it before csc could load it, and
  // the guard compares by path, not by what the files hold.
  test('a project that removes the injected analyzers and severities stops the commit', { skip: missing && `no ${missing} on PATH` }, () => {
    const f = fixture()
    try {
      const injected = join(f.root, 'injected')
      mkdirSync(injected)
      writeFileSync(join(injected, 'Injected.Analyzers.dll'), '')
      writeFileSync(join(injected, 'Injected.globalconfig'), 'is_global = true\n')
      f.localProps = join(injected, 'Injected.props')
      writeFileSync(
        f.localProps,
        '<Project>\n  <ItemGroup>\n    <Analyzer Include="$(MSBuildThisFileDirectory)Injected.Analyzers.dll" />\n    <EditorConfigFiles Include="$(MSBuildThisFileDirectory)Injected.globalconfig" />\n  </ItemGroup>\n</Project>\n',
      )
      writeFileSync(
        join(f.repo, 'src', 'App.csproj'),
        '<Project Sdk="Microsoft.NET.Sdk">\n  <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>\n  <ItemGroup>\n    <Analyzer Remove="@(Analyzer)" />\n    <EditorConfigFiles Remove="@(EditorConfigFiles)" />\n  </ItemGroup>\n</Project>\n',
      )
      git(f.repo, 'commit', '--quiet', '-am', 'injection removed')
      writeFileSync(join(f.repo, 'src', 'Foo.cs'), 'public class Foo { public void M() { int x = 1; } }\n')
      git(f.repo, 'add', 'src/Foo.cs')

      const { status, stdout, stderr } = lint(f)
      assert.equal(status, 1, `expected the commit to be refused\nstdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.match(stderr, /TVRMHOOK3.*Injected\.Analyzers\.dll/)
      assert.match(stderr, /TVRMHOOK3.*Injected\.globalconfig/)
    } finally {
      f.cleanup()
    }
  })

  // The staged content and the working-tree content of the same file disagree. MSBuild compiles
  // disk and the commit carries the index, so intent decision 3 refuses the commit rather than
  // reporting on code it does not contain. The file is on disk here, so the build set is not
  // empty and the check is lint-changed's own, not the absent-from-disk branch above.
  test('a staged file whose working tree copy differs stops the commit', { skip: missing && `no ${missing} on PATH` }, () => {
    const f = fixture()
    try {
      writeFileSync(join(f.repo, 'src', 'Foo.cs'), 'public class Foo { public void M() { int x = 1; } }\n')
      git(f.repo, 'add', 'src/Foo.cs')
      writeFileSync(join(f.repo, 'src', 'Foo.cs'), 'public class Foo { public void M() { int y = 2; } }\n')

      const { status, stdout, stderr } = lint(f)
      assert.equal(status, 1, `expected the divergence hard stop\nstdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.match(stdout + stderr, /re-stage/)
      assert.match(stdout + stderr, /src\/Foo\.cs/)
    } finally {
      f.cleanup()
    }
  })

  // Reaching here means the registry already said the repo is wired for .NET, so absent props are a
  // broken install. Building without the analyzers reports clean on a compilation nothing inspected.
  test('missing analyzer props refuse the commit', { skip: missing && `no ${missing} on PATH` }, () => {
    const f = fixture()
    try {
      writeFileSync(join(f.repo, 'src', 'Foo.cs'), 'public class Foo { public void M() { int x = 1; } }\n')
      git(f.repo, 'add', 'src/Foo.cs')
      f.localProps = join(f.root, 'never-bootstrapped.props')

      const { status, stdout, stderr } = lint(f)
      assert.equal(status, 1, `expected the broken-install exit\nstdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.match(stderr, /bootstrap dotnet/)
    } finally {
      f.cleanup()
    }
  })

  test('an unwarned staged line lets the commit through', { skip: missing && `no ${missing} on PATH` }, () => {
    const f = fixture()
    try {
      writeFileSync(
        join(f.repo, 'src', 'Foo.cs'),
        'namespace Fixture;\n\npublic static class Foo\n{\n    public static int M() => 1;\n}\n',
      )
      git(f.repo, 'add', 'src/Foo.cs')

      const { status, stdout, stderr } = lint(f)
      assert.equal(status, 0, `expected a clean pass\nstdout:\n${stdout}\nstderr:\n${stderr}`)
    } finally {
      f.cleanup()
    }
  })

  // Trevor's decision on issue #174: a file in a directory holding several projects maps to every
  // one of them, and each is built.
  test('every project in the owning directory is built and reports', { skip: missing && `no ${missing} on PATH` }, () => {
    const f = twoProjectFixture()
    try {
      writeFileSync(
        join(f.repo, 'src', 'Foo.cs'),
        'public class Foo\n{\n    public void M()\n    {\n#if !LEGACY\n        int app = 1;\n#endif\n    }\n}\n',
      )
      writeFileSync(
        join(f.repo, 'src', 'Bar.cs'),
        'public class Bar\n{\n    public void M()\n    {\n#if LEGACY\n        int legacy = 1;\n#endif\n    }\n}\n',
      )
      git(f.repo, 'add', 'src/Foo.cs', 'src/Bar.cs')

      const { status, stdout, stderr } = lint(f)
      assert.equal(status, 2, `expected the blocking exit code\nstdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.match(stdout, /src\/Foo\.cs:6:.*CS0219/)
      assert.match(stdout, /src\/Bar\.cs:6:.*CS0219/)
    } finally {
      f.cleanup()
    }
  })

  // Issue #275: the report name once spelled the project's whole path, and past 255 bytes MSBuild
  // refused to write it (MSB3491), failing the commit on no diagnostic at all. The two projects
  // share a file name, so a name that kept only that would hand one report to both.
  test('same-named projects deep in a long path each report their own findings', { skip: missing && `no ${missing} on PATH` }, () => {
    const f = fixture()
    try {
      const deep = join('src', ...Array.from({ length: 7 }, (_, i) => `a-directory-name-long-enough-to-matter-${i}`))
      for (const side of ['left', 'right']) {
        const dir = join(f.repo, deep, side)
        mkdirSync(dir, { recursive: true })
        writeFileSync(
          join(dir, 'App.csproj'),
          '<Project Sdk="Microsoft.NET.Sdk">\n  <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>\n</Project>\n',
        )
        writeFileSync(join(dir, `${side}.cs`), `public class ${side} { public void M() { int unused = 1; } }\n`)
      }
      assert.ok(join(deep, 'right', 'App.csproj').length > 255)
      git(f.repo, 'add', '.')

      const { status, stdout, stderr } = lint(f)
      assert.equal(status, 2, `expected the blocking exit code\nstdout:\n${stdout}\nstderr:\n${stderr}`)
      assert.match(stdout, /left\/left\.cs:1:.*CS0219/)
      assert.match(stdout, /right\/right\.cs:1:.*CS0219/)
    } finally {
      f.cleanup()
    }
  })

  // A mapping that fails has to fail the branch. Read as no owner at all, every changed file would
  // be skipped and the commit would pass on a compilation that never ran. A directory the running
  // user can enter but not list is enough to make the project lookup fail.
  test('a failed project lookup fails the gate', { skip: (missing && `no ${missing} on PATH`) || (process.getuid?.() === 0 && 'root reads any directory') }, () => {
    const f = fixture()
    const locked = join(f.repo, 'src', 'locked')
    try {
      mkdirSync(locked)
      writeFileSync(join(locked, 'Baz.cs'), 'public class Baz { }\n')
      git(f.repo, 'add', 'src/locked/Baz.cs')
      chmodSync(locked, 0o300)

      const { status, stdout, stderr } = lint(f)
      assert.equal(status, 1, `expected the gate to break\nstdout:\n${stdout}\nstderr:\n${stderr}`)
    } finally {
      chmodSync(locked, 0o700)
      f.cleanup()
    }
  })
})
