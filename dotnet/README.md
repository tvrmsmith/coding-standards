# dotnet/

Two projects, both Roslyn.

`Tvrmsmith.Analyzers` — the C# half of the lint layer: the custom Roslyn analyzers, plus
curated severities for the off-the-shelf analyzers they sit alongside. Everything below the Layout
section is about this one.

`Tvrmsmith.MetricGate.CSharp` — the C# half of the metric gate: a console tool that reads source
paths on stdin and writes one JSON document of method spans and cyclomatic complexities on stdout,
or its extension list when run with `--capabilities`. It is syntax only, never a project load. The
gate that consumes it lives in `gate/`;
[ADR 0009](../docs/adr/0009-the-csharp-extractor-is-written-in-house.md) records why it is written
in house, and [docs/csharp-decision-points.md](../docs/csharp-decision-points.md) is the list of
what scores a point, which declarations get a span, and how each one is named.

The Claude Code plugin loader ignores this directory.

## Layout

```
Directory.Build.props                        # pinned versions, the artifacts path
src/Tvrmsmith.Analyzers/
  Tvrmsmith.Analyzers.csproj
  DiagnosticIds.cs                           # the TVRM ids
  Descriptors.cs                             # titles, messages, severities, help links
  AssertionSyntax.cs                         # shared .Should() and receiver-chain recognition
  AssertionScopeSyntax.cs                    # shared AssertionScope recognition
  CombineAssertionsOnSameObjectAnalyzer.cs   # TVRM0001
  NoSuppressionBeforeAssertionAnalyzer.cs    # TVRM0002
  NoAssertionEscapeCastAnalyzer.cs           # TVRM0003
  NoAssertionWithoutMatcherAnalyzer.cs       # TVRM0004
  NoDroppedAsyncAssertionAnalyzer.cs         # TVRM0005
  CommentBlockLengthAnalyzer.cs              # TVRM0006
  NoAnonymousObjectComparisonAnalyzer.cs     # TVRM0007
  NoCommentsAnalyzer.cs                      # TVRM0008
  NoReflectionMemberWriteAnalyzer.cs         # TVRM0009
  TestProjectRecognition.cs                  # decides which compilations are test projects
  NoRawSqlInMigrationsAnalyzer.cs            # TVRM0010
  NoSubtypeBranchingAnalyzer.cs              # TVRM0011, every C# subtype test
  SubtypeTestScope.cs                        # which subtype tests TVRM0011 reports
  NoAssertionInLoopAnalyzer.cs               # TVRM0012
  NoDomainStaticHelperAnalyzer.cs            # TVRM0013
  PreferLinqAnalyzer.cs                      # TVRM0014 to TVRM0018
  LoopBody.cs                                # the one-job-per-element loop body they share
  MigrationMaintainabilitySuppressor.cs      # drops CA1505 on a migration with a generated half
  AnalyzerReleases.{Shipped,Unshipped}.md
  config/Tvrmsmith.Analyzers.globalconfig    # the curated severities
  config/Tvrmsmith.Sonar.globalconfig        # generated: S3776 on, every other Sonar rule off
  build/Tvrmsmith.Analyzers.props            # nupkg auto-import, for the published package
  local/Tvrmsmith.Analyzers.Local.props      # bare-DLL injection, for local adoption
  local/tvrmsmith-scope-changed.sh           # generates the changed-files-only severities
src/Tvrmsmith.MetricGate.CSharp/
  Program.cs                                 # --capabilities, or paths on stdin, JSON on stdout
  Extractor.cs                               # per-file parse status and spans
  MethodSpanCollector.cs                     # the spans, with the signature spelling the gate keys on
  ComplexityWalker.cs                        # the cyclomatic decision points
  CapabilitiesResult.cs, ExtractionResult.cs, FileStatusResult.cs, MethodSpanResult.cs
tools/MeasureA5/                             # buckets a target repo's assertions; the A5 measurement
tests/Tvrmsmith.Analyzers.Tests/             # the analyzers, against a real compilation
tests/Tvrmsmith.MetricGate.CSharp.Tests/     # the extractor, over fixtures/, through the real process
tests/Consumer/                              # stands in for a consuming repo
tests/verify-severities.sh                   # proves the analyzers and severities reach a build
artifacts/local/                             # generated; the stable path consumers point at
```

## The custom analyzers

The guidelines the enforcement mapping found no off-the-shelf home for. All of them are C#-only,
all default to **warning** and none is ever an error: this runs machine-locally against code other
people wrote and are not being asked to change. None ships a code fix, because in every case the
correct rewrite needs a judgement call the analyzer cannot make.

| ID | Rule | Flags |
|---|---|---|
| `TVRM0001` | `combine-assertions-on-same-object` | consecutive assertions picking apart one object, and `HaveCount` followed by indexing into the same collection |
| `TVRM0002` | `no-suppression-before-assertion` | `!` or `?.` in the receiver chain feeding `.Should()` |
| `TVRM0003` | `no-assertion-escape-cast` | a cast to `object` whose only purpose is to reach `ObjectAssertions` |
| `TVRM0004` | `no-assertion-without-matcher` | `x.Should();` as a whole statement, with no matcher after it |
| `TVRM0005` | `no-dropped-async-assertion` | an awaitable assertion statement in a synchronous body, where CS4014 cannot see it |
| `TVRM0006` | `comment-block-length` | a run of non-documentation comments over the line budget |
| `TVRM0007` | `no-anonymous-object-comparison` | an anonymous-object subject compared with an anonymous-object expectation |
| `TVRM0008` | `no-comments` | any comment but an XML doc comment on a declaration, a ReSharper, Rider or Sonar suppression comment, or one in generated code |
| `TVRM0009` | `no-reflection-member-write` | any reflection-based write to a property or field, in a project recognised as a test project |
| `TVRM0010` | `no-raw-sql-in-migrations` | raw SQL handed to an EF Core migration: `MigrationBuilder.Sql`, an override or method group of it, or a hand-built `SqlOperation`; test projects skipped |
| `TVRM0011` | `no-subtype-branching` | a test of which subtype a value is, against a class hierarchy declared in the same assembly, or a record base testing its own subtypes |
| `TVRM0012` | `no-assertion-in-loop` | a loop in a test method that asserts once per iteration, outside an `AssertionScope` around the loop, reported once per loop |
| `TVRM0013` | `no-domain-static-helper` | in a domain project, a public static method that is not an extension method, on a type with no instance state or behaviour, declared or inherited |
| `TVRM0014` | `prefer-linq-projection` | in production code, a `foreach` that only adds to a local `List<T>` or `HashSet<T>` it started empty: `Select`, `Where` or `SelectMany`, then `ToList` or `ToHashSet` |
| `TVRM0015` | `prefer-linq-sum` | in production code, a `foreach` that only adds to a local number it started at zero: `Sum` |
| `TVRM0016` | `prefer-linq-count` | in production code, a `foreach` that only increments a local counter it started at zero: `Count` |
| `TVRM0017` | `prefer-linq-any-all` | in production code, a `foreach` that returns `true` or `false` from an `if` and the other right after the loop: `Any` or `All` |
| `TVRM0018` | `prefer-linq-to-dictionary` | in production code, a `foreach` that only calls `Add(key, value)` on a local `Dictionary` it started empty: `ToDictionary` |

