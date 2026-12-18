# go/

The Go half of the lint layer: the custom analyzers, and the curated golangci-lint config they
are enabled from.

Not to be confused with `gate/`, which is also written in Go. That one is the metric gate, a
different mode; this directory is about Go *as a linted language*.

The Claude Code plugin loader ignores this directory.

## Layout

```
.custom-gcl.yml                      # the pinned golangci-lint version and the plugin source
golangci.yml                         # the curated config, passed to the target with --config
build.sh                             # builds bin/tvrmsmith-gcl with the go-tools override and the end-position patch, then proves all three are in it
patches/
  golangci-end-position.patch        # makes golangci-lint report where an analyzer's finding ends
plugin/
  go.mod
  plugin.go                          # one register.Plugin call per rule
  plugin_test.go                     # how each settings value resolves to a budget
  commentblocklength/
    analyzer.go                      # the Go half of comment-block-length
    analyzer_test.go
    testdata/src/blocks/blocks.go    # the shapes it must catch, and the four it must not
  combineassertions/
    analyzer.go                      # the Go half of combine-assertions-on-same-object
    analyzer_test.go
    testdata/src/                    # the fixtures, and a stand-in testify to resolve against
test/
  cases_test.go                      # every enabled linter must report in fixtures/
  fixtures/                          # its own module: one deliberate violation per enabled linter, plus a gosec one inside a _test.go
  smoke/                             # its own module: one violation, for build.sh and bootstrap
bin/                                 # generated; gitignored
```

## One binary, not a plugin to install

golangci-lint has two plugin systems, and only one of them is a real option. A Go plugin
(`.so`) has to be built with the exact toolchain and dependency versions of the golangci-lint
binary that loads it, and fails at load time when they differ. The **module** system compiles
the plugin into golangci-lint itself, so `build.sh` produces one binary that *is* the linter
plus the personal rules, and the target repository has nothing to install and nothing to
resolve.

The cost is the version pin in `.custom-gcl.yml`. The plugin links against golangci-lint's
internals, so the binary and the rules are built together against one version; raising it is an
edit to that file and a rerun of `build.sh`. The Go build cache makes the rerun cheap.

Nothing in an ordinary run notices when that pin ages, so
[`.github/workflows/golangci-pin.yml`](../.github/workflows/golangci-pin.yml) compares it against
the latest release once a week and files an issue when it is behind. It runs on its own schedule
rather than inside CI because an upstream release is not a reason for a pull request to go red.

### The go-tools override

staticcheck's `unused` analyzer, in every release up to v0.8.2, calls `objectpath.For` once per
object, and each call walks the whole package scope, so its cost grows with the square of package
size. A generated package of 20,000 types (60,000 declarations) took 386 s of `unused` alone on
v0.8.1 and 2.4 s on dominikh/go-tools `fa9ae6d`, which fixes it and is in no release yet.

`golangci-lint custom` has no setting to override a dependency of golangci-lint, and a `replace`
in `plugin/go.mod` is ignored because the plugin is a dependency, not the main module. So
`build.sh` puts a throwaway `go` shim first on `PATH` for the `custom` call. When `custom` runs
`go mod tidy` in the module it generates, the shim first adds
`replace honnef.co/go/tools => <fa9ae6d pseudo-version>`. After the build, `build.sh` checks
`go version -m` for that replacement and fails if it is missing, because a binary built without it
works and is only slow.

The override goes once a staticcheck release contains `fa9ae6d` and the version pinned in
`.custom-gcl.yml` requires that release. `golangci-pin.yml` does not know about the override, and
the workflow is left alone. Instead, the shim refuses to build when the pin requires a staticcheck
release other than the ones known to lack the fix (`v0.8.1`, `v0.8.2`), so raising the pin is the
moment someone has to look. That refusal also stops the replace from silently moving staticcheck
back to an older commit than the one golangci-lint asks for. A comment above `version:` in
`.custom-gcl.yml` says the same thing to whoever edits the pin.

`build.sh` needs some golangci-lint on `PATH` to invoke its `custom` subcommand, but which one
does not matter: `custom` builds the version it is told to, not its own.

```bash
go install github.com/golangci/golangci-lint/v2/cmd/golangci-lint@v2.16.0
./build.sh
```

