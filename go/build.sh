#!/usr/bin/env bash
#
# Builds the personal golangci-lint binary into go/bin/tvrmsmith-gcl.
#
# A module plugin is compiled into golangci-lint itself, so there is no "install the plugin"
# step: the binary *is* the plugin. `golangci-lint custom` reads .custom-gcl.yml next to this
# script, fetches the pinned golangci-lint source, adds the local plugin module and builds both.
#
# The build also overrides one dependency of golangci-lint, see the go-tools pin below, and
# patches golangci-lint's own source so its JSON report says where a finding ends, see the
# end-position patch below.
#
# Idempotent, and the second run is fast — the Go build cache does the work. Rerun it after
# changing a rule, and after raising the pinned version in .custom-gcl.yml.
set -euo pipefail

cd "$(dirname "$0")"

pinned=$(sed -n 's/^version: *//p' .custom-gcl.yml | head -1)
[ -n "$pinned" ] || { echo "build: no version pinned in .custom-gcl.yml" >&2; exit 1; }

# `golangci-lint custom` is a subcommand of an installed golangci-lint, and it builds the
# version it is told to rather than its own. So the bootstrap binary only has to exist; the
# pinned version is what ends up in go/bin.
if ! command -v golangci-lint >/dev/null 2>&1; then
  echo "build: no golangci-lint on PATH — install one to run its 'custom' subcommand:" >&2
  echo "  go install github.com/golangci/golangci-lint/v2/cmd/golangci-lint@$pinned" >&2
  exit 1
fi

command -v go >/dev/null 2>&1 || { echo "build: no go on PATH" >&2; exit 1; }
# The toolchain's own binary, not whatever `go` on PATH is: a version manager's shim (mise, asdf)
# resolves `go` through PATH again, and once the shim below is first on PATH it would find that
# instead and recurse forever.
real_go="$(go env GOROOT)/bin/go"
[ -x "$real_go" ] || { echo "build: no go binary at $real_go" >&2; exit 1; }

# staticcheck's `unused` calls objectpath.For once per object, and each call walks the whole
# package scope, so its cost grows with the square of package size: minutes on a package of
# tens of thousands of declarations. dominikh/go-tools fa9ae6d (go-tools#1839) fixes it, and no
# release carries that commit yet (v0.8.2 still has the quadratic call). `golangci-lint custom`
# has no setting to override a dependency, so a `go` shim on PATH adds a replace to the module it
# generates, just before that module's `go mod tidy`.
#
# Drop gotools, gotools_lacking_fix, the shim and the proof after the build once a staticcheck
# release contains fa9ae6d and the version pinned in .custom-gcl.yml requires that release. The
# shim refuses to build when the pin requires a release not listed here, which is the prompt.
gotools=v0.7.0-0.dev.0.20261024222742-fa9ae6d1a5e9
gotools_lacking_fix="v0.8.1 v0.8.2"

# golangci-lint copies an analyzer's analysis.Diagnostic.Pos into its report and drops
# Diagnostic.End, so a finding that spans lines (a comment block, a run of assertions) reads as
# one line, and the changed-line gate drops it when the span starts above the change (issue 140).
# patches/golangci-end-position.patch adds an End line and column to each issue that has one,
# and lint/internal/lintfind/golangci.go reads it. The shim applies it to the source `custom`
# fetched, in the same step as the go-tools replace. A pin whose source the patch no longer
# applies to fails the build rather than building a binary that quietly reports no ends.
#
# Drop the patch, the apply in the shim and the End check after the build once a golangci-lint
# release reports Diagnostic.End itself and .custom-gcl.yml pins it.
end_patch="$(pwd)/patches/golangci-end-position.patch"
[ -f "$end_patch" ] || { echo "build: no $end_patch" >&2; exit 1; }

built=bin/tvrmsmith-gcl