Two scoping decisions carry most of the precision, and both are load-bearing:

**`TVRM0001` groups on the outermost identifier, and stands down under an `AssertionScope`.**
`response.StatusCode` and `response.Headers.Location` are reached through different intermediates
but are rooted at the same `response`, and that is enough to group them. Deliberately wide — it
will sometimes name a pair that cannot actually be combined, which is affordable at warning
severity. The counterweight is the scope: under `using (new AssertionScope())`, or after a
`using var scope = new AssertionScope();`, the property grouping is not reported at all, reading
the scope as the author saying these genuinely cannot be combined. Count-then-index still fires
inside a scope, because `BeEquivalentTo` against an expected array always works and exempting it
would make the scope a way to hide it. A lookup that differs only by a literal key groups the way
an indexer does: `headers.GetValues("A")` beside `headers.GetValues("B")`, with or without a
parameterless call such as `.Single()` on top of it. A call repeated with the same arguments
(`Load().Page` then `Load().Age`, or `Find(1).Page` then `Find(1).Age`) never opens a group, nor
does a parameterless call with no key below it (`numbers.Count` then `numbers.Count()`): those
are two calls, not one object.

**`TVRM0002` looks only at the receiver chain, never at arguments.** `Client.BaseAddress!` is a
setup precondition rather than the value under test, and the reference exempts it by name. A
file-wide search for `!` would catch it.

`TVRM0003` deliberately stops at the mechanical half of its guideline. *Which* target to assert
on instead is judgement, and stays **[review-only]** in the skill text.

**`TVRM0004` and `TVRM0005` take two of the three shapes under *Assertions Must Actually Execute*,
and the third is deliberately left out.** That third shape, an assertion inside an `if`, was
measured against the adoption target: it is common, and it is dominated by idioms that are not
violations — both branches asserting, a deliberate failure reporter whose subject is the very thing
the condition tested, and the parameterized-test pattern that asserts unconditionally and then
refines by case. No syntactic test separates those from a real skipped assertion, so it stays
**[review-only]**. `TVRM0005` stops at the enclosing `async` method for the opposite reason: the
compiler already reports CS4014 there, and a second diagnostic on the same line is pure noise.

**`TVRM0007` needs both sides anonymous, and names no matcher.** The anonymous subject is what
makes the assertion a bundle of values that share no object. A real object against an anonymous
expectation is the fix `TVRM0001` asks for, so it stays silent, and so does a projection such as
`items.Select(i => new { i.Name })`, whose subject is a real collection. Any matcher taking an
anonymous-object argument fires, `Be` included, because anonymous types override `Equals` and
compare the bundle as surely as `BeEquivalentTo` does. The message picks the fix. When every member
is `root.Member`, one level deep from one local, parameter, field, property or `this`, and
`root.Should()` offers a generic `BeEquivalentTo<T>(T)` that takes an anonymous object, it says to
assert that object with one `BeEquivalentTo` against an expectation written with the object's
member names. A renamed member still counts. A nested or indexed value does not, a member that is
not public does not because `BeEquivalentTo` skips it, and neither does a root such as a
collection, string or `DateTime` whose assertions cannot take an anonymous object, so those go to
the scope. A bundle of one other value is told to assert that value directly with
one `Should()`, which needs no scope. Otherwise it says to use an `AssertionScope`. An empty
`new { }` bundles nothing and stays silent. Either side may be a `var` local the rule follows back
to its `new { ... }`, the only other place C# can hold an anonymous type. It reads the declaration
alone, so a bundle later reassigned from a projection of the same shape still reports.

