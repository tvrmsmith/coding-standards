#!/usr/bin/env bash
#
# Shared by every language branch of lint-changed.sh. Sourced, never executed.
#
# What a branch may rely on after the entrypoint has set up:
#
#   repo_root     the checkout, resolved through symlinks
#   registry_key  the path adoption is looked up under, which is not always $repo_root
#   mode          --staged, --since or --files
#   hub           the coding-standards checkout, for the binaries and configs it builds
#   scratch       a directory that outlives the branch and is removed at exit
#   timings       1 when this run reports where its time went (--timings), else 0
#
# A branch is two functions, `<lang>_owns` and `<lang>_lint`. See lint-changed.sh for the
# contract. The one rule easy to get wrong: a branch **returns**, it never exits. Three branches
# share this process now, so an `exit 0` meaning "nothing here for me" would cancel the languages
# that had not run yet.
#
# A branch runs its linter and hands the reports to `add_reports` rather than judging them itself.
# It returns 1 when it could not answer and 0 otherwise, never 2: whether a finding survived is the
# one filter's call, made by the dispatcher over every branch's reports at once. ADR 0010's
# convention, 2 for a finding and 1 for the gate breaking, is `rank_status` below, which folds
# each branch's status and then the filter's into one.
#
# Written for bash 3.2 (the macOS system bash).

# -P: invoked through the ~/.config/coding-standards symlink, an unresolved path would send every
# $hub-relative lookup into ~/.config.
harness=$(cd -P -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
hub=$(cd -P -- "$harness/.." && pwd)

# One scratch directory and one trap, rather than a mktemp and a trap per branch: a second
# `trap ... EXIT` replaces the first rather than adding to it, so the branch that registered
# earliest would leak its file.
scratch=$(mktemp -d)
trap 'rm -rf "$scratch"' EXIT

mode=--staged
ref=
only=
explicit_files=()

# Off unless asked for, since a branch timing itself runs its linter with extra reporting. The
# environment variable is for a run nobody passes flags to, the pre-commit hook above all: any
# value but empty or 0 turns it on.
timings=0
case "${TVRMSMITH_LINT_TIMINGS:-0}" in 0|'') ;; *) timings=1 ;; esac
timings_dir=$scratch/timings

# --files takes every remaining argument, so it has to come last. Saying so is the whole reason
# this is not just a getopts loop.
parse_args() {
  while [ $# -gt 0 ]; do
    case "$1" in
      --staged) mode=--staged; shift ;;
      --since) mode=--since; ref=${2:?--since needs a ref}; shift 2 ;;
      --files) mode=--files; shift; while [ $# -gt 0 ]; do explicit_files+=("$1"); shift; done ;;
      --only) only=${2:?--only needs a language}; shift 2 ;;
      --timings) timings=1; shift ;;
      -h|--help) usage; exit 0 ;;
      # 1, not 2: nothing was linted, so this is the gate breaking rather than a finding.
      *) echo "lint-changed: unknown argument '$1'" >&2; exit 1 ;;
    esac
  done
}

# Microseconds since the epoch, for the timing steps. bash 5's EPOCHREALTIME when there is one,
# its separator stripped whatever the locale makes it; perl otherwise, since bash 3.2 has no clock
# finer than a second and macOS ships perl.
timing_now() {
  [ "$timings" -eq 1 ] || return 0
  if [ -n "${EPOCHREALTIME:-}" ]; then
    echo "${EPOCHREALTIME//[!0-9]/}"
  else
    perl -MTime::HiRes=time -e 'printf("%.0f\n", time() * 1e6)' 2>/dev/null || echo $(($(date +%s) * 1000000))
  fi
}

