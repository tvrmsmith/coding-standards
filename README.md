# coding-standards

Personal coding standards, in one place: the guidance skills, the lint rules that mechanically
enforce them, **and** the metric gate that scores changed methods against a threshold.

## Four enforcement modes

A mode is an enforcement mechanism, distinguished by *when* it fires and what kind of judgement it
applies. Every guideline is assigned to exactly one mode, but a mode stands on its own: one with no
guideline behind it is legitimate, in the same way an off-the-shelf lint rule earns its place
without a guideline being written for it first.

| Mode | When | What it is |
|---|---|---|
| **skill-as-guidance** | before the code is written | The skills below, loaded by the agent while writing code. |
| **lint** | after, mechanical | ESLint, Roslyn and golangci-lint rules. Deterministic shapes only — an off-the-shelf rule where one exists, a custom rule where none does. |
| **skill-as-review** | after, judgement | The same skills, read while reviewing. |
| **metric-gate** | after, mechanical, needs the tests run | The `gate/` binary. Measures a quantity per changed method and compares it against a threshold, so it costs a test run and can fail because a test was deleted. |

There is no separate review skill and no review tooling — the guidance and review modes are the
same text read at different times.

`CONTEXT.md` defines the terms these modes are built from, and `docs/adr/` records the decisions
behind the metric gate.

**The skills carry guidelines, never enforcement.** No rule ids, no plugin names, no `[review-only]`
tags. An agent that follows the guidance needs none of it, and an agent that ignores the guidance
gets told by the linter. Keeping the mapping out of the skill also keeps it in one place instead of
two that drift.

Most guidelines need judgement to spot, so the skills are their only enforcement. The rest have a
deterministic shape a linter can catch. Each of those has an id (`A1`, `D11`, `F10`) carried by the
enforcement mapping and repeated on the rule that enforces it — see the rule tables in
`packages/eslint-config-tvrmsmith/README.md`, `dotnet/README.md` and `go/README.md`.

**The mapping runs one way.** Every guideline needs an enforcement home; a rule does not have to
trace back to a guideline. An off-the-shelf rule that is already installed and already correct
earns its place without a guideline being written for it first. Most of what the preset enables is
exactly that: the `test-integrity` rules, the TypeScript, regex, Sonar and React correctness layers,
and the built-in `CA` rules on the C# side. Requiring a round trip would
mean either writing guideline prose nobody asked for or leaving a good rule off, and both are
worse than an unmapped rule.

## Layout

```
.claude-plugin/marketplace.json      # the marketplace
plugins/coding-standards/            # the plugin
  .claude-plugin/plugin.json
  skills/
    coding-standards/                # domain & DTO design, code smells, type design,
                                     # errors, comments, React effects
      SKILL.md
      react.md
    test-best-practices/             # assertion style, test structure, isolation
      SKILL.md
      references/
        dotnet-awesome-assertions.md
        dotnet-atlas.md
        react-rtl.md
packages/                            # npm
  eslint-config-tvrmsmith/           # the curated off-the-shelf preset
  eslint-plugin-tvrmsmith/           # the one custom ESLint rule
dotnet/                              # NuGet
  src/Tvrmsmith.Analyzers/           # the three custom analyzers + curated severities
  src/Tvrmsmith.MetricGate.CSharp/   # the C# extractor: method spans + cyclomatic complexity
  tests/                             # analyzer and extractor tests, a stand-in consumer, the severity proof
go/                                  # the Go lint layer: one golangci-lint binary with the
  plugin/                            #   custom analyzers compiled into it
  golangci.yml                       #   the curated config, passed to the target with --config
  test/                              #   a fixture per enabled linter, and the proof each fires
go.mod                               # one Go module, rooted here, covering internal/, gate/ and lint/
docs/                                # adr/, the decision records, plus the C# decision points
  agents/                            #   how an agent works this repo: issue tracker, triage
                                     #   labels, where the domain docs live
internal/                            # laid out to be shared by the Go binaries in this module
  gitscope/                          #   which commit a run diffs against, and which lines it touched
  srcpath/                           #   the one path currency: repo-relative, resolved
gate/                                # the metric gate: a Go binary, one TOON document on stdout
  cmd/metric-gate/
  internal/                          # scope selection, coverage, join, CRAP, TOON encoder
  test/                              # black-box tests against the built binary, with goldens
lint/                                # lint-changed: the language-neutral half of the pre-commit lint
  cmd/lint-changed/                  #   keeps the findings touching a changed line, sets the exit status
  internal/                          #   the SARIF, golangci-lint and ESLint readers, and the waiver log
  test/                              # black-box tests against the built binary
harness/                             # machine-local adoption harness: editor layer + pre-commit
experiments/                         # analysis scripts for experiments on this repo's guidance
  guidance-ab/                       #   the guidance A/B report: a Node CLI over machine-local logs
tools/                               # no-mistakes-unit.sh: runs each Test-step unit that
                                     #   .no-mistakes.yaml declares
```

