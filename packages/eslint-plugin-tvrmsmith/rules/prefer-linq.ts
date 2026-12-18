import type { Rule, Scope, SourceCode } from 'eslint'
import type {
  BlockStatement,
  SimpleCallExpression,
  Expression,
  ExpressionStatement,
  ForOfStatement,
  Identifier,
  Node,
  Program,
  ReturnStatement,
  SourceLocation,
  StaticBlock,
  Statement,
  VariableDeclaration,
} from 'estree'

/**
 * The `prefer-linq-*` rules: a `for...of` in production code whose only job is to build an array,
 * a set, a total, a count, a `Map` or a yes-or-no answer, which one array call says as an
 * expression. Their C# half is the `PreferLinqAnalyzer` Roslyn analyzer (TVRM0014 to TVRM0018),
 * and the names are its names. Go has no half; `go/README.md` records why.
 *
 * One rule per shape, so a shape that misfires can be measured and waived on its own. Every shape
 * needs the same three things.
 *
 * - The loop is a plain `for...of`, not `for await`, declaring its variable with `const` or `let`,
 *   in a statement list.
 * - Its body is plain `const` and `let` locals, then one statement, optionally under an `if` with
 *   no `else`. The locals become a callback body, the `if` becomes a `filter`, and the one
 *   statement says which call collects the result. A body that awaits or yields outside a nested
 *   function is not reported, nor is one that writes anything but the accumulator.
 * - The accumulator is declared earlier in the same statement list and starts empty: `[]`,
 *   `new Array()`, `new Set()`, `new Map()` or the number `0`. Nothing names it between its
 *   declaration and the loop's body, and the body names it once, in the one statement.
 *
 * The iterable's type is not checked: every iterable has a rewrite, an array directly and any other
 * through `Array.from` first. Calls are taken as pure, as in C#. Which files count as production is
 * the preset's call, not the rule's.
 */

type Loop = ForOfStatement & Rule.NodeParentExtension
type Core = ExpressionStatement | ReturnStatement
type Body = { hasLocals: boolean; guard: Expression | null; core: Core }
type Kind = 'array' | 'set' | 'map' | 'number'
type Finding = { shape: string; end?: Node; data: Record<string, string> }
type Ranged = { range?: [number, number] }

const DOCS_URL =
  'https://github.com/tvrmsmith/coding-standards/blob/main/packages/eslint-plugin-tvrmsmith/docs/rules/prefer-linq.md'

const STATEMENT_LISTS = new Set(['BlockStatement', 'Program', 'StaticBlock'])

const FUNCTIONS = new Set(['FunctionExpression', 'ArrowFunctionExpression', 'FunctionDeclaration'])

const isPlainLocal = (statement: Statement): boolean =>
  statement.type === 'VariableDeclaration' && (statement.kind === 'const' || statement.kind === 'let')

const isCore = (statement: Statement, guarded: boolean): statement is Core =>
  statement.type === 'ExpressionStatement' || (guarded && statement.type === 'ReturnStatement')

const isNode = (value: unknown): value is Node =>
  typeof value === 'object' && value !== null && typeof (value as { type?: unknown }).type === 'string'

const statementsOf = (loop: Loop): Node[] => (loop.parent as BlockStatement | Program | StaticBlock).body

/** Leading plain locals and the statement after them, or `null` when anything else leads. */
function splitLocals(statement: Statement): { hasLocals: boolean; last: Statement } | null {
  const statements = statement.type === 'BlockStatement' ? statement.body : [statement]
  const leading = statements.slice(0, -1)
  return statements.length > 0 && leading.every(isPlainLocal)
    ? { hasLocals: leading.length > 0, last: statements.at(-1)! }
    : null
}

/** Every node under `node`, not descending into a node `enter` refuses. */
function* descendants(
  node: Node,
  visitorKeys: SourceCode.VisitorKeys,
  enter: (node: Node) => boolean = () => true,
): Generator<Node> {
  for (const key of visitorKeys[node.type] ?? []) {
    for (const child of [(node as unknown as Record<string, unknown>)[key]].flat()) {
      if (isNode(child)) {
        yield child
        if (enter(child)) yield* descendants(child, visitorKeys, enter)
      }
    }
  }
}

function awaitsOrWritesOutsideCore(
  body: Statement,
  coreExpression: Expression | null,
  visitorKeys: SourceCode.VisitorKeys,
): boolean {
  const suspends = [...descendants(body, visitorKeys, (node) => !FUNCTIONS.has(node.type))].some(
    (node) => node.type === 'AwaitExpression' || node.type === 'YieldExpression',
  )
  const writes = [...descendants(body, visitorKeys)].some(
    (node) =>
      node !== coreExpression && (node.type === 'AssignmentExpression' || node.type === 'UpdateExpression'),
  )
  return suspends || writes
}

/**
 * The loop body as `{ hasLocals, guard, core }`, where `core` is an expression statement or, under
 * a guard only, a `return`; `null` when the body is anything else.
 */