# Records a span from $3, a timing_now reading, to now: $1 the language, $2 the step's name, the
# language itself for a whole branch or a package, module or project inside it. Tabs and newlines
# in a name become spaces, since the file is one tab-separated step per line.
#
# Called as: timing_step <lang> <name> <start>
timing_step() {
  local name=$2
  [ "$timings" -eq 1 ] && [ -n "$3" ] || return 0
  name=${name//$'\t'/ }
  name=${name//$'\n'/ }
  printf '%s\t%s\t%s\t%s\n' "$1" "$name" "$3" "$(timing_now)" >>"$timings_dir/steps.tsv"
}

# Hands `lint-changed timings` one file a linter wrote about its own time: $1 its format (eslint,
# golangci, msbuild), $2 the language, $3 a label for warnings, $4 the file. Format note takes the
# text of a note in place of a file, for a language that could not break its time down.
#
# Called as: timing_source <format> <lang> <label> <file-or-note>
timing_source() {
  local label=$3 arg=$4
  [ "$timings" -eq 1 ] || return 0
  label=${label//$'\t'/ }
  arg=${arg//$'\t'/ }
  printf '%s\t%s\t%s\t%s\n' "$1" "$2" "${label//$'\n'/ }" "${arg//$'\n'/ }" >>"$timings_dir/sources.tsv"
}

# The table, the trace and the history line, on stderr after everything else the run printed.
# Never changes the exit status: the timings describe the run and are not part of its verdict.
report_timings() {
  local bin
  [ "$timings" -eq 1 ] || return 0
  bin=$(lint_changed_bin) || return 0
  "$bin" timings --dir "$timings_dir" --mode "${mode#--}" --status "$1" </dev/null >&2
  return 0
}

resolve_repo() {
  repo_root=$(git rev-parse --show-toplevel 2>/dev/null) || {
    echo "lint-changed: not inside a git repository" >&2
    exit 1
  }
  # The .NET analyzers are scoped by a StartsWith condition on the *resolved* project directory,
  # so every path derived here has to be resolved too or nothing matches.
  repo_root=$(cd "$repo_root" && pwd -P)
  cd "$repo_root" || exit 1

  # Which path adoption is looked up under is `lint-changed registry-key`, which a Go test can
  # reach and a bash function cannot: the env override, the worktree-to-main-checkout rule and the
  # symlink resolution all live there. A wrong key matches no registry and every branch skips, so
  # a failure here stops the run rather than falling back to $repo_root.
  local bin
  bin=$(lint_changed_bin) || exit 1
  registry_key=$("$bin" registry-key </dev/null) || exit 1
}

# NUL-delimited throughout. git quotes a path holding a space or a non-ASCII byte in its
# newline-delimited output, and `read -r` splits the quoted form on whitespace, so a newline list
# drops exactly the filenames a developer is most likely to get wrong. Callers read this with
# `read -r -d ''` through a process substitution, never `$(...)`, which strips NUL bytes.
#
# Which files a mode covers, the merge rule under --staged included, is `lint-changed
# changed-paths`, which a Go test can reach and a bash function cannot. One --files per path, since
# a comma is legal in a filename. The guard is bash 3.2's: expanding an empty array under `set -u`
# is an error, and an empty --files list is nothing to lint rather than a mode missing its paths.
changed_paths() {
  local bin file scope=()
  case "$mode" in
    --staged) scope=(--staged) ;;
    --since) scope=(--since "$ref") ;;
    --files)
      [ ${#explicit_files[@]} -gt 0 ] || return 0
      for file in "${explicit_files[@]}"; do
        scope+=(--files "$file")
      done
      ;;
  esac
  bin=$(lint_changed_bin) || return 1
  "$bin" changed-paths "${scope[@]}" </dev/null
}

# The build units owning a branch's files, as `lint-changed owners` groups them: each group is an
# owner, its members relative to the owner's directory, and an empty field, every field
# NUL-terminated. Which unit owns a file is `lint-changed`'s, where a Go test can reach it. A file
# no unit owns is named on stderr and left out.
#
# Written to a file rather than read through a process substitution, whose status bash drops: a
# mapping that failed would read as every file being unowned, and the branch would pass clean.
#
# Called as: owner_groups <language> <out-file> [<file>...]
owner_groups() {
  local bin language=$1 out=$2 file args=()
  shift 2
  for file in "$@"; do
    args+=(--files "$file")
  done
  bin=$(lint_changed_bin) || return 1
  "$bin" owners --language "$language" ${args[@]+"${args[@]}"} </dev/null >"$out"
}

# The nearest ancestor of $1 that satisfies the predicate named in $2, which is called with a
# directory and answers by exit status.
ancestor_with() {
  local dir predicate=$2
  dir=$(dirname "$1")
  while :; do
    "$predicate" "$dir" && { echo "$dir"; return 0; }
    [ "$dir" = "." ] || [ "$dir" = "/" ] && return 1
    dir=$(dirname "$dir")
  done
}

# Folds a child status into a running one and echoes the result. 0 changes nothing, 2 takes hold
# only while nothing has broken, and anything else is the gate breaking and sticks: a branch that
# could not run says nothing about the code it never read, so its 1 outranks another's finding.
# Echoed rather than assigned, so no caller's variable is written through dynamic scope.
rank_status() {
  case $2 in
    0) echo "$1" ;;
    2) if [ "$1" -eq 0 ]; then echo 2; else echo "$1"; fi ;;
    *) echo 1 ;;
  esac
}

