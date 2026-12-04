# .NET Assertions: AwesomeAssertions / FluentAssertions + NUnit

AwesomeAssertions is a fork of FluentAssertions and the assertion API is identical, so everything in this reference applies to both. **AwesomeAssertions is the assumed baseline.** The one difference is the namespace: `using AwesomeAssertions;` here, `using FluentAssertions;` on the original.

Technology-specific patterns implementing the principles from the parent skill.

## Combining Assertions: `BeEquivalentTo` with Anonymous Objects

Use `BeEquivalentTo` with an anonymous object to verify multiple properties in a single assertion. Use `ExcludingMissingMembers()` when the anonymous object is a subset of the actual.

```csharp
// BAD — back-to-back assertions on same value
result.Page.Should().Be(2);
result.PageSize.Should().Be(3);
result.TotalResults.Should().Be(10);

// GOOD — single structural assertion
result.Should().BeEquivalentTo(
    new { Page = 2, PageSize = 3, TotalResults = 10 },
    o => o.ExcludingMissingMembers());
```

### Collections

```csharp
// BAD — count then index
items.Should().HaveCount(2);
items[0].Name.Should().Be("Alice");
items[1].Name.Should().Be("Bob");

// GOOD — single equivalence
items.Should().BeEquivalentTo(new[]
{
    new { Name = "Alice" },
    new { Name = "Bob" }
}, o => o.ExcludingMissingMembers());
```

When verifying only count, a direct assertion is fine:

```csharp
body.Result.Items.Should().HaveCount(2);
```

## Communicating Meaning: Expressive Assertion Methods

Choose assertion methods whose names describe the expectation:

```csharp
// BAD — generic
result.Should().NotBeNull();
result.Name.Should().Be("expected");

// GOOD — assertion method tells you what's expected
result.Should().BeEquivalentTo(
    new { Name = "expected" },
    o => o.ExcludingMissingMembers());

// GOOD — expressive chain for single collection item
items.Should().ContainSingle()
    .Which.Should().BeOfType<MyType>()
    .Which.Should().BeEquivalentTo(new { Name = "expected" });
```

### Type + Value Checking

`BeEquivalentTo` is purely structural — it does NOT check types. When you need to verify the object is a specific type AND has expected values:

```csharp
// BAD — only checks property values, not type
actual.Should().BeEquivalentTo(new { Name = "foo" });

// GOOD — verifies type, then checks property values
actual.Should().BeOfType<ExpectedType>()
    .Which.Should().BeEquivalentTo(new { Name = "foo" });
```

The `BeOfType<T>().Which` chain is a single fluent expression, not back-to-back assertions.

> **Strict typing note**: `WithStrictTyping()` / `WithStrictTypingFor()` are not available in
> AwesomeAssertions 9.6 (nor in FluentAssertions 6.x). Use `BeOfType<T>().Which` for type enforcement.

### Why Anonymous Objects for `BeEquivalentTo`?

A typed expected object is often the right call, so this is a judgment.

Typed expected objects (e.g., `new MirthChannelAuditTrail(...)`) inherit base class properties like `Timestamp` that differ between expected and actual instances — causing spurious failures. `BeOfType<T>().Which` handles type enforcement, then anonymous objects let you check only the properties you care about.

## Scoping: `AssertionScope`

When multiple assertions on the same value truly cannot be combined into `BeEquivalentTo` (e.g., mixing type checks with property checks, or assertions with different comparison strategies), wrap them in an `AssertionScope`:

```csharp
using (new AssertionScope())
{
    response.StatusCode.Should().Be(HttpStatusCode.Created);
    response.Headers.Location.Should().Be(
        new Uri(Client.BaseAddress!, Route($"/{created.Id}")));
    body.Result.ChannelName.Should().Be(request.ChannelName);
}
```

Without the scope, only the first failure is reported and subsequent assertions are never evaluated.

## Never Bundle Values into an Anonymous Subject (custom rule)

When the values come from different places, assert each one inside an `AssertionScope`. Packing
them into an anonymous object so one `BeEquivalentTo` covers them all makes a failure report a
structural diff of that throwaway type instead of the value that broke, and the expected side
needs casts to match member types.

```csharp
// BAD. Three unrelated values bundled into one comparison.
new { thrown.StatusCode, LoggedCritical = logger.Levels.Contains(LogLevel.Critical), Status = await StatusOf(id) }
    .Should().BeEquivalentTo(new { StatusCode = (HttpStatusCode?)HttpStatusCode.Forbidden, LoggedCritical = true, Status = OrderStatus.Pending });

// GOOD. One assertion per value, every failure still reported together.
using (new AssertionScope())
{
    thrown.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    logger.Levels.Should().Contain(LogLevel.Critical);
    (await StatusOf(id)).Should().Be(OrderStatus.Pending);
}
```

When every value is a direct member of one object, that object is already the subject. Keep a
single `BeEquivalentTo`, point it at the object, and write the expectation with the object's own
member names. `BeEquivalentTo` compares only the members the expectation names.

```csharp
// BAD. Members of one object copied into a throwaway shape.
new { result.Page, Size = result.PageSize }.Should().BeEquivalentTo(new { Page = 2, Size = 3 });

// GOOD. The object itself against an expectation using its member names.
result.Should().BeEquivalentTo(new { Page = 2, PageSize = 3 });
```

