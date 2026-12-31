# Context

Glossary for the coding-standards repo. Terms only, no implementation detail.

## Mode

An **enforcement mechanism**, distinguished by when it fires and what kind of judgement it applies.
Guidelines are assigned to modes, but a mode exists independently of the mapping: a mode with no
guideline behind it is legitimate, in the same way an off-the-shelf lint rule earns its place
without a guideline being written for it first.

Do not define a mode as "a home for a guideline". That reading makes a guideline-free mode
incoherent, and the repo already has guideline-free enforcement.

The modes:

| Mode | Fires | Judgement |
| --- | --- | --- |
| skill-as-guidance | before the code is written | human/agent, from prose |
| lint | after | mechanical, deterministic shape match, from source alone |
| skill-as-review | after | human/agent, from prose |
| metric-gate | after | mechanical, measured quantity against a threshold, requires executing the tests |

## Guideline

A single rule of the personal standards, carrying an id (`A1`, `D11`, `F10`). Every guideline is
assigned to exactly one mode. The mapping runs one way: a guideline needs a mode, a mode's rules do
not need a guideline.

## metric-gate

The mode that compares a **measured quantity** against a threshold. Two properties separate it from
lint, and it takes both together:

- lint decides from source alone and is free; a metric-gate must execute the tests.
- lint matches a deterministic shape; a metric-gate compares a number against a threshold.

Together these explain its two awkward properties: it is slow, and it can fail because someone
deleted a test rather than because someone changed the code.

## CRAP score

Change Risk Anti-Patterns score, per **method**: `comp(m)² × (1 − cov(m))³ + comp(m)`, where `comp`
is cyclomatic complexity and `cov` is that method's coverage fraction, 0 to 1.

At 0% coverage it reduces to `comp² + comp`; at 100% coverage it reduces to `comp`. So a threshold
is best read as the complexity tolerated in a wholly untested method: threshold 30 permits
complexity 5 untested, 18 at half coverage, 30 fully covered.

The measured unit is a method, while the rest of the harness scopes by file.

## Method span

The identity of a method for measurement purposes: its file path plus its first and last source
line. Both the complexity number and the coverage number are attributed to a span, never to a
method name. Where spans nest, a source line belongs to the smallest span containing it.

Two methods can share one span, since `int F(int x) => 1; int F(string x) => 2;` on one line is
valid C#. Attribution still consults nothing but the span, so both overloads score against the same
lines, and the extractor's signature spelling separates them only as identities. A signature is more
than a parameter list where a parameter list cannot separate two declarations on one line; the C#
extractor's `MethodSpanResult` doc comment owns that format.

Prefer "span" over "method identity" or "method key". The latter two invite a name-based reading,
which is the reading this project rejects.

## Source path

The gate's one path currency: a repo-relative, slash-separated path from the git top level. Every
path the gate handles is either already a source path or is resolved to one, and a path that cannot
be resolved fails the run rather than being matched approximately.

That rule is about the paths the gate scores. The rest of this section is about a report's own paths,
which answer at two granularities: a single path is ignored when it will not resolve, and it is the
whole report that fails.

The gate resolves the changed set and looks coverage up against it, rather than canonicalizing every
path a report mentions. One report path the gate cannot place inside the repo, or places inside it
but the diff never touched, is not the gate's business. A whole report that places no class inside
the repo root, or whose source root was erased before it was written, fails the run, and so does a
single class the gate places at two different paths inside the root, because that report contradicts
itself rather than falling short.

Prefer "source path" over "file path" or "normalized path". The point of the term is that there is
exactly one form, not that some normalizing happened.

## Touched line

A line the diff reports on its **new side**. Deleting lines touches the line at the point they were
removed from, so a deletion is a touch and not an absence. Whitespace-only differences produce no
touched lines.

## Changed method

A method span in the working tree holding at least one touched line. This is the unit the gate
measures; a method with no touched line is never measured, however badly it scores.

One touched line changes the whole method, because the metric is a per-method number. Where spans
nest, only the smallest containing span is changed, matching the rule the join already uses.

## Scope

Which change a run measures. There are four: the merge base of the current work against the default
branch, what a commit would contain, the branch point against a named ref, and an explicit list of
files. A run has exactly one, naming two is a mistake rather than a preference, and the one it has is
named in the output so a reader never has to infer it.

The file list is the odd one, because it carries no touched lines. Every method in a listed file is
changed there, which is a stated rule and not a consequence of the definition above.

## Extractor

The language-specific half of the measurement. Reads source, produces one complexity number per
method span. There is one extractor per language. It declares which file extensions it handles and
reports, per file, whether it parsed that file, so "not my language" and "nothing to measure here"
are distinguishable from "I failed".

## Gate

The language-neutral half. Consumes spans and coverage, joins them, scopes to changed code,
compares against a threshold, and decides pass or fail. A gate is the only thing that knows the
threshold, and it is shared across every language. It hosts more than one metric, so do not name it
after any of them.

## Metric

A single measured quantity the gate computes per method and compares against a threshold. CRAP is
the first. A metric declares the inputs it needs, and the gate demands an input only when a selected
metric declared it.

## lint-changed

