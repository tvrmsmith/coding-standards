/**
 * File patterns the preset's slices are scoped to.
 *
 * The preset is runner-agnostic on purpose: vitest and jest are both in scope, often several
 * majors of vitest side by side in one repo. These globs match the file-naming conventions both
 * runners use, so nothing here depends on which runner is installed.
 */

const SCRIPT_EXTENSIONS = 'js,jsx,ts,tsx,mjs,cjs,mts,cts'

/** Test files. Both `*.test.*` / `*.spec.*` and `__tests__/` layouts. */
export const testFiles = [
  `**/*.{test,spec}.{${SCRIPT_EXTENSIONS}}`,
  `**/__tests__/**/*.{${SCRIPT_EXTENSIONS}}`,
]

/**
 * End-to-end specs, by path: `e2e/` directories and `*.e2e.*` names. They drive a real browser
 * through Playwright or WebdriverIO, so jest-dom's matchers do not apply to them. Testing Library
 * needs no path: it reports only in files that import it.
 */
export const e2eFiles = ['**/e2e/**', '**/*.e2e.*']

/** Every linted script file — production source and tests alike. */
export const sourceFiles = [`**/*.{${SCRIPT_EXTENSIONS}}`]
