# eslint-plugin-tvrmsmith

The custom half of the tvrmsmith lint layer: the guidelines, and the parts of a guideline,
with **no off-the-shelf rule**. Everything that does have one lives in
[`eslint-config-tvrmsmith`](../eslint-config-tvrmsmith).

Flat config only.

## TypeScript with no build

The package ships its TypeScript sources as they are, with no build step and no emitted
JavaScript. Node 22.18 or later runs them through its own type stripping. That works because
consumers reach the package through pnpm `link:` symlinks, which Node resolves to the real path
outside `node_modules`: Node refuses to strip types from a file inside `node_modules`. If the
package is ever published or copied into `node_modules`, it needs a build first.

## Rules

| Rule | Guideline | Fixable |
|---|---|---|
| [`combine-assertions-on-same-object`](docs/rules/combine-assertions-on-same-object.md) | A1 — *Combine Assertions on the Same Object* (`test-best-practices`) | no, on purpose |
| [`no-quantifier-assertion`](docs/rules/no-quantifier-assertion.md) | A2 — *Assertions Should Communicate Meaning* (`test-best-practices`) | no, on purpose |
| [`comment-block-length`](docs/rules/comment-block-length.md) | *Comments* (`coding-standards`) | no, on purpose |
| [`no-comments`](docs/rules/no-comments.md) | *Comments* (`coding-standards`) | no, on purpose |

A1 has no off-the-shelf rule at all. A2 mostly does, and `no-quantifier-assertion` covers
what those rules leave behind: `expect(xs.every(p)).toBe(true)`, where the collection is
gone before the matcher runs. Which residue shape earned a rule was decided by measuring a
target repo, not by intuition. See `measure-a2-residue.ts` in the config package, and the
rule doc's provenance section.

The *Comments* guideline has no off-the-shelf rule in either ecosystem: every length rule on
offer caps a physical line, so it flags long code and misses a long comment made of short
lines. `comment-block-length` measures the comment instead, and exempts doc comments.
`no-comments` is the same guideline read strictly: every comment is reported except a doc
comment on a declaration, a suppression or directive a tool reads, and one in a generated file.

The enforcement mapping names three custom assertion rules, but the other two are C#-only:

- `no-suppression-before-assertion` — TypeScript needs no rule authoring;
  `@typescript-eslint/no-non-null-assertion` plus a `no-restricted-syntax` selector for
  `?.` inside `expect(...)` covers it, both in `eslint-config-tvrmsmith/base`.
- `no-assertion-escape-cast` — bans `((object)x).Should()`. No TypeScript shape.

Both live in `Tvrmsmith.Analyzers`.

## Usage

Through the preset, which registers the plugin and sets the severity:

```js
import tvrmsmith from 'eslint-config-tvrmsmith'
export default [...packageOwnConfig, ...tvrmsmith]
```

Or directly:

```js
import tvrmsmith from 'eslint-plugin-tvrmsmith'

export default [
  {
    files: ['**/*.{test,spec}.{js,jsx,ts,tsx}'],
    plugins: { tvrmsmith },
    rules: {
      'tvrmsmith/combine-assertions-on-same-object': 'warn',
      'tvrmsmith/no-quantifier-assertion': 'warn',
    },
  },
  {
    files: ['**/*.{js,jsx,ts,tsx}'],
    plugins: { tvrmsmith },
    rules: {
      'tvrmsmith/comment-block-length': ['warn', { max: 10 }],
      'tvrmsmith/no-comments': 'warn',
    },
  },
]
```

## Test

```bash
pnpm test
```

`RuleTester`, one case per shape. The **valid** cases carry the weight: they are the
specification of where the rule deliberately stays quiet, and a false-positive-heavy rule
gets the whole preset disabled.
