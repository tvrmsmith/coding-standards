# `tvrmsmith/prefer-linq-*`

Build an array, a set, a total, a count, a `Map` or a yes-or-no answer with one array call, not a
`for...of` that accumulates.

**Guideline:** `prefer-linq`. The C# half is the `PreferLinqAnalyzer` Roslyn analyzer, `TVRM0014`
to `TVRM0018`, described in [`dotnet/README.md`](../../../../dotnet/README.md#tvrm0014-to-tvrm0018-prefer-linq).
The rules keep its names, its conditions and its messages, with JavaScript calls in the
suggestion. Go has no half; [`go/README.md`](../../../../go/README.md) records why.

Severity in the preset: **warn**, like every custom rule here, on production files only. The preset
scopes them: test files and e2e specs are ignored by path, the counterpart of Roslyn skipping test
projects. The pre-commit lint blocks on any warning touching a changed line (ADR 0010).

## Why

A loop that starts an empty array, computes a few locals and pushes says how rather than what, and
invites the next edit to mix a lookup, an early exit or a side effect into the same body. The
rewrite is one call, with any per-element mapping longer than one expression in a named function.
A `for...of` whose job is a side effect per element, such as sending, writing or logging, is not
reported.

One rule per shape, so a shape that misfires can be measured and waived on its own:

| Rule | C# | Loop | Rewrite |
|---|---|---|---|
| `prefer-linq-projection` | `TVRM0014` | `const xs = []; for (...) xs.push(f(x))`, and `new Set()` with `add` | `map(...)`, `filter(...)`, `flatMap(...)` for a spread push, `new Set(...)` |
| `prefer-linq-sum` | `TVRM0015` | `let total = 0; for (...) total += f(x)` | `reduce(...)` |
| `prefer-linq-count` | `TVRM0016` | `let n = 0; for (...) if (p(x)) n++` | `filter(...).length`, or `length` |
| `prefer-linq-any-all` | `TVRM0017` | `for (...) if (p(x)) return true; return false`, and the mirror image | `some(...)` or `every(...)` |
| `prefer-linq-to-dictionary` | `TVRM0018` | `const m = new Map(); for (...) m.set(k(x), v(x))` | `new Map(map(...))` |

👎 Examples of **incorrect** code:

```ts
const ids: number[] = []
for (const item of items) {
  if (item.active) ids.push(item.id)
}

let total = 0
for (const line of lines) total += line.price

for (const user of users) {
  if (user.admin) return true
}
return false
```

👍 Examples of **correct** code:

```ts
const ids = items.filter((item) => item.active).map((item) => item.id)

const total = lines.reduce((sum, line) => sum + line.price, 0)

return users.some((user) => user.admin)
```

```ts
for (const order of orders) {
  await send(order)
}
```

## What is reported

Every shape needs the same three things.

- **The loop.** A plain `for...of`, not `for await`, that declares its variable with `const` or
  `let`, and that sits directly in a block, a static block or the module body. A `var` loop
  variable is visible after the loop and a bare target such as `for (x of xs)` writes outside the
  body, so neither is reported. The loop variable may be destructured.
- **The body.** Plain `const` and `let` locals, then one statement, optionally under an `if` with
  no `else`. The locals become a callback body, the `if` becomes a `filter`, and the one statement
  says which call collects the result. Any other statement, an `else`, a `break` or a `continue` is
  not reported. Nor is a body that awaits or yields outside a nested function, or one that assigns
  or increments anything other than in the one statement.
- **The accumulator.** A variable declared earlier in the same block that starts empty: `[]` or
  `new Array()` for `push`, `new Set()` for `add`, `new Map()` for `set`, and the number `0` for
  `+=` and `++`. Type arguments, a type annotation and an `as` or `satisfies` on the initialiser
  are allowed. Nothing names it between its declaration and the loop's body, and the body names
  it once, in the one statement. `prefer-linq-any-all` has no accumulator: its loop returns a
  boolean from an `if`, and the statement right after the loop returns the other.

Calls are taken as pure, as in C#: a call with a side effect in the body still reports.

### Why a body that awaits is not reported

Its rewrite is an array of promises, and the fix is to hoist the I/O out of the per-element
mapping, which is a design choice the rule cannot make.

## Where it differs from C#

- **No type checks.** C# needs the loop to iterate an `IEnumerable<T>`, because that is what LINQ
  extends, and needs what is added to be the collection's element type. Every JavaScript iterable
  has a rewrite, an array directly and any other through `Array.from` or a spread first, so the
  rules read syntax only and run without type information. The suggestion names array methods; on
  a `Set`, a `Map` or a generator, go through `Array.from(...)` first.
- **`Map.set` is reported.** C# reports a dictionary filled by `Add` and not by the indexer,
  because the indexer keeps the last value for a duplicate key and `ToDictionary` throws. Both
  `Map.set` and `new Map(entries)` keep the last value, so the rewrite does not change behaviour.
- **`new Array(n)` is not empty.** It holds `n` holes, so it is not an accumulator. `new Set()` and
  `new Map()` take only initial contents, so they count only with no arguments.
- **One span.** C# reports the `foreach` keyword with the one statement as an additional location.
  ESLint has one span per report, so it runs from the `for` keyword to the end of the one statement,
  or of the `return` after the loop for `prefer-linq-any-all`. Writing the loop or editing its body
  touches it; an edit elsewhere in the function does not.

## Options

None.

## Autofix

None, on purpose, as in C#: the right rewrite, and where a longer mapping goes, is a judgement call.