# Live lint hooks run $built while this builds, so it is built into a staging directory beside it,
# proven there, and only then renamed over the old one. The rename gives the path a new inode,
# which macOS needs: it caches a binary's code signature by inode and SIGKILLs one rewritten in
# place (exit 137). A failed build leaves the old binary in place.
mkdir -p "$(dirname "$built")"
shim=$(mktemp -d)
stage=$(mktemp -d "$(dirname "$built")/.build.XXXXXX")
trap 'rm -rf "$shim" "$stage"' EXIT
staged=$stage/$(basename "$built")
cat > "$shim/go" <<'SHIM'
#!/usr/bin/env bash
set -euo pipefail
if [ "${1:-} ${2:-}" = "mod tidy" ] && [ -f go.mod ] \
  && grep -qx 'module github.com/golangci/golangci-lint/v2' go.mod; then
  required=$(awk '$1 == "honnef.co/go/tools" { print $2; exit }
    $1 == "require" && $2 == "honnef.co/go/tools" { print $3; exit }' go.mod)
  case " $GOTOOLS_LACKING_FIX " in
    *" $required "*) ;;
    *) echo "build: golangci-lint $PINNED requires honnef.co/go/tools ${required:-(none)}, not a release known to lack fa9ae6d." >&2
       echo "  If it contains fa9ae6d, delete the go-tools override in go/build.sh; if not, add it to gotools_lacking_fix." >&2
       exit 1 ;;
  esac
  if git apply --check "$END_PATCH" 2>/dev/null; then
    git apply "$END_PATCH"
  elif ! git apply --reverse --check "$END_PATCH" 2>/dev/null; then
    echo "build: patches/golangci-end-position.patch does not apply to golangci-lint $PINNED." >&2
    echo "  If this release reports Diagnostic.End itself, drop the patch; if not, rebase it onto $PINNED." >&2
    exit 1
  fi
  "$REAL_GO" mod edit -replace "honnef.co/go/tools=honnef.co/go/tools@$GOTOOLS"
fi
exec "$REAL_GO" "$@"
SHIM
chmod +x "$shim/go"

echo "building golangci-lint $pinned with the personal plugin, the end-position patch and honnef.co/go/tools at $gotools"
PATH="$shim:$PATH" REAL_GO="$real_go" PINNED="$pinned" GOTOOLS="$gotools" \
  GOTOOLS_LACKING_FIX="$gotools_lacking_fix" END_PATCH="$end_patch" \
  golangci-lint custom --destination "$stage"

[ -x "$staged" ] || { echo "build: golangci-lint custom did not produce $staged" >&2; exit 1; }

# The shim depends on `custom` running `go mod tidy` from PATH after its own edits. If that ever
# changes, the binary builds fine against the old staticcheck, so the build info is the proof.
overridden=$("$real_go" version -m "$staged" | grep -F "=>"$'\t'"honnef.co/go/tools"$'\t'"$gotools"$'\t' || true)
if [ -z "$overridden" ]; then
  echo "build: $staged was not built with the go-tools override:" >&2
  "$real_go" version -m "$staged" | grep -F honnef.co/go/tools | sed 's/^/  /' >&2
  exit 1
fi

# Prove the plugin is linked in rather than that the build exited zero: a plugin that failed to
# register leaves a perfectly good binary that silently enables nothing. `help linters` cannot
# answer this — it takes no --config, and a custom linter only exists once a config declares it
# — so the proof is a real run over test/smoke, which holds one deliberate violation.
#
# The same run proves the end-position patch took: that violation is an eleven-line comment
# block, so its issue has to carry an End. The report is JSON for that reason, since the text
# output never showed an end and still does not.
#
# --allow-serial-runners for the same reason the lint hook passes it: golangci-lint holds one lock
# per machine, and a run that cannot take it within five seconds exits 3 rather than waiting for
# a hook running in another repository or worktree.
found=$(cd test/smoke && "../../$staged" run --config ../../golangci.yml --issues-exit-code 0 \
  --allow-serial-runners --output.json.path=stdout --output.text.path=/dev/null . 2>&1)
case "$found" in
  *'"FromLinter":"tvrmsmith-comment-block-length"'*) ;;
  *) echo "build: $staged reported nothing on the deliberate violation in test/smoke:" >&2
     printf '%s\n' "$found" | sed 's/^/  /' >&2
     exit 1 ;;
esac
case "$found" in
  *'"End":{"Line":'*) ;;
  *) echo "build: $staged reported the test/smoke violation without an End, so the end-position patch did not take:" >&2
     printf '%s\n' "$found" | sed 's/^/  /' >&2
     exit 1 ;;
esac

mv -f "$staged" "$built"

echo "ok  $(cd "$(dirname "$built")" && pwd)/$(basename "$built")"