# The blocking half every branch's reports go to, and the source of the changed set every run
# starts from. `lint-changed` is language-neutral: it reads a linter's own report, keeps the
# findings touching a changed line, applies any waiver and sets the exit status. This echoes the
# binary's path, or returns 1 with the reason on stderr.
#
# Built here rather than bootstrapped, because Go's build cache makes a rebuild of an unchanged
# tree cost milliseconds against a dotnet build's seconds, and building every time is one less
# thing that can go stale. It has to be a built binary rather than `go run`: lint-changed reads
# the git repo it is *run in*, and `go run` would have to run in the hub's module directory.
#
# The memo is a file and not a variable because every caller reads the path through `$(...)`,
# which runs the function in a subshell, so an assignment it made would die with that subshell and
# every later call would rebuild. $scratch is per-process and removed at exit, which is exactly
# the lifetime the memo wants.
lint_changed_bin() {
  local cache_home bin build_out memo=$scratch/lint-changed-path

  if [ -s "$memo" ]; then
    cat "$memo"
    return 0
  fi

  command -v go >/dev/null 2>&1 || {
    echo "lint-changed: no go on PATH, so neither the changed set nor the changed-line filter can run" >&2
    echo "  The change would pass unexamined, so this is a failure rather than a skip. Install Go." >&2
    return 1
  }

  cache_home=${XDG_CACHE_HOME:-$HOME/.cache}
  bin=$cache_home/coding-standards/lint-changed
  mkdir -p "$(dirname "$bin")" || return 1
  if ! build_out=$(cd "$hub" && go build -o "$bin" ./lint/cmd/lint-changed 2>&1); then
    echo "lint-changed: could not build the changed-line filter" >&2
    printf '%s\n' "$build_out" >&2
    return 1
  fi

  # Only a success is remembered. A memo written on a failed build would hand the next branch a
  # path to a binary that is missing or stale, and it would run it rather than see the message.
  printf '%s\n' "$bin" >"$memo"
  printf '%s\n' "$bin"
}

# Every report the branches produced, as `lint-changed` argv, and every changed file they own that
# is on disk. The dispatcher runs one filter over the lot after the last branch, because a waiver
# is one commit's worth of permission, and a filter per branch spent it on whatever matched its
# own language's share without knowing another language still blocked the commit.
filter_reports=()
filter_files=()

# Where the one filter run writes the id of every waiver it matched, one per line. The filter never
# spends: the dispatcher does, and only once the whole commit has come back clean.
matched_waivers=$scratch/matched-waivers

# Where the one filter run writes a line per surviving finding, for the run log. Created empty up
# front, so a run that never reaches the filter reads as no findings rather than a missing file.
kept=$scratch/kept
: >"$kept"

# The tail every branch ends on, in place of running a filter of its own: `--format <format>` and a
# `--report` per path onto filter_reports. The --format goes on even with no report at all, so a
# non-empty filter_reports means at least one branch reached its tail, which is what tells
# run_filter a --staged commit still needs its staged-versus-disk check.
#
# Called as: add_reports <format> [<report>...]
add_reports() {
  local report
  filter_reports+=(--format "$1")
  shift
  for report in "$@"; do
    filter_reports+=(--report "$report")
  done
}

