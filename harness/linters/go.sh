#!/usr/bin/env bash
#
# The Go branch of lint-changed.sh. Sourced, never executed.
#
# The linter is the personal golangci-lint binary built by go/build.sh: the custom rules are
# compiled into it, so there is nothing to install in the target repository and nothing for it to
# resolve.
#
# golangci-lint runs per package, not per file, so this lints the packages owning the changed
# files and hands their JSON reports up for the dispatcher's one `lint-changed` run, which keeps
# the findings touching a line the change actually wrote and drops the rest.
#
# This blocks, on ADR 0010's convention: the filter answers 2 when a finding survived it, and this
# branch returns 1 when it could not answer at all — a missing linter binary, a golangci run that
# blew up, a filter that would not build. Past a genuine false positive there is one route, and
# `lint-changed` prints the exact command for it.

gcl=${TVRMSMITH_GCL:-$hub/go/bin/tvrmsmith-gcl}
golangci_config=${TVRMSMITH_GOLANGCI_CONFIG:-$hub/go/golangci.yml}
go_registry=${TVRMSMITH_GO_REPOS:-${XDG_CONFIG_HOME:-$HOME/.config}/coding-standards-go-repos}

go_owns() {
  case "$1" in
    *.go) return 0 ;;
    *) return 1 ;;
  esac
}

# With --timings: golangci's stderr went to $1 so its -v stage times can be read. The info lines
# are those times; every other line is what a reader would have seen on stderr, so it goes back.
#
# Called as: _go_timing_done <log> <module> <start>
_go_timing_done() {
  [ "$timings" -eq 1 ] || return 0
  grep -v '^level=info' "$1" >&2
  timing_step go "go $2" "$3"
  timing_source golangci go "$2" "$1"
}