The language-neutral half of the **lint** mode, and the counterpart to the gate. Reads a linter's
own report, keeps the findings the change is answerable for, and decides whether the commit stops.
It is shared across every language; the language-specific half is the linter itself plus a parser
that reads its report format.

Do not call it a gate. A gate compares a measured quantity against a threshold, and this has no
threshold. It has a rule.

## Finding

One diagnostic, as the linter reported it: a rule id, a message, a severity left as the tool said
it, the language the parser for that report format stamps on it, and one or more **locations**. A location is a span in one source file, inclusive of both lines,
carrying the column its first line starts at. Nothing scopes on the column, which is there so the
reported line can point at the finding. Primary and related locations are the same kind of thing
here, because the in-scope rule treats them alike.

The language, the rule, the message and the locations are the whole identity. The language is in it
because one filter reads every language's reports, and the same rule id can mean unrelated things in
two languages. Two reports carrying all four the same are one finding, not two, so a project built
for several target frameworks and a file linked into two projects each report their warning once.
Neither the framework nor the owning project is part of what the tool judges, and a duplicate would
print twice and demand a second **waiver** for one line of code.

## In scope

A finding is in scope when any of its locations holds a **touched line**. The touched-line
definition is the one above, shared with the gate except for a moved file. Lint compares a file git
pairs with a deleted one against that file, so a line that only changed path is not touched. A
finding in scope blocks the commit. A finding out of scope is dropped and never reported, so a
legacy file you touch one line in hands you no backlog.

A few rule ids ignore scope: the ones saying the report proves nothing about the code underneath it,
where a clean scope result would be meaningless. Three kinds reach that route. An analyzer that
failed to load, which Roslyn reports at no location at all. A package that does not compile, which
golangci-lint reports as one `typecheck` issue at line 1, so an untouched first line would otherwise
let a tree that does not build through. And anything reported under `UNPARSED`, which covers both
a report entry no parser could read and a file ESLint marks as never parsed, because dropping
either silently would be indistinguishable from a clean file.

A finding that ignores scope and carries no path is waived on the language and the rule alone, since
there is no path to name.

A finding the target repo already suppressed in its own source, with a `#pragma` or a
`[SuppressMessage]`, never reaches the scope question. That repo made its decision and this tool
does not reopen it. The exception is a rule that declares itself unconfigurable: it is not
suppressed that way, and a waiver is its only exception.

## Waiver

Permission for one rule to be suppressed on one path, once, carrying a mandatory reason. Waivers
live in an append-only log at `${XDG_STATE_HOME:-~/.local/state}/coding-standards/waivers.jsonl`,
machine-local and outside every repo, so nothing about them is committed. One waiver covers one
finding, so two findings under the same rule on the same path cost two waivers. A waiver that names
no path keys on the language and the rule alone, which is the only route out of an analyzer-load
finding, since that arrives with no location to name.

A waiver is **spent** only on a run that ends clean, because one use is one commit that actually
went through. The run is the whole commit's lint, every language it touches: one filter reads every
branch's reports, and the dispatcher spends what it matched only once no branch broke and no finding
survived. A waiver matched on a run something else blocked is reported as matched and left unspent.
Only a full `--staged` dispatcher run spends, the pre-commit hook's run. A `--since` or `--files`
run makes no commit and an `--only` run lints one language of one, so each passes a waived finding
and leaves the waiver unspent. A filter run invoked directly spends nothing however clean it ends,
because a direct run is not a commit. A spend records the index tree it was spent against, so
retrying the same commit reuses the waiver rather than burning a second.

A waiver already spent still matches on any run that will spend nothing, whichever tree it was
spent against, so a no-mistakes run relinting a rebased or fixed-up tree does not block on a
finding its own commit already went through on. The pre-commit hook's run keeps the strict rule,
unspent or spent against this same tree, because it is the one run that spends and the only guard
a new commit gets.

Spending is what makes a waiver an escape hatch rather than a permanent exception. Nothing in the
log is ever rewritten, so the file is the audit.

## Coverage report

An input the gate consumes and never produces. Someone else runs the tests. A report carries the
time it was written, so it can be judged **stale** against the source it claims to describe, and it
is the producer's timestamp that counts, not the file's.

## Method state

What the join could establish about one method span.

| State | Meaning | Effect on the score |
| --- | --- | --- |
| measured | coverage was attributed to the span | scored normally |
| structural n/a | the span holds no instrumentable lines | treated as fully covered |
| unknown | the span could not be attributed at all | excluded from scoring, fails the run, exit 1, with a typed reason |

`structural n/a` is what makes trivial members exclude themselves, where the report instruments
nothing inside them. It is not the only path: default coverlet emits a `hits="0"` line per
auto-property getter, so such a getter reads `measured` at coverage 0, and it is the CRAP
arithmetic, not the state, that keeps it blameless, complexity 1 at coverage 0 scoring 2 against a
threshold of 30. `unknown` means the join broke, never that the code is untested, because a
coverage report lists methods nobody called.

`structural n/a` is earned, not assumed: a file listed with no instrumentable line at all across the
union of every report the gate merged is a broken join, not a file of trivial members, so it reads
as unknown.
