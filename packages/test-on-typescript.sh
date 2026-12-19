#!/usr/bin/env bash
# Runs the preset's suite with every `typescript` in the install pinned to each version given, the
# way a consumer on that version would have it. The repository itself checks types with `bun check`
# (TypeScript 7.1) and keeps TypeScript 6.0 only because typescript-eslint needs it, so this is
# what shows the published packages still lint for consumers on older versions.
#
#   packages/test-on-typescript.sh 5.0.4 5.9.3 6.0.3
#
# Each version gets a fresh copy of the working tree, so nothing here touches the checkout.
#
# The override matters. Under pnpm, eslint-plugin-sonarjs keeps its own `typescript` when the
# consumer's differs, and its type-aware rules then go silent against a program another
# TypeScript built. Pinning only the devDependency would test that mismatch, not the version.
set -euo pipefail

[ "$#" -gt 0 ] || { echo "usage: $0 <typescript-version>..." >&2; exit 2; }

repo=$(cd "$(dirname "$0")/.." && pwd)
failed=""
work=""
trap 'rm -rf "$work"' EXIT

for version in "$@"; do
  work=$(mktemp -d)
  tar -C "$repo" --exclude=node_modules -cf - \
    packages/eslint-plugin-tvrmsmith packages/eslint-config-tvrmsmith tsconfig.base.json \
    | tar -C "$work" -xf -

  (cd "$work/packages/eslint-plugin-tvrmsmith" && pnpm install --frozen-lockfile --silent)
  cd "$work/packages/eslint-config-tvrmsmith"
  npm pkg set "devDependencies.typescript=$version" "pnpm.overrides.typescript=$version"
  pnpm install --no-frozen-lockfile --silent

  installed=$({ ls node_modules/.pnpm | grep '^typescript@' || true; } | sort | tr '\n' ' ')
  echo "typescript $version: installed ${installed:-none}"
  if [ "$installed" != "typescript@$version " ]; then
    echo "typescript $version: the install holds another TypeScript, so this run would not test $version" >&2
    failed="$failed $version"
  elif ! node --test test/preset.test.ts; then
    failed="$failed $version"
  fi

  cd "$repo"
  rm -rf "$work"
done

if [ -n "$failed" ]; then
  echo "The preset failed on TypeScript:$failed" >&2
  exit 1
fi
echo "The preset passed on TypeScript $*"