`go/` carries its own modules, one per fixture and one for the plugin, because a golangci-lint
plugin is compiled into the linter rather than imported by it. Everything else Go in the repo is
one module, so a package two binaries both need moves to the root `internal/` instead of being
copied or imported across a module edge.

The plugin loader ignores `packages/`, `dotnet/`, `go/`, `internal/`, `gate/` and `lint/`. It reads only
`.claude-plugin/` and `skills/`.

## The custom rules

Everything else is off the shelf. These have no off-the-shelf equivalent:

1. `combine-assertions-on-same-object` — Roslyn (`TVRM0001`), ESLint **and** golangci-lint. The
   ESLint half is
   [written](packages/eslint-plugin-tvrmsmith/docs/rules/combine-assertions-on-same-object.md)
   and wired into the preset; `go/README.md` covers the Go half, which recognises a testify
   assertion by the callee's package rather than by an `assert.` prefix.
2. `no-suppression-before-assertion` — Roslyn only (`TVRM0002`). TypeScript is covered by
   `@typescript-eslint/no-non-null-assertion` plus a `no-restricted-syntax` selector.
3. `no-assertion-escape-cast` — Roslyn only (`TVRM0003`). Bans `((object)x).Should()`.
4. `no-assertion-without-matcher` — Roslyn only (`TVRM0004`). Catches `x.Should();` with nothing
   after it. TypeScript is covered by `jest/valid-expect`.
5. `no-dropped-async-assertion` — Roslyn only (`TVRM0005`). Catches an awaitable assertion nobody
   awaits, in the synchronous test bodies the compiler's CS4014 cannot reach. TypeScript is covered
   by `jest/valid-expect` too.
6. `comment-block-length` — Roslyn (`TVRM0006`), ESLint **and** golangci-lint, all three
   [documented together](packages/eslint-plugin-tvrmsmith/docs/rules/comment-block-length.md).
   Warns on a run of non-documentation comments over 10 lines and exempts doc comments at any
   length. StyleCop ships no length rule at all; Sonar's `S103` and `@stylistic/max-len` cap a
   physical *line*, so they flag long code and miss a long comment made of short lines. Go has
   no equivalent either, and `go/README.md` records the two ways a doc comment behaves
   differently there.
7. `no-anonymous-object-comparison`, Roslyn only (`TVRM0007`). Catches an anonymous-object
   subject compared with an anonymous-object expectation, which bundles values that share no
   object into one assertion. The rewrite is one `Should()` per value inside an `AssertionScope`,
   or, when every value is a direct member of one object, a single `BeEquivalentTo` on that
   object.
   The TypeScript preset has no counterpart.
8. `no-comments`, Roslyn (`TVRM0008`), ESLint **and** golangci-lint, all three
   [documented together](packages/eslint-plugin-tvrmsmith/docs/rules/no-comments.md). Reports
   every comment except a doc comment on a declaration, a suppression or directive a tool reads,
   and anything in a generated file. Its message tells the agent reading it that code documents
   itself, that a comment often justifies a workaround, and that what another agent needs to know
   belongs in a test. Core ESLint has only slices of it: `no-inline-comments` reaches trailing
   comments and `no-warning-comments` reaches TODO markers.
9. `no-reflection-member-write`, Roslyn only (`TVRM0009`). Catches any reflection-based write to
   a property or field, such as `PropertyInfo.SetValue` on an entity's `Id`, in a project
   `dotnet/src/Tvrmsmith.Analyzers/TestProjectRecognition.cs` recognises as a test project. The
   fix is to build the object through its real API or a test builder. TypeScript's typed layer
   reports the type-system escapes that stand in for it there, and Go's `reflect` cannot write an
   unexported field at all; `packages/eslint-config-tvrmsmith/README.md` and `go/README.md` record
   both decisions.