The build is verified rather than trusted. A plugin that failed to register leaves a perfectly
good binary that silently enables nothing, so `build.sh` finishes by running the binary over
`test/smoke/`, which holds one deliberate violation, and fails if nothing is reported. That
violation is an eleven-line comment block, so the same run also fails unless its issue carries the
`End` the end-position patch adds.
`help linters` cannot answer the same question: it takes no `--config`, and a custom linter does
not exist until a config declares it.

Lint hooks keep running `bin/tvrmsmith-gcl` while `build.sh` rebuilds it, so the build happens
in a staging directory under `bin/`, both proofs run on the staged binary, and only a binary that
passed them is renamed over the old one. A failed build leaves the old binary working, and the
rename gives the path a new inode, which macOS needs: it SIGKILLs a signed binary rewritten in
place. The smoke run passes `--allow-serial-runners`, as the hook does, so it waits for a lint run
elsewhere on the machine that holds golangci-lint's lock instead of exiting 3.

## The custom analyzers

| Linter name | Rule | Guideline | Flags |
|---|---|---|---|
| `tvrmsmith-comment-block-length` | `comment-block-length` | Comments | a run of non-documentation comments over 10 lines |
| `tvrmsmith-combine-assertions` | `combine-assertions-on-same-object` | A1 | consecutive testify assertions picking one object apart, and a length assertion followed by indexing into the same collection |
| `tvrmsmith-no-comments` | `no-comments` | Comments | every comment but a doc comment, a tool directive or suppression, or one in a generated file |