function parseBody(body: Statement, visitorKeys: SourceCode.VisitorKeys): Body | null {
  const split = splitLocals(body)
  if (!split) return null

  const { last } = split
  let parsed: Body | null = null
  if (last.type === 'IfStatement' && !last.alternate) {
    const inner = splitLocals(last.consequent)
    if (inner && isCore(inner.last, true)) {
      parsed = { hasLocals: split.hasLocals || inner.hasLocals, guard: last.test, core: inner.last }
    }
  } else if (isCore(last, false)) {
    parsed = { hasLocals: split.hasLocals, guard: null, core: last }
  }

  const coreExpression = parsed?.core.type === 'ExpressionStatement' ? parsed.core.expression : null
  return parsed && !awaitsOrWritesOutsideCore(body, coreExpression, visitorKeys) ? parsed : null
}

const unwrapTypeAssertion = (node: Node | null | undefined): Node | null | undefined =>
  node && ((node.type as string) === 'TSAsExpression' || (node.type as string) === 'TSSatisfiesExpression')
    ? unwrapTypeAssertion((node as unknown as { expression: Node }).expression)
    : node

const isEmptyConstruction = (node: Node | null | undefined, className: string): boolean =>
  node?.type === 'NewExpression' &&
  node.callee.type === 'Identifier' &&
  node.callee.name === className &&
  node.arguments.length === 0

/** What an initialiser starts empty as: `array`, `set`, `map` or `number`, or `null`. */
function emptyKind(initialiser: Node | null | undefined): Kind | null {
  const node = unwrapTypeAssertion(initialiser)
  if ((node?.type === 'ArrayExpression' && node.elements.length === 0) || isEmptyConstruction(node, 'Array')) {
    return 'array'
  }
  if (isEmptyConstruction(node, 'Set')) return 'set'
  if (isEmptyConstruction(node, 'Map')) return 'map'
  if (node?.type === 'Literal' && node.value === 0) return 'number'
  return null
}

function variableOf(identifier: Identifier, sourceCode: SourceCode): Scope.Variable | null {
  for (let scope: Scope.Scope | null = sourceCode.getScope(identifier); scope; scope = scope.upper) {
    const variable = scope.set.get(identifier.name)
    if (variable) return variable
  }
  return null
}

const within = (node: Ranged, outer: Ranged): boolean =>
  node.range![0] >= outer.range![0] && node.range![1] <= outer.range![1]

/**
 * The kind `identifier`'s variable starts empty as, when it is an accumulator for `loop`: declared
 * alone earlier in the loop's statement list, named nowhere from there to the loop's body, and
 * named in the body only by `identifier` itself.
 */
function accumulatorKind(identifier: Identifier, loop: Loop, sourceCode: SourceCode): Kind | null {
  const variable = variableOf(identifier, sourceCode)
  if (variable?.defs.length !== 1) return null

  const [def] = variable.defs
  const statements = statementsOf(loop)
  if (
    def.type !== 'Variable' ||
    def.node.id.type !== 'Identifier' ||
    (def.parent as VariableDeclaration & Rule.NodeParentExtension).parent !== loop.parent ||
    statements.indexOf(def.parent) >= statements.indexOf(loop)
  ) {
    return null
  }

  const named = variable.references.map((reference) => reference.identifier)
  const beforeBody: Ranged = { range: [def.parent.range![1], loop.body.range![0]] }
  const inBody = named.filter((name) => within(name, loop.body))
  const untouched = !named.some((name) => within(name, beforeBody))
  return untouched && inBody.length === 1 && inBody[0] === identifier ? emptyKind(def.node.init) : null
}

const chain = (...steps: Array<string | null>): string => steps.filter(Boolean).join('.')

/** `map(...)`, or nothing when the loop adds its own element unchanged. */
function mapping(body: Body, loop: Loop, added: Node): string | null {
  const [declarator] = (loop.left as VariableDeclaration).declarations
  const addsElement =
    !body.hasLocals &&
    added.type === 'Identifier' &&
    declarator.id.type === 'Identifier' &&
    declarator.id.name === added.name
  return addsElement ? null : 'map(...)'
}

/** The shape a call on an accumulator fills, or `null`. */
function filled(
  call: SimpleCallExpression,
  loop: Loop,
  body: Body,
  filter: string | null,
  sourceCode: SourceCode,
): Finding | null {
  const { callee } = call
  if (
    call.optional ||
    callee.type !== 'MemberExpression' ||
    callee.computed ||
    callee.optional ||
    callee.object.type !== 'Identifier' ||
    callee.property.type !== 'Identifier'
  ) {
    return null
  }

  const receiver = callee.object
  const kind = accumulatorKind(receiver, loop, sourceCode)
  const method = callee.property.name
  const args = call.arguments
  const spreads = args.some((arg) => arg.type === 'SpreadElement')
  const name = receiver.name

  if (kind === 'array' && method === 'push' && args.length === 1) {
    const step = spreads ? 'flatMap(...)' : mapping(body, loop, args[0])
    return { shape: 'projection', data: { name, suggestion: chain(filter, step) || 'Array.from(...)' } }
  }
  if (kind === 'set' && method === 'add' && args.length === 1 && !spreads) {
    const suggestion = `new Set(${chain(filter, mapping(body, loop, args[0])) || '...'})`
    return { shape: 'projection', data: { name, suggestion } }
  }
  if (kind === 'map' && method === 'set' && args.length === 2 && !spreads) {
    return { shape: 'toDictionary', data: { name, suggestion: `new Map(${chain(filter, 'map(...)')})` } }
  }
  return null
}

