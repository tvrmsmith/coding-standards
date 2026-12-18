import { describe, it } from 'node:test'

import tsParser from '@typescript-eslint/parser'
import { RuleTester } from 'eslint'

import {
  preferLinqAnyAll,
  preferLinqCount,
  preferLinqProjection,
  preferLinqSum,
  preferLinqToDictionary,
} from '../rules/prefer-linq.ts'

RuleTester.describe = describe
RuleTester.it = it

const ruleTester = new RuleTester({
  languageOptions: {
    parser: tsParser,
    ecmaVersion: 2022,
    sourceType: 'module',
  },
})

const inFunction = (body: string): string => `export function f(items: Item[]) {\n${body}\n}`

const silent = [
  {
    name: 'a body that awaits',
    code: inFunction('const xs = []\nfor (const item of items) xs.push(await load(item))\nreturn xs'),
  },
  {
    name: 'a body that awaits in a local',
    code: inFunction('const xs = []\nfor (const item of items) { const loaded = await load(item); xs.push(loaded) }\nreturn xs'),
  },
  {
    name: 'for await',
    code: inFunction('const xs = []\nfor await (const item of items) xs.push(item.id)\nreturn xs'),
  },
  {
    name: 'a generator body that yields',
    code: 'export function* f(items: Item[]) {\nconst xs = []\nfor (const item of items) xs.push(yield item)\nreturn xs\n}',
  },
  {
    name: 'another statement before the core',
    code: inFunction('const xs = []\nfor (const item of items) { console.log(item); xs.push(item.id) }\nreturn xs'),
  },
  {
    name: 'a break',
    code: inFunction('const xs = []\nfor (const item of items) { if (item.done) break; xs.push(item.id) }\nreturn xs'),
  },
  {
    name: 'a continue',
    code: inFunction('const xs = []\nfor (const item of items) { if (item.done) continue; xs.push(item.id) }\nreturn xs'),
  },
  {
    name: 'an if with an else',
    code: inFunction('const xs = []\nfor (const item of items) { if (item.ok) xs.push(item.id); else xs.push(0) }\nreturn xs'),
  },
  {
    name: 'a write to an outer variable inside the core',
    code: inFunction('let previous = 0\nconst xs = []\nfor (const item of items) xs.push(previous = item.id)\nreturn xs'),
  },
  {
    name: 'an increment of an outer variable inside the core',
    code: inFunction('let seen = 0\nconst xs = []\nfor (const item of items) xs.push(seen++)\nreturn xs'),
  },
  {
    name: 'a lazy fetch with an early return',
    code: `export async function first(ids: string[]) {
  for (const id of ids) {
    const found = await cache.get(id)
    if (found) return found
  }
  return null
}`,
  },
  { name: 'an array seeded with an element', code: inFunction('const xs = [1]\nfor (const item of items) xs.push(item.id)\nreturn xs') },
  { name: 'a set seeded from another collection', code: inFunction('const xs = new Set(given)\nfor (const item of items) xs.add(item.id)\nreturn xs') },
  { name: 'an array with holes', code: inFunction('const xs = new Array(5)\nfor (const item of items) xs.push(item.id)\nreturn xs') },
  { name: 'a total seeded above zero', code: inFunction('let total = 10\nfor (const item of items) total += item.id\nreturn total') },
  { name: 'a parameter as the accumulator', code: 'export function f(items: Item[], xs: number[]) {\nfor (const item of items) xs.push(item.id)\n}' },
  { name: 'a property as the accumulator', code: 'class A {\nitems: number[] = []\nfill(given: Item[]) {\nfor (const item of given) this.items.push(item.id)\n}\n}' },
  {
    name: 'an accumulator declared in an outer block',
    code: inFunction('const xs = []\nif (items.length) {\nfor (const item of items) xs.push(item.id)\n}\nreturn xs'),
  },
  {
    name: 'an accumulator touched between its declaration and the loop',
    code: inFunction('const xs = []\nxs.push(0)\nfor (const item of items) xs.push(item.id)\nreturn xs'),
  },
  { name: 'a loop over the accumulator itself', code: inFunction('const xs = []\nfor (const x of xs) xs.push(x)\nreturn xs') },
  {
    name: 'an accumulator read in a guard',
    code: inFunction('const xs = []\nfor (const item of items) { if (!xs.includes(item.id)) xs.push(item.id) }\nreturn xs'),
  },
  { name: 'an accumulator read in what is added', code: inFunction('const xs = []\nfor (const item of items) xs.push(xs.length + item.id)\nreturn xs') },
  { name: 'a var loop variable', code: inFunction('const xs = []\nfor (var item of items) xs.push(item.id)\nreturn xs') },
  { name: 'a bare loop target', code: inFunction('let item\nconst xs = []\nfor (item of items) xs.push(item.id)\nreturn xs') },
  { name: 'returns of the same boolean', code: inFunction('for (const item of items) { if (item.ok) return true }\nreturn true') },
  { name: 'a return of the element', code: inFunction('for (const item of items) { if (item.ok) return item }\nreturn null') },
  { name: 'an unguarded return', code: inFunction('for (const item of items) return true\nreturn false') },
  { name: 'a boolean return with nothing after the loop', code: inFunction('for (const item of items) { if (item.ok) return true }') },
  { name: 'an index loop', code: inFunction('const xs = []\nfor (let i = 0; i < items.length; i++) xs.push(items[i].id)\nreturn xs') },
  { name: 'a forEach call', code: inFunction('const xs = []\nitems.forEach((item) => xs.push(item.id))\nreturn xs') },
  { name: 'a push of two values', code: inFunction('const xs = []\nfor (const item of items) xs.push(item.id, 0)\nreturn xs') },
  { name: 'a subtraction', code: inFunction('let total = 0\nfor (const item of items) total -= item.id\nreturn total') },
  { name: 'an add on an array', code: inFunction('const xs = []\nfor (const item of items) xs.add(item.id)\nreturn xs') },
  { name: 'a set on a Set', code: inFunction('const xs = new Set()\nfor (const item of items) xs.set(item.id, item)\nreturn xs') },
  { name: 'an optional call on the accumulator', code: inFunction('const xs = []\nfor (const item of items) xs?.push(item.id)\nreturn xs') },
  { name: 'a loop that is not in a statement list', code: inFunction('const xs = []\nif (items) for (const item of items) xs.push(item.id)\nreturn xs') },
  { name: 'an accumulator declared after the loop is hoisted', code: inFunction('for (const item of items) xs.push(item.id)\nvar xs = []\nreturn xs') },
]