# How many `--report` entries the branches have put on filter_reports so far. The dispatcher reads
# it to tell a branch that handed the filter a report from one that reached its tail with none.
report_count() {
  local arg n=0
  for arg in ${filter_reports[@]+"${filter_reports[@]}"}; do
    [ "$arg" = "--report" ] && n=$((n + 1))
  done
  echo "$n"
}

# The one `lint-changed` process over every report every branch handed in. The status is returned
# rather than echoed, since lint-changed's own stdout is the porcelain the caller must not swallow.
#
# No branch reaching its tail runs nothing, the way an unadopted repo's commits stay unblocked.
# With branches that reached it but produced no report, a --staged run still goes through, since
# ADR 0010's staged-versus-disk hard stop covers every staged path and lives in lint-changed: a
# commit whose every staged file was deleted from the working tree reaches no linter, and skipping
# the filter is how it would pass unexamined. Every other mode has no such stop to ask for.
run_filter() {
  local bin file scope=() accept_spent=()

  [ ${#filter_reports[@]} -gt 0 ] || return 0
  [ "$(report_count)" -gt 0 ] || [ "$mode" = "--staged" ] || return 0

  # Built once here rather than per branch, so a new mode or a change to how --files passes its
  # paths cannot land in one branch and leave another scoping against the wrong base. One --files
  # per path, since a comma is legal in a filename.
  case "$mode" in
    --staged) scope=(--staged) ;;
    --since) scope=(--since "$ref") ;;
    --files)
      for file in ${filter_files[@]+"${filter_files[@]}"}; do
        scope+=(--files "$file")
      done
      ;;
  esac

  # A run that spends nothing accepts a waiver spent against any tree. lint-changed.sh decides
  # $spends, next to the spend gate that reads it too.
  [ "$spends" -eq 1 ] || accept_spent=(--accept-spent)

  bin=$(lint_changed_bin) || return 1
  "$bin" ${scope[@]+"${scope[@]}"} --matched-waivers "$matched_waivers" --kept "$kept" ${accept_spent[@]+"${accept_spent[@]}"} "${filter_reports[@]}" </dev/null
}

# Marks every waiver the filter matched as spent. The dispatcher calls it only on a clean total of a
# full --staged run, so a branch that broke, which git will not commit past, spends nothing.
spend_waivers() {
  local bin id waivers=()
  while IFS= read -r id; do
    [ -n "$id" ] && waivers+=(--waiver "$id")
  done <"$matched_waivers"
  [ ${#waivers[@]} -gt 0 ] || return 0

  bin=$(lint_changed_bin) || return 1
  "$bin" spend "${waivers[@]}" </dev/null
}

# Appends one line per language to the run log, as `lint-changed log-run` writes it. Best effort: a
# log that cannot be written must not change a verdict, so the status is ignored, and stdout goes to
# stderr because stdout carries only porcelain. No languages is no run, and writes nothing.
#
# Called as: log_run <status> [<lang>...]
log_run() {
  local bin status=$1 lang langs=()
  shift
  [ $# -gt 0 ] || return 0
  for lang in "$@"; do
    langs+=(--lang "$lang")
  done

  bin=$(lint_changed_bin) || return 0
  "$bin" log-run --mode "${mode#--}" --status "$status" --kept "$kept" "${langs[@]}" </dev/null >&2
  return 0
}

# Whether this repo is adopted for one language, as `lint-changed adopted` answers it for
# $registry_key in the registry file $2: echoes "adopted" or "not-adopted", or returns 1 with the
# reason on stderr when the registry exists and cannot be read. Asked in Go rather than grepped
# here, because a registry the match misread came back as not wired, which --staged skips in
# silence, so the commit passed unlinted.
#
# Called as: adoption <go|csharp> <registry>
adoption() {
  local bin
  bin=$(lint_changed_bin) || return 1
  "$bin" adopted --language "$1" --registry-key "$registry_key" --registry "$2" </dev/null
}

# Skip, don't fail. A repo bootstrapped for one language must not have its commits blocked by a
# branch that was never wired up. Silent under --staged, because the hook runs on every commit.
not_wired() {
  [ "$mode" = "--staged" ] \
    || echo "lint-changed: $registry_key is not wired for $1 — run 'bootstrap $2 $registry_key'" >&2
}