**`TVRM0009` runs only in a test project, and `TestProjectRecognition.cs` alone decides what one
is.** A compilation counts when it references a test framework (`xunit.core`, `xunit.v3.core`,
`nunit.framework`, MSTest's `Microsoft.VisualStudio.TestPlatform.TestFramework` or `TUnit.Core`),
whatever it is named, or when a `.`-separated segment of its assembly name ends with `Test`, `Tests`
or `Testing`, or starts with `Test` followed by an uppercase letter or a digit. The name half keeps
shared builder and support libraries such as `Acme.TestSupport` or `Acme.Testing`, which reference
no framework, in scope, so a write the rule refuses in a test cannot move into a builder unwaived;
a builder that really must set an infrastructure-assigned member takes a waiver. The name check is
case-sensitive, so `Acme.Testimonials`, `Acme.Contest` and `Acme.Latest` stay out. Changing the scope is an edit to that one file. Within it, a
fetched setter that is only inspected, tested for null or read for metadata such as
`SetMethod.IsPublic`, writes nothing and stays silent; a read that runs the setter or hands it on,
such as `Invoke`, `CreateDelegate`, `MethodHandle`, `MetadataToken`, `Name` (a by-name lookup
finds the setter again) or a pattern that binds anything, still reports. A read that yields anything
but a flag, a number, an enum or a `Type` is followed to where it is used: a reflection object such
as `ReturnParameter`, whose `Member` leads back to the setter, a name, or an array or struct that
may hold either, such as `Name.ToCharArray()`. It stays silent only when it ends in a flag, a
number, an enum, a `Type`, a pattern that binds nothing, or a built-in `==` or `!=` such as
`Name == "set_Id"` (a user-defined operator is handed the value and reports), and a call along the way that may copy the value into an argument,
such as `Name.CopyTo(...)`, reports. So does a read that returns by reference, such as
`Name.GetPinnableReference()`: the reference reaches the whole name, not one `char`.
**`TVRM0013` decides a domain project by assembly name, and a helper by what the type holds.**
A domain project is one whose assembly name matches a regex. The default lives only in
`NoDomainStaticHelperAnalyzer.cs`: the name needs a `.`-separated segment that is exactly
`Domain`, matched by `(^|\.)Domain(\.|$)`, so `Domain`, `Acme.Domain` and `Acme.Domain.Orders`
count and `Acme.DomainModel` does not. The default also leaves out any name
`TestProjectRecognition.IsTestAssemblyName` accepts, such as `Acme.Domain.Tests`, where static
test builders are legitimate. To widen or narrow it, a target repo sets
`tvrmsmith_domain_assembly_pattern` in its own global config, and that pattern then decides alone,
test names included; the curated globalconfig deliberately does not restate the default, so there
is one owner. A missing, blank or invalid value falls back to the default. The holder is judged on symbols, not syntax: a
`static` class, or any class, struct, record or interface with no instance member other than
constructors and nested types, declared or inherited from a base type below `object`. So a
sealed class with a private constructor cannot dodge it, and `Order : Entity` with a static
factory stays silent because it inherits its state. Each public static method that is not an
extension method is reported on its own name, with the type's name as a second location, so
adding a helper or making a type public or static blocks the commit and editing an unrelated line
of a legacy helper does not. Constants, `static readonly` fields and every other static field or
property are exempt whatever their type, as are extension methods and static abstract or virtual
interface members. A method of a class named `*Errors` that returns a type named `Error` or
`Result`, of any arity and from any assembly, or a type deriving from one, is an error-catalog
factory in the Result-pattern idiom and is exempt too. The catalog half matters: a helper
elsewhere that returns a `Result` is still domain behaviour away from its type, and reports. A
helper on an enum reports as well; its fix is to make it an extension method, which is exempt. To measure the whole backlog rather than the changed lines, build with
`-p:TvrmsmithAnalyzersScopeToChanged=false` and count `TVRM0013`. It carries the `NotConfigurable` tag, so a
waiver is its only exception; see "Rules that cannot be switched off".

**`TVRM0012` is decided by named lists and constants, so measurement can move it with one edit.**
They sit at the top of `NoAssertionInLoopAnalyzer.cs`:

- *Test method*: a method with an attribute that is, or derives from, `FactAttribute`,
  `TheoryAttribute`, `TestAttribute`, `TestCaseAttribute`, `TestCaseSourceAttribute` or
  `TestMethodAttribute`. Matched by name, so every xUnit, NUnit and MSTest version reads the same,
  and by base type, so `Theory`, `DataTestMethod` and `SkippableFact` count.
- *Loop*: `for`, `foreach` (`await foreach` and deconstruction included), `while`, `do`, and a
  delegate argument to a method named `ForEach` or `ForEachAsync`: `List<T>.ForEach`,
  `Array.ForEach`, `Parallel.ForEach` and look-alikes. A local function counts wherever the test
  method calls it or passes it, so moving the loop body into one does not hide it.
- *Assertion*: a root `.Should()`, the shape the other rules recognise, or a static call on an
  `*Assert` type in `Xunit`, `NUnit.Framework`, `NUnit.Framework.Legacy` or
  `Microsoft.VisualStudio.TestTools.UnitTesting`, the libraries `FAA0002` to `FAA0004` recognise.

- *Fixed count*: a `for` whose one declared counter starts at a constant, is compared with `<` or
  `<=` against a constant and steps with `++`, such as `for (var i = 0; i < 3; i++)`, and whose
  body never reads the counter. It repeats an action rather than iterating cases, so it is not a
  loop to the rule. A body that reads the counter, such as `actual[i].Should().Be(expected[i])`,
  walks cases and reports. A loop around a fixed-count loop still is one.
- *Inline tables are cases*: a `foreach` over a table written in its header reports like any
  other, however few rows it has, because the first failing row still hides the rest. Its rewrite
  is `[InlineData]` rows.
- *Deadline guard*: an assertion in a `while` or `do` whose subject, the `.Should()` receiver or
  a framework assert's arguments other than its message, reads a member in `ClockMembers`: `DateTime.Now` and `UtcNow`,
  `DateTimeOffset.Now` and `UtcNow`, `Stopwatch.Elapsed`, `ElapsedMilliseconds` and
  `ElapsedTicks`, `TimeProvider.GetUtcNow` and `GetLocalNow`. It checks the poll has not run out
  of time, not a case, so it is not counted. Any other assertion in the same poll still reports,
  and so does a clock check in a `for`, `foreach` or `ForEach`, which iterates cases.

A loop is reported once, at its keyword (the method name for a `ForEach` call), with each
assertion it repeats as an additional location, so a change that adds an assertion to an existing
loop still touches the finding. An assertion belongs to the innermost loop it repeats in that no
`AssertionScope` encloses, so nested loops that both assert report once each, and a local
function called from two loops reports at both.

The `AssertionScope` exemption is a scope that encloses every loop the assertion runs in. One
opened inside the loop body throws at the end of the first failing iteration, so it hides the
later cases just as a bare assertion does, and it still reports. The parts of a loop that run once, a `foreach`
collection and a `for` initializer, are not inside it. A helper method that loops is not reported
where it is declared, because it is not a test method, and neither is a lambda stored in a variable
and called from a loop. `AllSatisfy` and xUnit's `Assert.All` collect every
failure and are not loops. The rule is Roslyn only: a testify `assert` in a Go loop reports
every failing case and carries on, and the TypeScript preset has no counterpart.

`tools/MeasureA5` is how the split above was decided rather than argued. It parses a target repo
with Roslyn and counts each shape, including the sub-buckets that separate the legitimate
conditional-assertion idioms from the rest.

```bash
dotnet run --project tools/MeasureA5 -- <repo-root> [--sample N]
```

### TVRM0010 no-raw-sql-in-migrations

Raw SQL in a migration escapes the model, and with it the review a model change gets: nothing in
the model records a trigger, a policy or a backfill a migration added by hand. The rule is about
that concept, not about one method name, so it reports every way C# source can hand EF Core a raw
statement:

| Form | Reported at |
|---|---|
| `migrationBuilder.Sql(...)`, any argument order, `?.` included | the call |
| a call to an override of `Sql` on a `MigrationBuilder` subclass, and the `base.Sql` inside it | each call |
| `Sql` taken as a method group, `Func<...> run = migrationBuilder.Sql` | the method group |
| a late-bound call to `Sql` through `dynamic`, on a `dynamic` receiver or with a `dynamic` argument | the call |
| `new SqlOperation { Sql = ... }`, target-typed `new()` included | the construction |
| `new` of any type derived from `SqlOperation`, or `new T()` with `T` constrained to one | the construction |

Every raw statement a migration runs is a `SqlOperation`, and source that names it can produce one
only by calling `Sql` or by constructing the operation, so those rows cover the concept. Reflection
is the one route left open: a method or type named by a string at run time has no symbol an
analyzer can see, so `GetMethod("Sql")` or `Activator.CreateInstance` is a review matter. A helper extension
that wraps `Sql` reports once, inside the helper, because that is where the SQL is written and where
its waiver belongs; the migrations calling the helper stay silent.

Test projects are skipped, as `TestProjectRecognition.cs` decides them. A `Sql` call there is a
test double stubbing or verifying the builder, not a migration.

How the scope is decided, and how to change it:

- **The trigger is EF Core's own symbols, not a class or file shape.** The rule resolves
  `Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder` and
  `Microsoft.EntityFrameworkCore.Migrations.Operations.SqlOperation` in the compilation. A project
  that references neither registers no work at all, and a lookalike `Sql` method on a statically
  typed receiver is not reported. A late-bound `Sql` call on a `dynamic` receiver is, whatever the
  receiver holds at run time, because the compiler cannot tell it from `MigrationBuilder.Sql`. It
  reports wherever the SQL is written, not only inside classes deriving from
  `Migration`, which is what reaches a helper.
- **Generated code is analyzed.** A migration is scaffolded and then edited by hand, so an
  `<auto-generated>` header is no evidence the SQL in it was generated.
- **What it leaves out on purpose.** The SQL fragments a typed operation carries,
  `defaultValueSql`, `computedColumnSql`, an index `filter` and `AddCheckConstraint`'s `sql`, are
  read from the model and reviewed with it. A custom `IMigrationsSqlGenerator` that writes SQL for
  a custom `MigrationOperation` is provider infrastructure, registered on the context rather than
  written in a migration, and is not reported either.
- **One place to adjust.** `RawSqlEntryPoints` in `NoRawSqlInMigrationsAnalyzer.cs` holds the
  symbols that count as raw SQL and nothing else decides it. Tightening to migrations only is a
  check there that the containing type derives from `Migration`. That drops the SQL a helper wraps
  rather than moving its report to the helper's callers, since a caller invokes the helper, not
  `Sql`. Dropping a row of the table above is removing its symbol there.

A legitimate use is waived like any other finding, one waiver per finding: `lint-changed` prints
the command when the pre-commit hook blocks on it. Like every id here it is a warning, so a build
never fails on it; the hook blocks when the reported span touches a line the commit changed. It
carries the `NotConfigurable` tag, so no severity entry, `#pragma` or `[SuppressMessage]` takes its
place; see "Rules that cannot be switched off".

### `TVRM0011` no-subtype-branching

Branching on which subtype a value is spreads one hierarchy's behavior across its callers. The
fix is to put that behavior on the base as a virtual or abstract member and call it.

Every way C# asks the question counts: a type, declaration or recursive pattern in an `is`, a
`switch` statement or a `switch` expression, including one under `not` or nested in a property
pattern; `is` and `as`; `OfType<T>()`; `GetType() == typeof(T)` and `!=`; and `IsAssignableFrom`,
`IsInstanceOfType` and `IsSubclassOf`. A cast with no test is not a branch and is not reported.

The scope carries the precision. Unscoped, a prototype run against a codebase of about 1,300
projects found only about 7% of its 292 hits were real: most were record outcome unions
interpreted by the caller they were returned to, command unions whose executor needs
collaborators the record should not hold, and interface probes. A test is reported only when the
tested value's static type and the subtype are both declared in the compiling assembly, and
either the base is a class that is not a record, or the test sits inside the hierarchy itself
(`this is Sub`, or any member of the base or a subtype). Scoped that way the same codebase
reported 13 hits, all real, and still caught every test on the table-per-hierarchy entity that
motivated the rule. Narrowing to the inside-the-hierarchy test alone would have missed that case,
which is why the class clause is there. So `object`, value types, interfaces, bases from another
assembly and generated code are never reported.

`SubtypeTestScope` is the whole of that decision, so re-measuring changes one class. Like every
rule here it blocks through the pre-commit hook when the test touches a changed line, and an
exception goes through a waiver.

### TVRM0014 to TVRM0018 prefer-linq

Production C# that turns one collection into another, or into a total, a count or a yes-or-no
answer, says so with a LINQ call rather than a `foreach` that accumulates. A loop that builds an
empty list, computes a few locals and `Add`s says how rather than what, and invites the next edit to
mix a lookup, an early exit or a side effect into the same body. The rewrite is a projection, with
any per-element mapping longer than one expression in a named method or local function. A
`foreach` whose job is a side effect per element, such as sending, writing or logging, is not
reported.

One rule per shape, so a shape that misfires can be measured and waived on its own:

| ID | Loop | Rewrite |
|---|---|---|
| `TVRM0014` | `var xs = new List<T>(); foreach (...) xs.Add(f(x));` and `HashSet<T>` alike | `Select(...).ToList()`, `Where`, `SelectMany` for `AddRange`, `ToHashSet` |
| `TVRM0015` | `var total = 0m; foreach (...) total += f(x);` | `Sum(...)` |
| `TVRM0016` | `var n = 0; foreach (...) if (p(x)) n++;` | `Count(...)` |
| `TVRM0017` | `foreach (...) if (p(x)) return true; return false;` and the mirror image | `Any(...)` or `All(...)` |
| `TVRM0018` | `var d = new Dictionary<K, V>(); foreach (...) d.Add(k(x), v(x));` | `ToDictionary(...)` |

Every shape needs the same three things, and `PreferLinqAnalyzer.cs` and `LoopBody.cs` are the
whole of that decision:

- *The loop*: a plain `foreach`, not `await foreach`, over a type that is or implements
  `IEnumerable<T>`, which is what LINQ extends. A non-generic `IEnumerable`, a `Span<T>` and other
  pattern-based enumerables are not reported. The loop variable takes each element as it is: `foreach (Dog d in
  animals)` over a `List<Animal>` casts every element, which a lambda over the sequence would not,
  so it is not reported.
- *The body*: plain local declarations, then one statement, optionally under an `if` with no
  `else`. The locals become a lambda body or a `Select`, the `if` becomes a `Where`, and the one
  statement says which call collects the result. Any other statement, an `else`, a `break`, a
  `continue`, an `await` outside a nested lambda, or an assignment or increment other than the
  accumulator's own, and the loop is not reported. The body also has to lift into a lambda
  unchanged: it writes nothing declared outside it but the accumulator, and reads no `ref`, `in`
  or `out` parameter, ref local, ref struct or struct `this`, none of which a lambda can capture.
  Calls are taken as pure, so a call with a side effect in the body still reports.
- *The accumulator*: a local declared earlier in the same block that starts empty, a collection
  created with no elements (a capacity or comparer argument is allowed) or a number initialised to
  a constant zero. Nothing names it between its declaration and the loop, the loop's own collection
  included, and the body names it once, in that one statement. A dictionary counts only when filled
  by `Add`, which throws on a duplicate key as `ToDictionary` does; an indexer write keeps the last
  value, so its LINQ form would change behaviour and it is not reported. `+=` on a `string` is not
  a sum. What the statement adds is already the accumulator's own element, key, value or
  number type. LINQ takes its result type from the lambda, so an `int` added to a `List<long>`, a
  `Dog` to a `HashSet<Animal>` or an `int` summed into a `long` would give a LINQ form of another
  type, one that does not compile or overflows where the loop did not, and is not reported.

`TVRM0017` needs no accumulator: the guarded statement is `return true;` or `return false;`, and the
statement right after the loop returns the other one.

**A body that awaits is not reported.** The loop that motivated these rules maps each element,
fetches a catalog lazily on the first element that needs it, and returns early when that fetch
fails. Its LINQ form is not a projection of the same body: the fetch has to move out of the
per-element mapping first, up front or only when some element needs it, and the early exit becomes a
check around the projection. That is a design choice the analyzer cannot make, so the loop stays
silent and review carries it. Loops that exit early to find an element, the `First`,
`FirstOrDefault` and `TakeWhile` shapes, and index loops over `xs[i]`, are not in this first pass
either; they are the candidates to add once the five above have been measured on an adopted repo.

The loop is reported at its `foreach` keyword, with the accumulating statement as an additional
location, so writing a new loop or editing an existing loop's body touches the finding and editing
elsewhere in the method does not. Test projects, as `TestProjectRecognition.cs` decides them, are
skipped: test-side loops have rules of their own. All five carry the `NotConfigurable` tag, so a
waiver is their only exception; see "Rules that cannot be switched off".

## Curated severities

Two layers. **AwesomeAssertions.Analyzers `FAA0001`–`FAA0004`** is the assertion half, selected by
the enforcement mapping. All four ship as `Info`, which never surfaces in a build, so they are
elevated to `warning` — not `error`, because adoption is machine-local with no CI gate.

The second layer is **the built-in `CAxxxx` rules the SDK ships *quiet***, minus a short
exclusion list, and it maps to no guideline. Same one-directional rule as the TypeScript
`test-integrity` slice: a rule that is already installed and already correct does not need a
guideline written for it first.

Quiet means the build shows nothing without this config, and the SDK has two ways of being quiet.
Some rules ship disabled outright. The rest ship enabled at `note`, which is SARIF's spelling of
`DiagnosticSeverity.Info`: MSBuild does not print it and `TreatWarningsAsErrors` never touches it,
so the rule runs and reports into the void. That is the same position `FAA0001`-`FAA0004` are in,
and both kinds are raised to `warning` for the same reason.

No package backs that layer. The SDK already loads the analyzers, and a `.globalconfig` configures
severity by id regardless of which assembly emits the diagnostic. Setting an explicit severity is
also what *enables* a rule that ships disabled, so this reaches the same rules as
`<AnalysisMode>All</AnalysisMode>` without injecting that property and without sweeping in the
exclusions.

The rules that already report at `warning` or `error` are deliberately left alone. Raising them
here would also subject them to changed-files scoping, which would *reduce* what the target repo
already reports. A quiet rule reports nothing today, so scoping it costs nothing.

`node ../generate-ca-severities.ts` regenerates the block. It reads the rule set from the SDK
rather than a pinned list, so an SDK upgrade that adds `CA` rules picks them up instead of quietly
leaving them off, and it emits the two other places the same ids must appear — see
"Three files, one list" below. The exclusions and the reason for each are in the generator.

One `CA` report is suppressed: **`CA1505` (maintainability index) on the class of an EF Core
migration that has a generated half**. `CA1505` scores a class over all its partial declarations,
and `<timestamp>_<Name>.Designer.cs` holds the whole model, so once the model is large enough every
new migration reports, on the hand-editable `<timestamp>_<Name>.cs` where there is nothing to
simplify. `MigrationMaintainabilitySuppressor.cs` drops that report in every build the analyzer DLL
reaches. A half counts as generated when its name ends in `.Designer.cs`. `CA1505` still reports a
single method of a migration, which is scored on its own body, and every class that is not a
migration. Every other rule still runs on the migration, `TVRM0010` included. No other language
needs a half: `go/README.md` declines `maintidx`, and the ESLint preset sets no maintainability
index rule.

The pairing is version-sensitive and gets this wrong **silently**. Each analyzer gates on
`Compilation.GetTypeByMetadataName("<Namespace>.AssertionExtensions")`, and AwesomeAssertions v9
renamed that namespace, so a mismatched pair never opens the gate and the run looks clean while
emitting zero diagnostics. `AwesomeAssertions.Analyzers` pairs with AwesomeAssertions 9.x, which is
this repo's baseline; `FluentAssertions.Analyzers` pairs with FluentAssertions 6.x. The fork kept
the `FAA` prefix, so diagnostic IDs and editorconfig keys are identical across both and the
severity block itself is portable.

## Cognitive complexity: S3776, the one exception

The C# preset enables one complexity rule: **SonarAnalyzer.CSharp `S3776`**, cognitive complexity,
at a threshold of 15. Fifteen is Sonar's default for the version pinned in `Directory.Build.props`
and the same default as `sonarjs/cognitive-complexity`; nothing here sets it, and
`verify-severities.sh` asserts the boundary (a method scoring 15 is silent, 16 reports) so a Sonar
bump that moves it fails there. It is raised to `warning`, which the pre-commit lint blocks on
whenever the method holds a changed line (ADR 0010), and never `error`, for the same reason as the
`FAA` rules under Curated severities above: adoption is machine-local, and injection must never
fail a target's own build.

**Why it is an exception.** Everywhere else, complexity is the metric gate's job, and TypeScript and
Go keep that stance (`go/README.md` lists the complexity linters it leaves off, and the ESLint
preset leaves out Sonar's complexity thresholds). But the gate scores CRAP, which mixes complexity
with coverage. A project that runs lint plus mutation testing on changed lines, and not the gate,
gets the coverage half from mutation and nothing for complexity. A lint rule covers that half
wherever the preset is installed, with no test run, no coverage report and no extractor binary.

The mechanics:

- **Only `S3776` is on.** Loading the Sonar DLL turns hundreds of its other rules on at warning,
  each of which would block a commit. `config/Tvrmsmith.Sonar.globalconfig` raises `S3776` and sets
  every other Sonar id to `none`, disabled ones included so a release that turns one on cannot slip past. It has to
  be per id: Sonar's categories contain spaces, which a `dotnet_analyzer_diagnostic.category-*` key
  cannot express. `generate-ca-severities.ts` writes it from the pinned package, so a Sonar bump
  is a version edit plus a rerun.
- **A target that already runs Sonar owns every Sonar rule, `S3776` included.** In phase 1, if
  any other `SonarAnalyzer.CSharp.dll` reaches the compiler, ours and the Sonar config step aside
  before `CoreCompile`, and `S3776` joins neither `WarningsNotAsErrors` nor the changed-files
  scoping. In phase 2 NuGet unifies both references to one package, so a direct
  `PackageReference` to `SonarAnalyzer.CSharp` drops the Sonar config. Either way the target's
  Sonar settings are untouched: an `S3776` it sets to `error` stays an error on every file, and a
  target that leaves the rule at its shipped default (disabled) gets no `S3776` from us. Enable it
  in the target's own config to have it there. A consumer pinning an *older* Sonar
  than ours gets NuGet's `NU1605` downgrade error in phase 2, the same exposure the
  AwesomeAssertions.Analyzers dependency has.
- **Licence.** SonarAnalyzer.CSharp is under the SONAR Source-Available License v1.0. It is
  consumed from NuGet as a dependency (phase 2) or from the local NuGet cache at build time
  (phase 1), never redistributed from this repository.

## Where the severities have to live, and why it is not obvious

A `.globalconfig` shipped only inside the nupkg does not reach a bare `<Analyzer Include>`
consumer — and local adoption *is* the bare-DLL path. So one config file is wired up twice:

| Phase | Consumption | Adds the analyzers | Adds the severities |
|---|---|---|---|
| 1 | bare `<Analyzer Include>` via `CustomAfterMicrosoftCommonProps` | `local/…Local.props` | `local/…Local.props` |
| 2 | `PackageReference` | NuGet | `build/…props` (auto-imported) |

The build stages the analyzer DLL, `AwesomeAssertions.Analyzers.dll`, `SonarAnalyzer.CSharp.dll`,
both `.globalconfig` files and the phase-1 props file side by side into `artifacts/local/`, so every path inside that props file is
relative to itself and the directory can be moved or symlinked anywhere.

## Build and verify

```bash
dotnet test tests/Tvrmsmith.Analyzers.Tests/Tvrmsmith.Analyzers.Tests.csproj
dotnet test tests/Tvrmsmith.MetricGate.CSharp.Tests/Tvrmsmith.MetricGate.CSharp.Tests.csproj
dotnet build src/Tvrmsmith.Analyzers/Tvrmsmith.Analyzers.csproj -c Release
./tests/verify-severities.sh
```

`global.json` next to this file pins the SDK these commands build with, at `10.0.100` rolling
forward to a later feature band, so CI and a developer's machine cannot disagree about it. The
projects target `net8.0`, so running the tests also needs the 8.0 runtime installed alongside that
SDK.

`Tvrmsmith.Analyzers.Tests` runs each analyzer over snippets compiled against the real
AwesomeAssertions 9.6.0, with a fixture type that carries its own `Should()` returning a bespoke
assertions type — the shape `TVRM0003` exists for. Every rule has both halves: the violating
shape it must flag, and the compliant rewrite plus the near-misses it must stay silent on.

`verify-severities.sh` builds `tests/Consumer` — which has Central Package Management on and
references neither analyzer package, the way a consuming repo would — three times. It is a test
project, so `TVRM0010` and `TVRM0014` to `TVRM0018`, which skip test projects, report in
`tests/Consumer/Migrations/`, a sibling project it references:

1. **baseline**, no injection → zero `FAA` diagnostics. Keeps the control honest.
2. **injected** via `CustomAfterMicrosoftCommonProps` → every id in the script's `injected_ids`
   list as a *warning*, no `NU1008`/`NU1010`. For the `FAA` ids severity is the
   load-bearing assertion: both ship as `Info`, so `warning FAA0001` can only mean the
   `.globalconfig` was applied, not merely that the DLL loaded. The `TVRM` ids are already
   warnings in their own descriptors, so what they prove is delivery. `S3776` ships disabled, so
   it proves the Sonar config enabled it; this build also asserts the 15/16 boundary and that
   no other Sonar rule reports, which is what proves the rest of that file applied.
3. **packaged**, consuming the nupkg from a temp feed → the same warnings. Package layout
   fails quietly when it fails (a dependency carrying `exclude="Analyzers"` restores clean and
   emits nothing), so it gets consumed for real rather than inspected. Each run packs a unique
   `0.1.0-verify.<epoch>` version, because NuGet caches by id/version and a rebuilt `0.1.0` would
   otherwise restore as whatever `0.1.0` was first seen. Here too no Sonar rule but `S3776`
   reports.

A consumer that references `SonarAnalyzer.CSharp` itself is built next, through phase 1, with
`TreatWarningsAsErrors`, its own `S3776` set to `error`, and changed-files scoping on in a committed
git tree: its own `S1186` still reports (its defaults were not muted), its `S3776` stays an error
(not demoted, scoped away or cancelled by a second config key), and only its own Sonar DLL reaches
`csc`.

A small migration with a large `<auto-generated />` half follows: it reports no `CA1505` and still
reports `TVRM0010`, while a hand-written partial class of the same bulk still reports `CA1505`.

It then builds one more consumer, a throwaway git repository holding both violation files, to
cover changed-file scoping. The two files carry disjoint id sets, so "scoped correctly" and
"suppressed everything" are distinguishable, which is the failure that section exists to catch.

## Changed-file scoping

Roslyn has no diff awareness: analyzers run over the whole compilation, always. On a mature
codebase that is thousands of pre-existing sites across hundreds of files, all of it in code
nobody is being asked to change.

So `Tvrmsmith.Analyzers.Local.props` runs `tvrmsmith-scope-changed.sh` before `CoreCompile`. The
script writes a second global `AnalyzerConfig` — every injected id at `none`, re-raised to
`warning` in a per-file section for each changed file — and prints its path, which the target
adds to `@(EditorConfigFiles)`. A plain `dotnet build` is scoped with no wrapper, and so is the
IDE: design-time builds run `CoreCompile` too.

| | |
|---|---|
| changed set | working tree against `HEAD`, plus untracked files |
| widen it | `TVRMSMITH_SCOPE_SINCE=main` — everything the branch changed |
| turn it off | `-p:TvrmsmithAnalyzersScopeToChanged=false` — the whole standing backlog |
| regeneration window | `TVRMSMITH_SCOPE_TTL` seconds from the last scan, default 30 |

Three things about it are load-bearing and fail silently when wrong:

- **`global_level = 100`.** The curated config deliberately sits at the default level 0. At equal
  levels the conflicting entries cancel and the scoping config is ignored entirely — measured, and
  no conflict warning is emitted. Levels only order global configs against each other, so a
  matching entry in the target repo's own `.editorconfig` still outranks this one regardless.
- **Section paths must be absolute**, and resolved, for the same reason the `StartsWith` condition
  must be.
- **The generated file is a `csc` input.** Rewriting it with identical content would still move
  its timestamp and recompile the whole tree, so the script only publishes a real change. The TTL
  exists for the same reason in reverse: one build of a large solution compiles dozens of
  projects and the script runs once per project.

The scan is shared. When the config is older than the window, the first project to ask takes a
lock in the config's directory and runs git, and every other project that asks meanwhile waits and
prints what it publishes, whatever the window. The window counts from when that scan published, and
its default of 30 seconds is longer than the slowest scan seen: `git ls-files --others` has taken
17 seconds in a repository of 127,000 files under heavy load, and a shorter window has projects
queueing behind one scan after another. The cost is that a file which starts differing from `HEAD`
within 30 seconds of the last scan is not scoped in until a build after the window ends; set
`TVRMSMITH_SCOPE_TTL=0` to scan on every project. A lock whose holder has exited, or that is older
than 60 seconds, was left by a killed build. One of the projects waiting on it takes it over by
renaming its own lock over it, so the lock is never missing for a second project to take, and that
one project scans. A project that has waited 60 seconds without getting a config or the lock scans
for itself, since printing nothing would switch scoping off.

A rule that cannot be switched off ignores the `none` lines, so it is scoped through
`ChangedFileScope` instead; see "Rules that cannot be switched off".

The pre-commit hook (`harness/lint-changed.sh`'s C# branch) builds with scoping **off** on purpose. It
is keyed on what is *staged* and this is keyed on the working tree; letting both filter would make
the reported set their intersection, silently.

## Phase-1 install

`harness/bootstrap dotnet <repo>` does all of this and then proves it. By hand it is:

```xml
<!-- ~/.config/coding-standards.props — a *sibling* of ~/.config/coding-standards, which is a
     symlink into this repo; a file "inside" it would land in the working tree. -->
<Project>
  <Import Project="$(HOME)/dev/personal/coding-standards/dotnet/artifacts/local/Tvrmsmith.Analyzers.Local.props"
          Condition="$(MSBuildProjectDirectory.StartsWith('/Users/you/dev/target-monorepo/'))
                     or '$(MSBuildProjectDirectory)' == '/Users/you/dev/target-monorepo'" />
</Project>
```

```bash
export CustomAfterMicrosoftCommonProps="$HOME/.config/coding-standards.props"
```

The trailing slash on the repo path is not cosmetic: without it `StartsWith('/a/b')` also matches
`/a/b-other`. The second branch is what it costs: `MSBuildProjectDirectory` carries no trailing
slash, so a `.csproj` sitting *at* the repo root reports exactly `<repo>` and the prefix test can
never match it. The path must be the **resolved** one — MSBuild normalises
`MSBuildProjectDirectory` but does not resolve symlinks, so a prefix reached through one never
matches, and neither does the equality branch.

Bootstrap writes each path escaped twice: for MSBuild first (`%27` for `'`, `%25` for `%`, `%24`
for `$`, and likewise `@ ; ? *`), since a raw `'` ends the condition's string and MSBuild unescapes
`%XX` and expands `$(…)` before comparing, then for the XML attribute (`&amp;` for `&`). That is
what lets a checkout under `R&D` or `it's` work rather than break every build on the machine.
It edits the file by parsing it, so a hand-edited entry is found and the rest left as it was.

Nothing is committed to the target repo. The `StartsWith` condition scopes the blast radius; the
env var is global, but the props file is a no-op outside that path — verified against an
unrelated C# repo, where the `Analyzer` item group holds only the SDK's own implicit analyzers
and `WarningsNotAsErrors` is empty. Bare `<Analyzer Include>` rather than `PackageReference` is
what sidesteps Central Package Management — no `NU1008`/`NU1010`, and no dependency on the env
var being set at restore time.

Set `TvrmsmithAnalyzersEnabled=false` to switch it off for a build.

### TreatWarningsAsErrors

Injection must never fail a build that succeeded without it, and a repo that sets
`TreatWarningsAsErrors=true` — most do — would take every id here as a build *error*. So
`Tvrmsmith.Analyzers.Local.props` also sets:

```
WarningsNotAsErrors += <every configurable TVRM id>;<every FAA id>;<every enabled CA id>;AD0001;CS8032;CS8034;CS9057
```

plus `S3776` while our Sonar copy is loaded, added by `TvrmsmithYieldSonarToTarget` once the
analyzers resolve; a target that runs its own Sonar keeps its own `S3776` severity.

A rule that cannot be switched off needs no entry: the same tag keeps `TreatWarningsAsErrors` from
raising it.

### Three files, one list

The enabled ids have to appear in three places, and only the first announces itself when they
drift:

1. `config/Tvrmsmith.Analyzers.globalconfig` — the severities.
2. `local/Tvrmsmith.Analyzers.Local.props` — `WarningsNotAsErrors`. An id missing here becomes a
   build *error* wherever the target sets `TreatWarningsAsErrors`, the one outcome the injection
   promises never to cause.
3. `local/tvrmsmith-scope-changed.sh` — the `ids=` list. An id missing here escapes changed-files
   scoping and reports the whole standing backlog on every build.

`generate-ca-severities.ts` writes all three from one exclusion table, and writes the Sonar
config from the pinned package as a fourth output. `S3776` is in none of the three lists: its
severity lives in the Sonar config, and `Local.props` adds it to the other two only while our
Sonar copy is loaded, so that all of it steps aside together for a target that runs its own. `--check`
exits non-zero when any of them is stale. Rules that cannot be switched off are deliberately absent from all three; see
below.

`WarningsNotAsErrors` is an allowlist, not a switch — it becomes `csc /warnaserror-:<ids>`, so
only the named ids are demoted. Everything the target already fails on keeps failing;
`verify-severities.sh` asserts both halves against a `TreatWarningsAsErrors=true` consumer. The
last four ids are not ours to emit but exist only because we injected — an analyzer that threw,
an assembly that would not load, one built against a newer compiler — and each is a warning, so
without the exemption a crash in our code becomes a broken build of someone else's.

The exemption is set from an import that runs *before* the csproj body, so a project assigning
`WarningsNotAsErrors` without `$(WarningsNotAsErrors)` in the value would silently drop it.
`bootstrap dotnet` scans the target for that rather than trusting it.

### Rules that cannot be switched off

A blocking rule whose only exception is a `lint-changed` waiver (TVRM0009 and every rule after it)
carries Roslyn's `WellKnownDiagnosticTags.NotConfigurable` tag. `DescriptorPolicyTests` fails any
rule after TVRM0008 that leaves it off. TVRM0001 to TVRM0008 stay configurable, since target repos
may already configure them.

| Route | How it is closed |
|---|---|
| `.editorconfig` or `.globalconfig` severity, at any `global_level`, including a new file | the tag: Roslyn ignores the entry |
| `NoWarn`, a rule set | the tag |
| `#pragma warning disable` | the tag: no suppression is recorded |
| `[SuppressMessage]`, member or assembly level, `GlobalSuppressions.cs` | `lint-changed` keeps an `inSource` suppressed result of a tagged rule |
| `RunAnalyzers=false`, `RunAnalyzersDuringBuild=false` | the hook's diagnostics build passes both as global `true`, and `harness/diagnostics-pass.targets` fails that build when a project takes them back with `TreatAsLocalProperty` or sets `IsImplicitlyTriggeredBuild` |
| `TreatWarningsAsErrors`, `WarningsNotAsErrors` | already harmless: the hook blocks on a warning |
| removing the package reference | already harmless: the hook injects the DLL itself |
| `<Analyzer Remove>` or `<EditorConfigFiles Remove>` of what the hook injected | `harness/diagnostics-pass.targets` fails the hook's diagnostics build |
| assigning `CustomAfterMicrosoftCommonTargets`, which skips `harness/diagnostics-pass.targets`, in some frameworks or all | the targets file writes a proof beside each framework's report, and the hook refuses any framework the project declares, or a report names, without one |
| `BannedSymbols.txt` | not a route: only RS0030 reads it, and no Tvrmsmith rule reads AdditionalFiles |

What stays open is build logic aimed at the hook itself: a project's own target that writes the
proof, or a condition on the hook's own properties that changes what its diagnostics build
compiles, such as a `Compile Remove` of a changed file. A reviewer reads that as code written to
get past the hook, not as a setting.

When one of these rules reaches the hook, `lint-changed` says to change the code first, then that a
waiver is the only way to ask for an exception when no code change clears it, and then prints the
waive command.

The tag also makes the rule ignore the `none` lines changed-files scoping writes, so the scope
script marks the build and each changed file, and `ChangedFileScope.Reports` reads those marks
through `TvrmsmithAnalyzersScopeToChanged`, a `CompilerVisibleProperty`. The hook passes that
property as a global `false`, and `harness/diagnostics-pass.targets` fails that build when a
project takes it back with `TreatAsLocalProperty`, so a mark written by hand silences nothing there.

The descriptor stays a `Warning`, for the reasons on `Descriptors`: the tag also keeps
`TreatWarningsAsErrors` from raising it, and `lint-changed` does the blocking.

Adding such a rule:

1. Pass `customTags: WellKnownDiagnosticTags.NotConfigurable` to its descriptor.
2. Call `ChangedFileScope.Reports` before every `ReportDiagnostic`, and test that an unchanged file
   of a scoped build stays silent.
3. Leave its id out of `ours` in `generate-ca-severities.ts`, so it is in none of the three files,
   and name it in the globalconfig's comment on these rules.
4. Keep it in `injected_ids` in `tests/verify-severities.sh`, which still proves delivery.

### IDE

The language server reads the same MSBuild evaluation, so nothing extra is needed beyond the env
var being visible to it. A GUI-launched IDE inherits from launchd and never sees a shell profile,
which is why `bootstrap dotnet` also runs `launchctl setenv` and installs a `RunAtLoad`
LaunchAgent. To check what the IDE will actually get:

```bash
dotnet msbuild <proj> -t:Compile -p:DesignTimeBuild=true -p:SkipCompilerExecution=true \
  -p:ProvideCommandLineArgs=true -getItem:CscCommandLineArgs
```

`/analyzer:`, `/analyzerconfig:` and `/warnaserror-:` in that output are the whole story.

Phase 2 publishes the package to GitHub Packages under `tvrmsmith`, not to nuget.org.