10. `no-raw-sql-in-migrations`, Roslyn only (`TVRM0010`). Reports raw SQL handed to an EF Core
    migration: a call to `MigrationBuilder.Sql` or an override of it, `Sql` as a method group, and
    a `SqlOperation` built by hand. A legitimate use, such as a row-level security policy or a data
    backfill, goes through a waiver. Test projects are skipped.
    [`dotnet/README.md`](dotnet/README.md#tvrm0010-no-raw-sql-in-migrations) says how its scope is
    decided. Neither TypeScript nor Go has EF Core, so there is no counterpart.
11. `no-subtype-branching`, Roslyn only (`TVRM0011`). Catches code that branches on which subtype
    a value is, through any of C#'s subtype tests, when the hierarchy is a class hierarchy declared
    in the same assembly, or a record base tests its own subtypes. The behavior belongs on the base
    as a virtual or abstract member. Record outcome unions interpreted by their callers, interface
    probes and bases from other assemblies are out of scope; `dotnet/README.md` records why.
12. `no-assertion-in-loop`, Roslyn only (`TVRM0012`). Catches a loop in a test method that
    asserts once per iteration, because the first failing case stops the test and hides the rest,
    and reports it once per loop. The rewrite is a parameterised test with one case per row, or one
    assertion over the collected results. An `AssertionScope` around the whole loop, a fixed-count
    `for` whose body never reads its counter, and a poll's deadline guard are exempt. `dotnet/README.md` records how its scope is decided.
13. `no-domain-static-helper`, Roslyn only (`TVRM0013`). In a domain project, recognised by an
    assembly-name regex, reports each public static method that is not an extension method on a
    type with no instance state or behaviour of its own or inherited. Constants, `static readonly`
    fields and other static data, pure extension-method classes, and factories in an `*Errors`
    catalog returning an `Error` or `Result` type are exempt. A helper on an enum belongs in an
    extension method.
    `dotnet/README.md` covers how the scope is decided.
14. `prefer-linq-*`, Roslyn (`TVRM0014` to `TVRM0018`) and ESLint. In production code, reports
    a `foreach` or `for...of` whose only job LINQ or one array call does: filling a list or set it
    started empty (`prefer-linq-projection`), a sum (`prefer-linq-sum`), a count (`prefer-linq-count`), returning
    `true` or `false` from an `if` and the other after the loop (`prefer-linq-any-all`), and filling
    a dictionary with `Add` (`prefer-linq-to-dictionary`). One diagnostic per shape, so each can be
    measured and waived on its own. A body that awaits or does anything else is not reported, and
    test projects are skipped. [`dotnet/README.md`](dotnet/README.md#tvrm0014-to-tvrm0018-prefer-linq)
    records the shapes and what each needs, and
    [`prefer-linq.md`](packages/eslint-plugin-tvrmsmith/docs/rules/prefer-linq.md) the TypeScript
    half, which skips test files and e2e specs by path. Go writes these loops by design and has no
    half; `go/README.md` records why.

Go needs three of the fourteen and no more. `testifylint` covers A2 and most of A5 on its own,
which is why the Go half has one hand-written assertion rule where C# needed seven, and A4 has no Go shape
at all: neither a nil dereference nor a failed type assertion can turn a missing value into a
*passing* assertion, so there is nothing to ban. `go/README.md` records that decision with the
rest of the rule tables.

The off-the-shelf layer around them is already curated: `packages/eslint-config-tvrmsmith` for
TypeScript, `go/golangci.yml` for Go, and for C# both AwesomeAssertions.Analyzers
`FAA0001`–`FAA0004` and most of the built-in `CAxxxx` rules the SDK ships quiet, disabled or at
`note` (see `dotnet/README.md` — the analyzer pairing is version-sensitive and mixing it with
FluentAssertions fails *silently*, and the `CA` set is generated from the SDK's own rule metadata
rather than a pinned list). C# also enables SonarAnalyzer.CSharp's `S3776`, cognitive complexity
at 15, the one place a complexity threshold lives in lint rather than in the metric gate;
`dotnet/README.md` records why. Each of the three carries its own rule table with a reason per
rule, and `go/README.md` also lists what it deliberately leaves off.

TypeScript also registers `eslint-plugin-jest`, for the A2 and A5 assertion rules and for a slice
of lint-only test-integrity rules. Despite the name it is not a bet on jest: those rules resolve
`expect` syntactically, so they cover vitest packages too.
`packages/eslint-config-tvrmsmith/README.md` explains the one setting this depends on.

Beyond the guideline rules, the preset enables the untyped half of `typescript-eslint`,
`eslint-plugin-regexp`, `eslint-plugin-sonarjs`, `eslint-plugin-react` and
`eslint-plugin-jsx-a11y`. Every one but the last was already an indirect dependency of the packages
being linted, with almost nothing turned on. Accessibility was the one defect class nothing covered
at all, which matters for a healthcare product, so that plugin is net-new.

The type-aware rules from those same plugins are opt-in, in a separate `eslint-config-tvrmsmith/typed`
entry point, because a typed rule in a package with no `projectService` throws and fails the run.
The machine-local wrapper adds the layer per package, wherever the package already lints with type
information, and `TVRMSMITH_TYPED_LINT` forces the answer either way.

## Install

Local development — the marketplace is read live, so skill edits take effect immediately with no
reinstall:

```bash
claude plugin marketplace add ~/dev/personal/coding-standards
claude plugin install coding-standards@coding-standards
```

Published:

```bash
claude plugin marketplace add tvrmsmith/coding-standards
```

## Distribution

Deliberately solo and machine-local: nothing is committed to the repos being linted, no CI gate,
no teammate impact. Go has no package at all — `go/build.sh` compiles the rules into a
golangci-lint binary on the machine that runs them. The packages wire up by local path while the
rules churn, and publish to
GitHub Packages (npm + NuGet) under `tvrmsmith` once they settle — not to the public registries.