`no-raw-sql-in-migrations` (Roslyn's `TVRM0010`) has no Go half: it reads raw SQL handed to an EF
Core migration, and Go has no EF Core.

The `prefer-linq-*` rules (Roslyn's `TVRM0014` to `TVRM0018`) have no Go half. They report a C#
`foreach` that only builds a list, a sum, a count, a dictionary or a yes-or-no answer, because LINQ
says each in one call. Go has no counterpart to rewrite into: the standard library has no `Map`,
`Filter` or `Reduce`, `slices` stops at searching and sorting a slice already built, and a `for`
loop that appends is how idiomatic Go builds one slice from another.

One `register.Plugin` call per rule rather than one plugin holding every analyzer: the registered
name *is* the linter name in the config, so a name per rule is what lets each be enabled,
disabled and configured on its own.

### combine-assertions-on-same-object

A1 is the one guideline no off-the-shelf rule covers in any of the three languages, so this is
the third hand-written half, beside the ESLint rule and Roslyn's `TVRM0001`.

An assertion is recognised by the callee's package as the type checker resolved it, not by an
`assert.` prefix in the source, which is what covers the package functions, the
`*assert.Assertions` methods and a suite's own `s.Equal` with one check. That last one is the
same method reached through the embedded `*assert.Assertions`, so it needs no special case. The
cost is that this rule runs in `LoadModeTypesInfo` where `comment-block-length` runs in
`LoadModeSyntax`.

Three scoping decisions, each one a false positive not taken:

- **A run ends at any other statement.** The C# half groups across an intervening statement;
  this one does not. A run broken by real work is two arrangements, and proposing one combined
  assertion over it would change what the test does.
- **The subject has to be a field selection.** `assert.NoError(t, err)` and
  `assert.Equal(t, want, got)` are already whole-value assertions, and a chain through a call
  (`load().Title`, then `load().Size`) is two calls rather than one object. Unlike Roslyn's
  `TVRM0001`, this half takes no literal-key lookup (`h.Get("X-Id")`) or index either: the
  combined assertion is an equality on the struct, and a lookup result has no field to land on.
- **The root is a `types.Object`, not a name.** Two assertions on the same spelling in different
  scopes are not a group.

Which argument holds the value under test depends on the function: testify's expected-first
family (`Equal`, `Exactly`, `InDelta` and the rest) puts it second, everything else puts it
first. A function missing from that list costs a report rather than causing a wrong one, because
a group also needs the assertion beside it to reach into the same object.

`comment-block-length` is the third implementation of one rule — the ESLint rule and the Roslyn
analyzer `TVRM0006` are the other two — and the
[shared doc](../packages/eslint-plugin-tvrmsmith/docs/rules/comment-block-length.md) covers the
guideline, the threshold and why there is no autofix. Two things are specific to Go:

- **A doc comment is structural here, not syntactic.** The other two languages recognise a doc
  comment by its delimiter; Go uses `//` for everything, so the exemption is the group the parser
  attached to a declaration. The consequence is that prose sitting immediately above a `var`,
  `const` or `type` *inside a function body* is that declaration's doc comment and is exempt,
  where the other two halves would measure it.
- **Everything above the `package` clause is exempt too.** That region holds licence headers and
  `//go:build` constraints, neither of which justifies code, and only the group the parser
  attached as the package doc would otherwise escape.

The "a doc comment ends the run beside it" rule the other two halves need has no Go equivalent:
contiguous comment lines above a declaration are one group, which the parser attaches whole, so
the shape it guards against cannot be written.

### no-comments

The third implementation of `no-comments`, beside the ESLint rule and Roslyn's `TVRM0008`; the
[shared doc](../packages/eslint-plugin-tvrmsmith/docs/rules/no-comments.md) covers the guideline,
the message and the full exemption table. It runs in `LoadModeSyntax` and takes no settings.
Three things are specific to Go:

- **A doc comment is structural, as it is for `comment-block-length`.** It is the group the parser
  attached to a declaration or to the package clause. The trailing line comment on a struct field,
  a `const` or `var` spec or a type spec is exempt too, because godoc renders it as documentation;
  the one trailing an import is not. The cgo preamble above `import "C"` is that import's doc
  group, so it is kept.
- **A directive is the toolchain's own form.** `//` with no space, a lowercase name, a colon and
  an argument, the pattern `go/ast` uses itself, which covers `//go:build`, `//go:generate`,
  `//nolint:errcheck` and `//lint:ignore`. A bare `//nolint`, `// +build`, `//line`, `//export`,
  `//extern` and gosec's `#nosec` are added by name.
- **The region above the `package` clause is not exempt.** `comment-block-length` skips it whole;
  this rule keeps only the package doc and the directives there, so a licence header is reported.

The hub lints its own root module with this preset in CI, this rule included.

## The curated config

`golangci.yml` sets `linters.default: none` and names what it enables. A rule is there because
it was chosen, never because a preset happened to include it — the same one-directional mapping
the TypeScript preset and the C# severities follow: every guideline needs an enforcement home,
a rule does not have to trace back to a guideline.

The config is never copied into the target repository. It is passed with `--config`, so a repo
that has its own `.golangci.yml` keeps it: the personal layer is a separate run, not a merge.

### Mapped to a guideline

| Linter | Guideline | Why it is here |
|---|---|---|
| `tvrmsmith-combine-assertions` | A1 | Above. |
| `testifylint` | A2, A5 | Every checker on. Most of A2 in one linter: `empty`, `len`, `compares`, `error-is-as`, `bool-compare` and the rest each replace an assertion that reports "false != true" with one that says what was wrong. `require-error` and `go-require` are A5: an `assert` on a fatal condition lets the test carry on into a nil dereference, and `require` inside a goroutine kills the wrong stack and passes. |
| `errcheck` | Errors, unchecked result | An ignored error is the swallowed exception with no `catch` to write. |
| `errorlint` | Errors, lost context | `%v` instead of `%w` severs the chain, so `errors.Is` at the top cannot see the cause. |
| `nilerr` | Errors, fallback that masks failure | Checks the error and reports success anyway. |
| `nilnesserr` | Errors, fallback that masks failure | The same, one step subtler: returns a *different* error variable that this branch already proved is nil. |
| `bodyclose`, `sqlclosecheck`, `rowserrcheck` | Errors | A leaked handle is a silent failure that surfaces as exhaustion somewhere else entirely, in a request that did nothing wrong. `rowserrcheck` is the unchecked result again: iteration that stopped because of an error looks exactly like iteration that finished. |
| `nolintlint` | Errors, swallowed exception | A bare `//nolint` turns a linter off with no reason stated, which is the shape the Errors guideline is about, applied to the linter. `allow-unused` is on because the directives in the target repo point at its own linter set, not this one. |
| `tvrmsmith-comment-block-length` | Comments | Above. |
| `tvrmsmith-no-comments` | Comments | Above. |

### Unmapped, and that is fine

The mapping runs one way. These are on because they are right, not because prose was written for
them first: `govet`, `staticcheck` (SA, S1 and QF1, not the ST naming family), `unused`,
`ineffassign`, `durationcheck`, `makezero`, `predeclared`, `gocritic` (the diagnostic tag only),
`loggercheck`, `gosec`, and the test-integrity three, `thelper`, `tparallel` and `usetesting`.

`gosec` is net-new the way `jsx-a11y` was net-new to the TypeScript preset: no other layer here
covers security, and the code this runs over is healthcare software. Two rules are off. `G104`
is `errcheck` with a different id, and `G115` flags every int conversion that could in principle
overflow, which on real code is hundreds of sites bounded by something the linter cannot see.

`gosec` runs in `_test.go` too, and this config carries no exclusion rules at all.
golangci-lint's own exclusion presets are rejected because a guideline holds in a test as much as
in production code, and an exclusion written here would hold for every repository this preset
visits, not just this one. A rule worth keeping is worth answering at the site.

That is a reversal, and the argument it reverses was a good one. `gosec` models an attacker
reaching the input, a test supplies every input itself, and the loudest rules fire hardest on
ordinary test shapes: `G204` on a subprocess built from a variable, which is every test running a
binary it just compiled; `G304` on a read from a variable path, which is every test reading its
own `t.TempDir` fixture; `G306` and `G301` on a file the test writes and deletes in one function.
42 of the 45 findings then in the repo sat in `_test.go` and none named a real weakness.

What settled it was where the exclusion lands. This preset is the product, and it runs over other
people's repositories, so `path: _test\.go` disarms `gosec` in all of them to spare this one some
typing. The per-site answer costs more and says more: each directive names why that call is safe,
and a site whose mode was merely convenient gets tightened instead, which the sweep found for
fifteen of them. Where the rule is answered rather than fixed, the reason has to be specific
enough that it could not be pasted onto another site.

`allow-unused: true` is set on `nolintlint`, so a directive that stops suppressing anything is not
reported. That is deliberate, because a target repository's own live directives all read as dead
under this preset, but it means a `gosec` exclusion added later would silently hollow out every
directive rather than red the build. `TestThePresetStillReportsTheRulesThisRepoJustified` exists
to catch that.

### Deliberately not enabled

Written down because "we looked and said no" and "we never looked" are otherwise the same file.

| Not enabled | Why |
|---|---|
| `gocyclo`, `gocognit`, `cyclop`, `funlen`, `nestif`, `maintidx` | Complexity is the metric gate's job. It scores changed methods against a CRAP threshold that accounts for their test coverage, and a second threshold in a second tool would disagree with it on the same method. |
| `revive`, the `ST` half of `staticcheck`, `godot`, `whitespace`, `wsl`, `nlreturn`, `lll`, `varnamelen`, `tagalign` | Layout is `gofmt`'s and naming is the skill's. A rule that reports every file of a repo this layer is only visiting teaches you to ignore the run. |
| `dupl` | Duplicated Code is a smell, so it is a judgement in context. A token-count threshold reports table-driven tests. |
| `wrapcheck`, `err113` | Both make the repo adopt a wrapping policy. Which errors are sentinels and where they get wrapped is the target repo's design, not this layer's. |
| `paralleltest` | Demands `t.Parallel()` in every test. `tparallel` catches the actual bug, a test that is parallel in one half and not the other. |
| `testpackage`, `ireturn`, `nonamedreturns`, `gochecknoglobals`, `gochecknoinits`, `exhaustruct`, `mnd` | House-style bets, each with a real argument on both sides. |
| `exhaustive` | Needs to know whether a `default` case means the switch is exhaustive, which is a per-repo convention. |
| `forcetypeassert` | See A4 below. |
| `depguard`, `importas`, `goheader` | Per-repo policy with nothing to configure here. |
| `copyloopvar`, `intrange` | Obsolete: Go 1.22 fixed the loop variable and added `range` over int. |

### A4 has no Go half

A4, "don't suppress null or missing value failures", is review-only in Go, and this is the
measured answer rather than a gap.

The other two halves exist because their language offers a way to turn a missing value into a
*passing* assertion: TypeScript bans `?.` and `!` before an `expect`, and `TVRM0002` bans the
same two in C#. Go has neither. A nil dereference and a failed type assertion both panic, which
fails the test loudly, so the shape the guideline is about cannot be written that way.

The nearest real silencing is `v, _ := f()`, discarding an error and then asserting on `v`.
`errcheck`'s `check-blank` finds it, and it is off here on purpose: `_ = f()` is also how Go
says "considered and ignored" in production code, the setting cannot tell the two apart, and
turning it on repo-wide would report mostly the accepted idiom. `forcetypeassert` is off for the
same kind of reason: it flags `x.(T)` everywhere rather than before an assertion, and in a test
the unchecked assertion panics anyway.

What is left of A4 in Go is covered by `testifylint`'s `require-error`, which is the case where
an error *was* checked but with `assert`, so the test continues into the value that error made
meaningless.

### `no-reflection-member-write` has no Go half

`TVRM0009` reports a test that writes a property or field through reflection, which in C# is the
way past a `private set` or an `init`. Go has nothing for a Go half to catch. `reflect` refuses to
write an unexported field, even from inside its own package: `CanSet` is false and `SetInt` panics
with "using value obtained using unexported field", so the test fails loudly. An exported field is
already open to a plain assignment, so writing it through `reflect` gets past nothing. The one
reflective route to an unexported field goes through `unsafe`, which `gosec`'s `G103` reports here,
in tests too. A test in the field's own package can assign the field directly, but that is the
language's access rule rather than reflection, and choosing between in-package and `_test` package
tests is the house-style bet `testpackage` is off for.

## Severity, and what blocks

In an adopted repo a finding here blocks the commit when it touches a line the change wrote
(ADR 0010). `harness/lint-changed.sh`'s Go branch still passes `--issues-exit-code=0`, but that
no longer means the findings are advisory. It means golangci-lint's own exit code is reserved for
"the *run* broke", a tree that does not typecheck or an unreadable config, while the verdict over
a finding belongs to `lint-changed`, which reads the JSON report and keeps only what the change
touched.

A finding over a multi-line span is scoped by the whole span, as in C#. Stock golangci-lint
2.16.0 does not carry `analysis.Diagnostic.End` into its JSON report, so `go/build.sh` patches the
binary it builds with `go/patches/golangci-end-position.patch`, which adds an `End` to each issue
an analyzer gave one. The parser reads it, so extending an over-long comment block or a run of
assertions blocks even when the line the finding is reported at is above the change. A
golangci-lint that is not the personal binary still parses, scoping by the first line alone. The
patch goes once a golangci-lint release reports the end itself and `.custom-gcl.yml` pins it.

The C# half no longer sits here and works the same way. The injected Roslyn ids still ship at
`Warning` rather than `Error`, because the changed-line filter is what decides whether a warning
stops a commit, so raising the severity would buy nothing and would red whole-repo builds over
code other people wrote and are not being asked to change.

The hub's own root module is the exception, because here the code is ours to change. The
`gate (go)` job in [`.github/workflows/ci.yml`](../.github/workflows/ci.yml) runs this same binary
and config from the repository root over `./...`, with the default exit code, so any finding under
`gate/`, `lint/`, `internal/gitscope/` or `internal/srcpath/` reds the build. Clearing one means
tightening the code, or a `//nolint` that names the linter and gives a reason true of that site.
Never a new id in `golangci.yml`'s `gosec.excludes`, which would also disarm the rule in every repo
this layer visits.

`gosec` reaches `_test.go` in that run like every other linter, which is what the `//nolint:gosec`
directives across this repository's own tests answer, and what the tightened file modes beside them
made unnecessary.

Three Go cases hold that shut, because a config edit that disarms the sweep leaves CI green.
`TestCIDeclaresTheBlockingLintStep` in `gate/test/ci_workflow_test.go` pins the step's `run:` line
byte for byte and rejects `continue-on-error` on the step and on the job.
`TestThePresetStillReportsTheRulesThisRepoJustified` in `gate/test/preset_test.go` reads the
preset and reds on each of these keys, enumerated rather than claimed exhaustive:

| Key | What it decides |
|---|---|
| `linters.enable`, `linters.disable` | Whether `gosec` runs. `disable` is applied after `enable`, so the entry in `enable` alone proves nothing. |
| `gosec.excludes`, `gosec.includes` | Which ids report. A non-empty `includes` runs only the ids it names, which disarms all seven answered at the site (`G204`, `G301`, `G302`, `G304`, `G306`, `G702`, `G703`) while `excludes` stays clean. |
| `gosec.severity`, `gosec.confidence` | The floor a finding must clear. `G204`, `G301`, `G302`, `G304` and `G306` are all Medium, so `severity: high` empties the sweep in one word. |
| `gosec.config` | Per-rule arguments, where `G306: "0777"` loosens a mode threshold rather than excluding the rule. |
| `linters.exclusions.rules`, `paths`, `paths-except`, `presets` | How much code the armed rules run over. `paths-except` is here because it is the same disarm read as an allowlist. |
| `run.tests`, `issues.new`, `new-from-rev`, `new-from-merge-base`, `new-from-patch` | Whether `_test.go` and unchanged code are analysed at all. |
| `run.issues-exit-code` | Whether a finding fails the step, overridden from inside the config rather than on the command line. |

The last two rows are banned outright rather than pinned to their current value, because a pinned
default is still one word away from a disarmed run. `presetDisarms` is the function that
answers all of it, and its table cases feed it every one of those configs, since the committed
preset carries none of them. Known and not covered there: the output caps
`issues.max-issues-per-linter` and `issues.max-same-issues`, which `TestNeitherOutputCapTruncates`
in `go/test` pins instead.

No YAML assertion can prove `gosec` actually fires inside a `_test.go`, which is the linter's
behaviour rather than the config's. `TestGosecReportsInsideATestFile` in `go/test/cases_test.go`
runs the binary over `test/fixtures` and requires a `gosec` finding whose file ends in `_test.go`,
so an upstream rename or a future default that stops analysing tests reds there.

`go/plugin/` and `go/test/` are separate modules, so the root-module run never reaches them. The
`lint plugin (go)` job runs `go vet` and `go test` over `go/plugin`, and it does run this preset
over `go/test/smoke` and `go/test/fixtures`, but only as fixtures holding deliberate violations.
`build.sh` runs the preset over `smoke` with `--issues-exit-code 0` and fails only when the output
carries no `tvrmsmith-comment-block-length` finding, which proves the plugin is linked in and
says nothing about any other rule. `go/test/cases_test.go` runs it over `fixtures` and fails when
an enabled linter reports nothing. Either way a finding in these two modules never blocks on its
own, because what is checked is that a rule *fired*, not that the code is clean.

## What a run costs

Measured on `github.com/cli/cli` at `70e261e` (1,135 Go files), 4 cores, Go 1.27.5, this binary
and config, median of 2 or 3 runs. CPU is user plus system time for golangci and the `go list`
it starts. "Cold" means an empty golangci cache with the Go build cache already warm.

| Run | CPU, GOGC 100 | CPU, GOGC 200 | Peak memory, 100 to 200 |
|---|---|---|---|
| Hook shape: one edited package, warm cache | 3.0 s | 2.5 s | 240 to 270 MB |
| One package, cold | 11.8 s | 9.8 s | 0.6 to 0.8 GB |
| Whole repo, cold | 55.6 s | 46.4 s | 1.6 to 2.8 GB |
| Whole repo, warm | 3.3 s | 2.8 s | 160 to 220 MB |

`harness/linters/go.sh` runs the binary with `GOGC=200` unless the caller set `GOGC`. The findings
were identical in every run; only the CPU and memory moved.

Where the CPU goes, from a profile of a cold whole-repo run:

| Share | What |
|---|---|
| 24% of analyzer time | `gosec`, over half of it the taint rules (`G701` to `G710`), which build a call graph |
| 22% of process CPU | the garbage collector, which is what `GOGC` trades against memory |
| 13% of analyzer time | staticcheck's IR build, shared by `staticcheck` and `unused` |
| under 0.3% | the three `tvrmsmith-` analyzers together |

So the cost is the off-the-shelf linters, not the personal rules, and the expensive ones are the
ones this config exists for. Narrowing `gosec` or `staticcheck` to save CPU would be loosening a
rule, which is not on the table.

A warm run is cheap because golangci caches each package's findings by content. The cache is
salted with the binary's plugin hash and the linter settings, so a run goes cold:

- after `build.sh` rebuilds with any edit under `plugin/`, tests included, and after any edit to
  `linters.settings`, in every repo the hook guards;
- after the target's `go.mod` changes;
- for an entry nothing has read in five days, which golangci trims;
- partly, in a new worktree. golangci's own cache carries across checkouts, but the Go build
  cache keys a module's compiled packages by directory, so the first run recompiles them: 5.7 s
  instead of 1.1 s for one package, 74 s instead of 3.4 s for the whole repo.

The salt does not cover the go-tools override: it is the binary's version string, which hashes
`plugin/` only. After changing or dropping the override, run `bin/tvrmsmith-gcl cache clean`, or
cached findings from the old staticcheck stay in use.

Tried and dropped:

- **`GOFLAGS=-trimpath`** makes that compiled data shareable across worktrees, and a second
  worktree's whole-repo run fell from 74 s to 3 s. But golangci's cached findings then came back
  naming the *first* worktree's files, and `lint-changed` drops a finding whose file is not in the
  change, so the gate would pass silently.
- **`GOGC=off` with `GOMEMLIMIT=2GiB`** cut CPU by about a third, but every run grows to the limit
  however small it is, and a repo whose live heap passes it makes the collector run almost
  continuously.

The lint competes with whatever else the machine is doing, so the hook applies two more knobs by
default, both in the environment rather than in the preset: `GOMAXPROCS=2` caps how many cores one
run takes at once (the same total CPU spread over longer: 4.8 s instead of 3.2 s wall for a cold
package), and `nice -n 10` lowers its priority. Neither changes the findings. To give a run more
cores, set `GOMAXPROCS` in the environment the hook runs in, for example `GOMAXPROCS=8 git commit`;
the hook keeps a caller's value. The priority is fixed.

## Tests

```bash
cd plugin && go test ./...
./build.sh
cd test && go test . -count=1
```

Three layers, and each answers a question the one before it cannot.

**The analyzer tests** run each analyzer over its own `testdata/src` through `analysistest`,
which fails on an unexpected diagnostic as loudly as on a missing one. That is what makes a
handful of fixtures enough: each carries the shape the rule exists to find, and beside it the
shapes that would be false positives. For `comment-block-length` that is a licence header, a
long doc comment, two paragraphs split by a blank line and a run of trailing comments; for
`combine-assertions` it is separate objects, an interrupted run, whole-value assertions, a chain
through calls, a length assertion with no indexing and an index with no length assertion.
`combine-assertions` resolves testify out of its own `testdata/src` rather than the module
cache, which is the standard `analysistest` trick and keeps the plugin module free of a testify
dependency it would otherwise carry only for tests.

**`build.sh`** answers whether the plugin reached the binary at all, which the analyzer tests
cannot: a module plugin that failed to register leaves a perfectly good golangci-lint that
silently enables nothing. It lints `test/smoke/` and fails if the one deliberate violation there
is not reported. A linter named in the config but missing from the binary is a hard error
(`plugin "x" not found`), so the run also proves every custom name registered, not just the one
that reported.

**`test/cases_test.go`** answers whether the *config* does anything. It reads the enable list out
of `golangci.yml`, runs the binary over `test/fixtures/`, and fails on any enabled linter that
reported nothing, plus the reverse, a fixture for a linter since turned off. The expectation is
read from the config rather than listed in the test, so enabling a linter without writing a
fixture fails rather than passing quietly. It has already earned itself once: it caught that
`issues.uniq-by-line`, which defaults to true, was hiding `bodyclose` behind `gosec` and
`sqlclosecheck` behind `rowserrcheck`, because each pair reports on the same line. Being
enabled and being silent look identical from outside.

`test/fixtures` is a module of its own, because its files are deliberate violations: the `printf`
one fails the vet pass `go test` runs. So `go test ./...` in `test/` never reaches them, and
`cases_test.go` runs the binary from inside `fixtures/`.

The plugin module requires Go 1.26, which is what `golang.org/x/tools` requires; the toolchain
line in `go.mod` lets an older `go` fetch it.

## Adoption

```bash
harness/bootstrap go <repo>
```

That builds the binary, adds the repo to `~/.config/coding-standards-go-repos`, installs the
pre-commit hook and then proves the binary can load the repo. The registry file exists because
the Go side is the one language with nowhere else to record adoption: nothing is installed in
the target and the binary is machine-wide, so without it, bootstrapping one repo would silently
start linting every other repo the hook guards.

There is no editor half yet. The hook is the whole gate.