function counted(counter: Identifier, loop: Loop, body: Body, sourceCode: SourceCode): Finding | null {
  return accumulatorKind(counter, loop, sourceCode) === 'number'
    ? { shape: 'count', data: { name: counter.name, suggestion: body.guard ? 'filter(...).length' : 'length' } }
    : null
}

function accumulation(loop: Loop, body: Body, sourceCode: SourceCode): Finding | null {
  const expression = (body.core as ExpressionStatement).expression
  const filter = body.guard ? 'filter(...)' : null

  if (expression.type === 'CallExpression') return filled(expression, loop, body, filter, sourceCode)

  if (expression.type === 'AssignmentExpression' && expression.operator === '+=' && expression.left.type === 'Identifier') {
    if (expression.right.type === 'Literal' && expression.right.value === 1) {
      return counted(expression.left, loop, body, sourceCode)
    }
    return accumulatorKind(expression.left, loop, sourceCode) === 'number'
      ? { shape: 'sum', data: { name: expression.left.name, suggestion: chain(filter, 'reduce(...)') } }
      : null
  }

  if (expression.type === 'UpdateExpression' && expression.operator === '++' && expression.argument.type === 'Identifier') {
    return counted(expression.argument, loop, body, sourceCode)
  }

  return null
}

const returnedBool = (statement: Node | undefined): boolean | null =>
  statement?.type === 'ReturnStatement' &&
  statement.argument?.type === 'Literal' &&
  typeof statement.argument.value === 'boolean'
    ? statement.argument.value
    : null

function anyOrAll(loop: Loop, body: Body): Finding | null {
  const statements = statementsOf(loop)
  const after = statements[statements.indexOf(loop) + 1]
  const inside = returnedBool(body.core)
  const outside = returnedBool(after)
  if (inside === null || outside === null || inside === outside) return null

  return {
    shape: 'anyAll',
    data: {
      subject: inside ? 'any element matches' : 'every element matches',
      suggestion: inside ? 'some(...)' : 'every(...)',
    },
    end: after,
  }
}

/** The shape `loop` has and the data its message needs, or `null` when it has none. */
function analyze(
  loop: Loop,
  sourceCode: SourceCode,
): { shape: string; data: Record<string, string>; loc: SourceLocation } | null {
  if (
    loop.await ||
    loop.left.type !== 'VariableDeclaration' ||
    !(loop.left.kind === 'const' || loop.left.kind === 'let') ||
    !STATEMENT_LISTS.has(loop.parent.type)
  ) {
    return null
  }

  const body = parseBody(loop.body, sourceCode.visitorKeys)
  if (!body) return null

  const finding = body.core.type === 'ReturnStatement' ? anyOrAll(loop, body) : accumulation(loop, body, sourceCode)
  if (!finding) return null

  const { shape, end = body.core, data } = finding
  return { shape, data, loc: { start: sourceCode.getFirstToken(loop)!.loc.start, end: end.loc!.end } }
}

function preferLinq(shape: string, description: string, message: string): Rule.RuleModule {
  return {
    meta: {
      type: 'suggestion',
      docs: { description, url: DOCS_URL },
      schema: [],
      messages: { [shape]: message },
    },
    create(context) {
      return {
        ForOfStatement(loop) {
          const finding = analyze(loop, context.sourceCode)
          if (finding?.shape === shape) {
            context.report({ messageId: shape, data: finding.data, loc: finding.loc })
          }
        },
      }
    },
  }
}


/** TVRM0014 `prefer-linq-projection`. */
export const preferLinqProjection = preferLinq(
  'projection',
  'Build an array or set with a projection, not a loop that adds to it',
  "This loop only fills '{{name}}'; build it with {{suggestion}}",
)

/** TVRM0015 `prefer-linq-sum`. */
export const preferLinqSum = preferLinq(
  'sum',
  'Compute a total with reduce, not a loop that adds to it',
  "This loop only adds to '{{name}}'; compute it with {{suggestion}}",
)

/** TVRM0016 `prefer-linq-count`. */
export const preferLinqCount = preferLinq(
  'count',
  'Count with filter and length, not a loop that increments a counter',
  "This loop only increments '{{name}}'; compute it with {{suggestion}}",
)

/** TVRM0017 `prefer-linq-any-all`. */
export const preferLinqAnyAll = preferLinq(
  'anyAll',
  'Test elements with some or every, not a loop that returns a boolean',
  'This loop only answers whether {{subject}}; return {{suggestion}} instead',
)

/** TVRM0018 `prefer-linq-to-dictionary`. */
export const preferLinqToDictionary = preferLinq(
  'toDictionary',
  'Build a Map with new Map, not a loop that sets its entries',
  "This loop only fills '{{name}}'; build it with {{suggestion}}",
)