The analyzer fires only when both sides are anonymous objects, and its message names which fix
applies. A real object compared with an anonymous expectation is the combining pattern above, and
an anonymous object passed anywhere else, such as a request body, is not an assertion at all.

## Null Safety in Assertions (custom rule)

Never use `!` (null-forgiving) to dereference a potentially null value before asserting. Never use `?.` — it silently skips the assertion chain if the value is null, causing a false pass.

```csharp
// BAD — nullable dereference, poor failure message
response.Headers.Location!.OriginalString.Should().Contain("/items/123");

// BAD — silently passes if Location is null
response.Headers.Location?.OriginalString.Should().Contain("/items/123");

// GOOD — construct expected value, single assertion
response.Headers.Location.Should().Be(
    new Uri(Client.BaseAddress!, Route($"/{item.Id}")));
```

Note: `Client.BaseAddress!` is acceptable because `BaseAddress` is set during test setup and is a precondition, not the value under test. This guideline is about the receiver chain feeding `.Should()`.

## Assertions Must Actually Execute (custom rule)

Two of the three shapes are analyzers here. The third is a review call.

```csharp
// BAD — TVRM0004. Builds an assertions object, compares nothing, test passes.
result.Name.Should();

// BAD — TVRM0005. Returns a Task nobody awaits, so the test ends before the assertion resolves.
public void Rejects() => act.Should().ThrowAsync<InvalidOperationException>();

// GOOD
result.Name.Should().Be("Alice");
public async Task Rejects() => await act.Should().ThrowAsync<InvalidOperationException>();
```

Inside an `async` method the compiler's CS4014 already reports the dropped Task, so TVRM0005
stays quiet there and covers only the synchronous body CS4014 cannot see.

The third shape, an assertion inside an `if` or a `catch`, is **[review-only]** in C#, though
`jest/no-conditional-expect` enforces it on the TypeScript side. Measured against a large C# test
suite it is common and mostly legitimate: both branches asserting, a deliberate
failure reporter whose subject is the value the condition tested, and the parameterized-test
pattern that asserts unconditionally and then refines by case. What to look for in review is the
one that is none of those, a branch the test can skip entirely and still pass. Decide the expected
value before the assertion and assert unconditionally. To assert that something threw, assert on
the throwing call rather than inside a `catch`.

## Never Assert Inside a Loop (custom rule)

An assertion in a loop throws on the first failing case, so the cases after it are never checked
and the failure names one of them. Use a parameterised test with one case per row, or collect the
results and assert once.

```csharp
// BAD. TVRM0012. The first non-positive age hides every later one.
foreach (var item in items)
{
    item.Age.Should().BePositive();
}

// BAD. The same loop, spelled as ForEach.
items.ForEach(item => item.Age.Should().BePositive());

// GOOD. One case per row.
[Theory]
[InlineData(1)]
[InlineData(2)]
public void AgeIsPositive(int age) => age.Should().BePositive();

// GOOD. One assertion over the collection names every mismatch.
items.Should().AllSatisfy(item => item.Age.Should().BePositive());
```

`for`, `foreach`, `while`, `do` and a delegate passed to `ForEach` are all the same loop to the
rule, and so is a local function the loop calls. It reports once per loop, however many assertions
the loop repeats. An `AssertionScope` that encloses the whole loop is exempt, because it collects
every iteration's failure. One opened inside the loop body is not: it throws at the end of the
first failing iteration.

Two shapes are not case loops and are exempt: a fixed-count `for` with constant bounds whose body
never reads its counter, such as `for (var i = 0; i < 3; i++)` around a repeated action; and a
poll's deadline guard, an assertion whose subject reads the clock inside a `while` or `do` that
waits, such as `DateTime.UtcNow.Should().BeBefore(deadline)`.
A `foreach` over an inline table, however short, iterates cases: write the rows as `[InlineData]`.

## Audit Trail Pattern

A worked composite of the expressive-chain and type-check guidelines above.

For audit trail verification, combine `ContainSingle`, `BeOfType`, and `BeEquivalentTo`:

```csharp
_auditor.AuditTrailLogs.Should().ContainSingle()
    .Which.Should().BeOfType<MirthChannelAuditTrail>()
    .Which.Should().BeEquivalentTo(new
    {
        Action = AuditExtensions.ActionMirthChannelRetrieved,
        ChannelId = channelId,
        Succeeded = true
    });
```

## Quick Reference

| Scenario | Pattern |
|----------|---------|
| Multiple properties | `BeEquivalentTo(new { ... }, o => o.ExcludingMissingMembers())` |
| Collection contents | `BeEquivalentTo(new[] { new { ... }, ... })` |
| Collection count only | `HaveCount(n)` |
| Single item + type | `ContainSingle().Which.Should().BeOfType<T>().Which.Should().BeEquivalentTo(new { ... })` |
| Type check only | `BeOfType<T>()` |
| Nullable value | Construct expected value, use `Be()` — no `!` or `?.` |
| Multiple unrelated assertions | Wrap in `AssertionScope`, one `Should()` per value, no anonymous subject |
| Same check over many cases | `[Theory]` one case per row, or `AllSatisfy` on the collection, never a loop |
