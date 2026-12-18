import type { ESLint } from 'eslint'

import combineAssertionsOnSameObject from './rules/combine-assertions-on-same-object.ts'
import noQuantifierAssertion from './rules/no-quantifier-assertion.ts'
import commentBlockLength from './rules/comment-block-length.ts'
import noComments from './rules/no-comments.ts'
import {
  preferLinqAnyAll,
  preferLinqCount,
  preferLinqProjection,
  preferLinqSum,
  preferLinqToDictionary,
} from './rules/prefer-linq.ts'

/**
 * The custom half of the tvrmsmith lint layer: the guidelines with no off-the-shelf rule
 * in either language. Everything that *does* have one lives in `eslint-config-tvrmsmith`.
 *
 * Nine rules. `combine-assertions-on-same-object` is guideline A1, the one guideline with no
 * off-the-shelf rule in either language. `no-quantifier-assertion` is the A2 residue: the
 * shape left over after the off-the-shelf A2 layer, measured rather than guessed at
 * (`eslint-config-tvrmsmith/measure-a2-residue.ts`). `comment-block-length` is the Comments
 * guideline, which neither ecosystem covers: every off-the-shelf length rule measures a
 * physical line rather than a comment. `no-comments` is the same guideline's stricter half: code
 * documents itself, so every comment but a doc comment, a tool directive or a generated file's is
 * reported. Core ESLint covers only slices of that: `no-inline-comments` reaches trailing
 * comments and `no-warning-comments` reaches TODO markers.
 *
 * The other five are the `prefer-linq-*` family, the TypeScript half of Roslyn's TVRM0014 to
 * TVRM0018: a `for...of` in production code whose only job is to fill an array, a set or a `Map`,
 * add up a total, count, or return a yes-or-no answer, which `map`, `filter`, `reduce`, `some`,
 * `every` or `new Map(...)` says in one expression. One rule per shape, so each can be waived on
 * its own; they share one analysis in `rules/prefer-linq.ts`.
 *
 * The other two custom rules from the enforcement mapping — `no-suppression-before-assertion`
 * and `no-assertion-escape-cast` — are C#-only; their TypeScript halves are covered off the
 * shelf (see `eslint-config-tvrmsmith/base`) or do not exist as a TypeScript shape at all.
 *
 * Flat-config only. A consumer registers it themselves, or gets it through the preset:
 *
 * ```js
 * import tvrmsmith from 'eslint-config-tvrmsmith'
 * export default [...packageOwnConfig, ...tvrmsmith]
 * ```
 */
const plugin: ESLint.Plugin = {
  meta: { name: 'eslint-plugin-tvrmsmith', version: '0.1.0' },
  rules: {
    'combine-assertions-on-same-object': combineAssertionsOnSameObject,
    'no-quantifier-assertion': noQuantifierAssertion,
    'comment-block-length': commentBlockLength,
    'no-comments': noComments,
    'prefer-linq-projection': preferLinqProjection,
    'prefer-linq-sum': preferLinqSum,
    'prefer-linq-count': preferLinqCount,
    'prefer-linq-any-all': preferLinqAnyAll,
    'prefer-linq-to-dictionary': preferLinqToDictionary,
  },
}

export default plugin
export const rules = plugin.rules
