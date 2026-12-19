#!/usr/bin/env bash
#
# Stands in for a package's ESLint in ts.sh when TVRMSMITH_TS_LINTER=bun. It takes the same
# arguments ts.sh hands ESLint, runs `bun lint` over them, and answers the same way: the JSON report
# on stdout, 0 or 1 when it linted, anything else when it could not. So ts.sh keeps its one
# invocation and its one reading of the result, whichever linter ran.
#
# Bun 1.5's linter reads the same flat config, the harness layer included, and on the untyped
# preset it reports exactly what ESLint does at 4 to 5 times the speed. It does not on the typed
# layer: 28 sonarjs rules report nothing and 4 jest rules refuse to run. So this is for untyped
# packages only, and anything it cannot vouch for goes to the package's own ESLint instead:
#
#   - no bun on PATH, or one older than 1.5, which has no `bun lint`
#   - a package that lints with type information, which the layer refuses to load for
#     (TVRMSMITH_ESLINT_UNTYPED_ONLY, read in eslint-layer.ts)
#
# ESLint is the fallback rather than a failure, because ESLint is the reference both are measured
# against: falling back costs time, never a finding.
#
# Called as: bun-lint.sh <the arguments ts.sh gives ESLint>
# Reads: TVRMSMITH_BUN_LINT_ESLINT, the package's own ESLint; TVRMSMITH_BUN, the bun to run.

eslint=${TVRMSMITH_BUN_LINT_ESLINT:?bun-lint.sh needs TVRMSMITH_BUN_LINT_ESLINT, the ESLint to fall back to}
bun=${TVRMSMITH_BUN:-bun}

# The message eslint-layer.ts throws for a package that lints with types. Matched as a fixed
# string, so it changes in both places or the fallback stops working, which the tests pin.
refused='[tvrmsmith] untyped-only run refused:'

# 1.5 is the first release with `bun lint`. `bun --version` prints the bare number, 1.5.0, or a
# prerelease like 1.5.0-canary.3; only the first two parts matter here.
version=$("$bun" --version 2>/dev/null) || version=
major=${version%%.*}
minor=${version#*.}
minor=${minor%%.*}
case "$major.$minor" in
  [0-9]*.[0-9]*) ;;
  *) major=0 minor=0 ;;
esac
if [ "$major" -lt 1 ] || { [ "$major" -eq 1 ] && [ "$minor" -lt 5 ]; }; then
  echo "lint-changed: TVRMSMITH_TS_LINTER=bun needs bun 1.5 or later (found: ${version:-none}); linting with ESLint" >&2
  exec "$eslint" "$@"
fi

# --stats is ESLint 9's per-rule timing, which bun has no equivalent of. Dropping it costs only
# the per-rule breakdown; the report is the same document either way.
args=()
for arg in "$@"; do
  [ "$arg" = --stats ] && continue
  args+=("$arg")
done

# stderr is held until the outcome is known, because the refusal is read from it and must not
# reach the reader as an error when it is the expected cue. Everything else is replayed, minus
# bun's one-line summary, which ESLint never prints on success.
err=$(mktemp "${TMPDIR:-/tmp}/tvrmsmith-bun-lint.XXXXXX") || exec "$eslint" "$@"
trap 'rm -f "$err"' EXIT

# --no-script so a package's own `lint` script never runs in place of the linter. --no-type-aware
# so nothing typed runs half-configured, should a config reach bun without going through the layer.
TVRMSMITH_ESLINT_UNTYPED_ONLY=1 "$bun" lint --no-script --no-type-aware "${args[@]}" 2>"$err"
status=$?

if [ "$status" -ge 2 ] && grep -qF -- "$refused" "$err"; then
  [ "${TVRMSMITH_ESLINT_DEBUG:-}" = 1 ] && echo "[tvrmsmith] $PWD lints with types; ESLint runs it, not bun" >&2
  rm -f "$err"
  trap - EXIT
  exec "$eslint" "$@"
fi

grep -vE '^(Linted [0-9]+ files? \[|✓ No problems in [0-9]+ files? \[)' "$err" >&2
exit "$status"