const projection = (name: string, suggestion: string) => ({ messageId: 'projection', data: { name, suggestion } })

ruleTester.run('prefer-linq-projection', preferLinqProjection, {
  valid: silent,
  invalid: [
    {
      name: 'a push of a local',
      code: inFunction('const ids = []\nfor (const item of items) { const id = item.id * 2; ids.push(id) }\nreturn ids'),
      errors: [projection('ids', 'map(...)')],
    },
    {
      name: 'a push of a mapped element',
      code: inFunction('const ids: number[] = []\nfor (const item of items) ids.push(item.id)\nreturn ids'),
      errors: [projection('ids', 'map(...)')],
    },
    {
      name: 'a guarded push of the element',
      code: inFunction('const ok = []\nfor (const item of items) { if (item.id > 0) ok.push(item) }\nreturn ok'),
      errors: [projection('ok', 'filter(...)')],
    },
    {
      name: 'a guarded push of a mapped element',
      code: inFunction('const ids = []\nfor (const item of items) { if (item.id > 0) { ids.push(item.id) } }\nreturn ids'),
      errors: [projection('ids', 'filter(...).map(...)')],
    },
    {
      name: 'an unguarded push of the element',
      code: inFunction('const copy = []\nfor (const item of items) copy.push(item)\nreturn copy'),
      errors: [projection('copy', 'Array.from(...)')],
    },
    {
      name: 'a spread push',
      code: inFunction('const all = []\nfor (const item of items) all.push(...item.children)\nreturn all'),
      errors: [projection('all', 'flatMap(...)')],
    },
    {
      name: 'a set filled with add',
      code: inFunction('const ids = new Set<number>()\nfor (const item of items) ids.add(item.id)\nreturn ids'),
      errors: [projection('ids', 'new Set(map(...))')],
    },
    {
      name: 'a set filled with the element',
      code: inFunction('const unique = new Set()\nfor (const item of items) unique.add(item)\nreturn unique'),
      errors: [projection('unique', 'new Set(...)')],
    },
    {
      name: 'an array started with new Array()',
      code: inFunction('const ids = new Array<number>()\nfor (const item of items) ids.push(item.id)\nreturn ids'),
      errors: [projection('ids', 'map(...)')],
    },
    {
      name: 'an array started with a type assertion',
      code: inFunction('const ids = [] as number[]\nfor (const item of items) ids.push(item.id)\nreturn ids'),
      errors: [projection('ids', 'map(...)')],
    },
    {
      name: 'a destructured loop variable',
      code: inFunction('const ids = []\nfor (const { id } of items) ids.push(id)\nreturn ids'),
      errors: [projection('ids', 'map(...)')],
    },
    {
      name: 'a loop at the top of a module',
      code: 'const ids = []\nfor (const item of items) ids.push(item.id)\nexport default ids',
      errors: [projection('ids', 'map(...)')],
    },
    {
      name: 'the span runs from the for keyword to the end of the core',
      code: inFunction('const ids = []\nfor (const item of items) {\n  const id = item.id\n  ids.push(id)\n}\nreturn ids'),
      errors: [{ ...projection('ids', 'map(...)'), line: 3, column: 1, endLine: 5, endColumn: 15 }],
    },
  ],
})