go_lint() {
  local file module package status=0 present=() packages=()
  local report reports=() groups=$scratch/go-owners
  local report_dir=$scratch/go-reports module_count=0 adopted
  local gcl_verbose=() gcl_log gcl_err started

  # Which repos are adopted is state the Go side has nowhere else to keep: nothing is installed in
  # the target and the binary is machine-wide, so without this file bootstrapping one repo would
  # silently start linting every other repo the hook guards.
  adopted=$(adoption go "$go_registry") || return 1
  if [ "$adopted" != adopted ]; then
    not_wired Go go
    return 0
  fi

  if [ ! -x "$gcl" ]; then
    echo "lint-changed: no personal golangci-lint at $gcl — run $hub/go/build.sh" >&2
    return 1
  fi

  # Deleted in the change, or named by --files and never there. golangci-lint reads the disk, so
  # there is nothing here for it to lint. The staged-versus-disk question a missing file raises is
  # lint-changed's, and it asks it across every staged path under --staged rather than only the
  # ones that reached a report, which is why nothing here returns early: add_reports at the bottom
  # has to be reached even when no module produced a report at all, or the dispatcher runs no
  # filter to ask it.
  for file in "$@"; do
    [ -e "$file" ] && present+=("$file")
  done

  # The module a file belongs to: nearest ancestor holding a go.mod. golangci-lint has to run from
  # there — outside a module it reports "directory prefix does not contain main module" and finds
  # nothing — and a monorepo can hold several. Each group is a module and the packages under it
  # holding a changed file. owner_groups builds the filter first, so one that will not build fails
  # the branch before a single golangci run, whose every report it would leave unreadable.
  owner_groups go "$groups" ${present[@]+"${present[@]}"} || return 1
  mkdir -p "$report_dir" || return 1

  # With no module at all the loop reads nothing, which is the path that leaves the dispatcher's
  # filter to ask the divergence question on its own.
  while IFS= read -r -d '' module; do
    packages=()
    while IFS= read -r -d '' package && [ -n "$package" ]; do
      packages+=("$package")
    done

    # One report per module, named by count rather than by the module path, which can hold any
    # byte a directory name can.
    module_count=$((module_count + 1))
    report=$report_dir/$module_count.json

    # With --timings, golangci runs with -v, whose log carries its analyzer stage times, and its
    # stderr goes to a file for lint-changed timings to read; _go_timing_done hands everything but
    # those info lines back to stderr. Off, fd 2 is duplicated onto itself, which changes nothing.
    gcl_verbose=() gcl_log=/dev/null gcl_err=2
    if [ "$timings" -eq 1 ]; then
      gcl_verbose=(-v) gcl_log=$report_dir/$module_count.log gcl_err=9
    fi
    started=$(timing_now)

    # Every one of these flags is load-bearing, so each gets its reason.
    #
    # --path-mode abs so the reported paths resolve inside the repo whatever directory golangci
    # decided to make them relative to.
    #
    # --issues-exit-code 0 stays now that this branch blocks. lint-changed owns the blocking
    # verdict, so golangci's own non-zero has to keep meaning only that the run itself broke, the
    # same split dotnet.sh draws where the build's verdict stays the build's.
    #
    # --output.json.path takes a file rather than `stdout`. Pointed at stdout, golangci writes the
    # JSON document on the first line and then a human summary after it on the same stream, which
    # is unparseable as a report; a file sidesteps it and is the --report shape lint-changed wants
    # anyway. --show-stats=false silences that same summary, leaving golangci's stdout byte-empty.
    #
    # --max-issues-per-linter 0 --max-same-issues 0 because the defaults, 50 and 3, truncate
    # silently. A blocking gate that drops the fifty-first finding is the silent drop this whole
    # design exists to prevent.
    #
    # golangci's stderr is let through rather than captured: it carries the deprecation warnings
    # and the real diagnostics of a run that went wrong, and a reader needs those where they
    # happen rather than folded into a failure message after the fact.
    #
    # GOGC=200 rather than Go's 100, unless the caller set GOGC. A profile of a cold run put 22% of
    # golangci's CPU in garbage collection, and doubling the heap growth between collections cut
    # the run's total CPU by about 16% for roughly 1.5 to 1.75 times the peak memory. The findings
    # are identical; the collector decides when memory is reclaimed, never what is analysed. No
    # GOMEMLIMIT beside it, because a repo whose live heap passes a fixed limit makes the collector
    # run almost continuously, which costs more CPU than the default it replaced. go/README.md has
    # the measurements.
    #
    # GOMAXPROCS=2 unless the caller set GOMAXPROCS, and nice -n 10, because the hook runs beside
    # whatever else the machine is doing and a cold run takes every core at full priority. Both
    # spend the same total CPU, spread over longer and at lower priority: a cold package took 4.8 s
    # wall instead of 3.2 s. The findings are identical; the scheduler decides when the analysis
    # runs, never what it reads. A caller with cores to spare sets GOMAXPROCS higher.
    #
    # --allow-serial-runners because golangci holds one lock per machine, in the temp directory,
    # and a second run that cannot take it within five seconds exits 3. Two worktrees committing at
    # once is ordinary, and a run that broke fails the gate, so the second run waits for the first
    # instead. Not --allow-parallel-runners: concurrent runs share golangci's cache, which the lock
    # is there to protect.
    if ! (cd "$module" && GOGC=${GOGC:-200} GOMAXPROCS=${GOMAXPROCS:-2} nice -n 10 "$gcl" run --config "$golangci_config" --path-mode abs --issues-exit-code 0 \
      --allow-serial-runners --show-stats=false --max-issues-per-linter 0 --max-same-issues 0 \
      ${gcl_verbose[@]+"${gcl_verbose[@]}"} --output.json.path "$report" "${packages[@]}") </dev/null 9>"$gcl_log" 2>&"$gcl_err"; then
      status=1
      _go_timing_done "$gcl_log" "$module" "$started"
      # stderr, not stdout: stdout carries one porcelain finding line and nothing else, and a
      # banner on it is a line no-mistakes' one regex can read.
      echo "=== $module — the lint run failed ===" >&2
      continue
    fi
    _go_timing_done "$gcl_log" "$module" "$started"

    reports+=("$report")
  done <"$groups"

  # Every module that did produce a report still hands it on, beside a 1 for the one that blew up:
  # the dispatcher reports 1 whatever the filter says, because a filter that read only some of the
  # modules proves nothing about the rest, but the findings it did read still reach stdout.
  add_reports golangci ${reports[@]+"${reports[@]}"}

  return "$status"
}