ruleTester.run('prefer-linq-sum', preferLinqSum, {
  valid: silent,
  invalid: [
    {
      name: 'a total',
      code: inFunction('let total = 0\nfor (const item of items) total += item.id\nreturn total'),
      errors: [{ messageId: 'sum', data: { name: 'total', suggestion: 'reduce(...)' } }],
    },
    {
      name: 'a guarded total',
      code: inFunction('let total = 0\nfor (const item of items) { if (item.id > 0) total += item.id }\nreturn total'),
      errors: [{ messageId: 'sum', data: { name: 'total', suggestion: 'filter(...).reduce(...)' } }],
    },
  ],
})

ruleTester.run('prefer-linq-count', preferLinqCount, {
  valid: silent,
  invalid: [
    {
      name: 'a postfix increment',
      code: inFunction('let n = 0\nfor (const item of items) n++\nreturn n'),
      errors: [{ messageId: 'count', data: { name: 'n', suggestion: 'length' } }],
    },
    {
      name: 'a prefix increment',
      code: inFunction('let n = 0\nfor (const item of items) ++n\nreturn n'),
      errors: [{ messageId: 'count', data: { name: 'n', suggestion: 'length' } }],
    },
    {
      name: 'an addition of one',
      code: inFunction('let n = 0\nfor (const item of items) n += 1\nreturn n'),
      errors: [{ messageId: 'count', data: { name: 'n', suggestion: 'length' } }],
    },
    {
      name: 'a guarded increment',
      code: inFunction('let active = 0\nfor (const item of items) { if (item.id > 0) active++ }\nreturn active'),
      errors: [{ messageId: 'count', data: { name: 'active', suggestion: 'filter(...).length' } }],
    },
  ],
})

ruleTester.run('prefer-linq-any-all', preferLinqAnyAll, {
  valid: silent,
  invalid: [
    {
      name: 'true inside, false after',
      code: inFunction('for (const item of items) {\n  if (item.id > 0) return true\n}\nreturn false'),
      errors: [
        {
          messageId: 'anyAll',
          data: { subject: 'any element matches', suggestion: 'some(...)' },
          line: 2,
          column: 1,
          endLine: 5,
          endColumn: 13,
        },
      ],
    },
    {
      name: 'false inside, true after, with a local',
      code: inFunction('for (const item of items) { const id = item.id; if (id <= 0) return false }\nreturn true'),
      errors: [{ messageId: 'anyAll', data: { subject: 'every element matches', suggestion: 'every(...)' } }],
    },
  ],
})

ruleTester.run('prefer-linq-to-dictionary', preferLinqToDictionary, {
  valid: silent,
  invalid: [
    {
      name: 'a map filled with set',
      code: inFunction('const byId = new Map<number, Item>()\nfor (const item of items) byId.set(item.id, item)\nreturn byId'),
      errors: [{ messageId: 'toDictionary', data: { name: 'byId', suggestion: 'new Map(map(...))' } }],
    },
    {
      name: 'a guarded map',
      code: inFunction('const byId = new Map()\nfor (const item of items) { if (item.id > 0) byId.set(item.id, item) }\nreturn byId'),
      errors: [{ messageId: 'toDictionary', data: { name: 'byId', suggestion: 'new Map(filter(...).map(...))' } }],
    },
  ],
})
