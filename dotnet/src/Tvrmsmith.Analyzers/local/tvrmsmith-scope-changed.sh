#!/usr/bin/env bash
#
# Generate a global AnalyzerConfig that limits the injected diagnostics to changed C# files.
#
#   tvrmsmith-scope-changed.sh <project-directory> [extra-id ...]
#
# Extra ids are scoped alongside the fixed list. Local.props passes S3776 only while our Sonar
# copy is loaded, so a target that runs its own Sonar keeps S3776 at its own severity.
#
# Prints the absolute path of the generated config on stdout, and nothing at all if this is not
# a git repository or git could not answer. Local.props runs it before CoreCompile and adds the
# printed path to @(EditorConfigFiles), so a plain `dotnet build` — and every IDE design-time
# build — is scoped with no wrapper.
#
# Roslyn has no diff awareness: analyzers run over the whole compilation, always. On a mature
# codebase that is thousands of pre-existing sites, all of it in
# code nobody is being asked to change. The config below turns every injected id off globally
# and re-raises it to warning in a per-file section for each changed file.
#
# Two things about that config are load-bearing and fail silently when wrong:
#
#   * global_level = 100. The curated config deliberately sits at the default level 0. At equal
#     levels the conflicting entries cancel and the whole scoping config is ignored — measured,
#     and no conflict warning is emitted. Only global configs are ordered against each other, so
#     a matching entry in the target repo's own .editorconfig still outranks this regardless.
#   * Section paths must be absolute.
#
# A rule tagged NotConfigurable ignores the severity lines, so the config also writes
# tvrmsmith_scope_active = true globally and tvrmsmith_changed_file = true in each changed file's
# section. ChangedFileScope reads those two keys to scope such a rule. Its ids are not in ids=.
#
# Written for bash 3.2 (the macOS system bash).
set -uo pipefail

project_dir=${1:-}
[ -n "$project_dir" ] || exit 0
shift
extra_ids="$*"

# Every injected id, not just the TVRM ones: FAA0001-FAA0004 arrive through the same
# injection and carry the same "code nobody is being asked to change" problem.
ids='TVRM0001 TVRM0002 TVRM0003 TVRM0004 TVRM0005 TVRM0006 TVRM0007 TVRM0008 FAA0001 FAA0002 FAA0003 FAA0004 CA1000 CA1001 CA1003 CA1005 CA1008 CA1010 CA1012 CA1016 CA1018 CA1019 CA1021 CA1031 CA1032 CA1033 CA1034 CA1036 CA1040 CA1041 CA1043 CA1044 CA1045 CA1046 CA1050 CA1051 CA1052 CA1054 CA1055 CA1056 CA1058 CA1060 CA1061 CA1063 CA1064 CA1065 CA1066 CA1067 CA1068 CA1069 CA1070 CA1200 CA1304 CA1305 CA1307 CA1308 CA1309 CA1310 CA1311 CA1401 CA1419 CA1421 CA1501 CA1502 CA1505 CA1506 CA1507 CA1508 CA1509 CA1510 CA1511 CA1512 CA1513 CA1514 CA1516 CA1700 CA1708 CA1710 CA1712 CA1713 CA1715 CA1721 CA1725 CA1727 CA1802 CA1805 CA1806 CA1810 CA1813 CA1815 CA1816 CA1820 CA1821 CA1822 CA1823 CA1824 CA1825 CA1826 CA1827 CA1828 CA1829 CA1830 CA1832 CA1833 CA1834 CA1835 CA1836 CA1837 CA1838 CA1839 CA1840 CA1841 CA1842 CA1843 CA1844 CA1845 CA1846 CA1847 CA1848 CA1849 CA1850 CA1851 CA1852 CA1853 CA1854 CA1855 CA1858 CA1859 CA1860 CA1861 CA1862 CA1863 CA1864 CA1865 CA1866 CA1867 CA1868 CA1869 CA1870 CA1871 CA1872 CA1873 CA1874 CA1875 CA2002 CA2008 CA2009 CA2011 CA2012 CA2016 CA2019 CA2020 CA2025 CA2100 CA2101 CA2119 CA2153 CA2201 CA2207 CA2208 CA2211 CA2213 CA2214 CA2215 CA2216 CA2217 CA2219 CA2226 CA2231 CA2234 CA2241 CA2242 CA2243 CA2244 CA2245 CA2246 CA2248 CA2249 CA2250 CA2251 CA2253 CA2254 CA2262 CA2263 CA2300 CA2301 CA2302 CA2305 CA2310 CA2311 CA2312 CA2315 CA2321 CA2322 CA2326 CA2327 CA2328 CA2329 CA2330 CA2350 CA2351 CA2352 CA2353 CA2354 CA2355 CA2356 CA2361 CA2362 CA3001 CA3002 CA3003 CA3004 CA3005 CA3006 CA3007 CA3008 CA3009 CA3010 CA3011 CA3012 CA3061 CA3075 CA3076 CA3077 CA3147 CA5350 CA5351 CA5358 CA5359 CA5360 CA5361 CA5362 CA5363 CA5364 CA5365 CA5366 CA5367 CA5368 CA5369 CA5370 CA5371 CA5372 CA5373 CA5374 CA5375 CA5376 CA5377 CA5378 CA5379 CA5380 CA5381 CA5382 CA5383 CA5384 CA5385 CA5386 CA5387 CA5388 CA5389 CA5390 CA5392 CA5393 CA5394 CA5395 CA5396 CA5397 CA5398 CA5399 CA5400 CA5401 CA5402 CA5403 CA5404 CA5405'
ids+=" $extra_ids"

# How long a generated config is reused before git is asked again, counted from when the last
# scan published it. One build of the adoption target compiles ~60 projects and this runs once per
# project, so without a window the git cost is paid 60 times. The untracked-files scan has taken
# 17 s on a large repository under load, and a window shorter than the scan has projects queueing
# behind one scan after another. The cost of a longer one: a file that starts differing from HEAD
# less than a window after the last scan is not scoped in until the window runs out.
ttl=${TVRMSMITH_SCOPE_TTL:-30}
# How long a project waits on another one's scan before running its own. A dead scanner is noticed
# at once, so this only bounds a live scanner that hangs.
wait_limit=60

command -v git >/dev/null 2>&1 || exit 0

repo_root=$(cd "$project_dir" 2>/dev/null && git rev-parse --show-toplevel 2>/dev/null) || exit 0
[ -n "$repo_root" ] || exit 0
# The injection is scoped by a StartsWith condition on the *resolved* project directory, so
# resolve here too or the paths written into the sections will not be the ones csc sees.
repo_root=$(cd "$repo_root" && pwd -P) || exit 0

out_dir=${TMPDIR:-/tmp}/tvrmsmith-scope
mkdir -p "$out_dir" 2>/dev/null || exit 0
# Projects in one repository can differ in their extra ids, so those are part of the cache key.
out=$out_dir/$(printf '%s %s' "$repo_root" "$extra_ids" | tr -c 'A-Za-z0-9' '-').globalconfig

mtime_of() {
  if [ "$(uname)" = Darwin ]; then stat -f %m "$1" 2>/dev/null; else stat -c %Y "$1" 2>/dev/null; fi
}

# Exits 0 when $out was published at or after epoch second $1.
published_since() {
  local mtime
  mtime=$(mtime_of "$out") || return 1
  [ -n "$mtime" ] && [ "$mtime" -ge "$1" ]
}

fresh() { published_since $(( $(date +%s) - ttl + 1 )); }

if fresh; then
  printf '%s\n' "$out"
  exit 0
fi

# One project scans and the rest wait for what it publishes. The lock is a symlink whose target is
# the holder's pid: creating it is atomic and fails when it exists, as mkdir does, and the pid
# arrives in the same step, so there is no moment when a lock names no holder. Only its holder
# removes it.
lock=$out.lock
trap 'rm -f "${tmp:-}" "$lock.$$"; [ -z "${locked:-}" ] || [ "$(readlink "$lock" 2>/dev/null)" != "$$" ] || rm -f "$lock"' EXIT

# Exits 0 when $1 was last changed longer ago than any wait lasts.
outlived_wait() {
  local since
  since=$(mtime_of "$1") || return 1
  [ -n "$since" ] && [ $(( $(date +%s) - since )) -ge "$wait_limit" ]
}

# Prints the holder of a lock a killed build left behind: one whose holder is gone, or that is
# older than any wait.
stale_holder() {
  local holder
  holder=$(readlink "$lock" 2>/dev/null) || return 1
  if kill -0 "$holder" 2>/dev/null && ! outlived_wait "$lock"; then return 1; fi
  printf '%s\n' "$holder"
}

# Replaces the stale lock of holder $1 with this project's own. Renaming over it means the lock never
# goes missing for a polling project to take, and only the holder of the claim may rename, after
# checking the lock still names $1: a waiter that judged the lock stale too late finds a live one
# and leaves it. A claim is held for a moment, so one that outlived a wait was left by a killed build.
take_stale_lock() {
  local claim=$lock.claim took
  if ! ln -s "$$" "$claim" 2>/dev/null; then
    ! outlived_wait "$claim" || rm -f "$claim"
    return 1
  fi
  [ "$(readlink "$lock" 2>/dev/null)" = "$1" ] && ln -s "$$" "$lock.$$" 2>/dev/null && mv -f "$lock.$$" "$lock" 2>/dev/null
  took=$?
  rm -f "$claim" "$lock.$$"
  return "$took"
}

asked=$(date +%s)
waited=
locked=
while :; do
  if ln -s "$$" "$lock" 2>/dev/null; then
    locked=1
    break
  fi
  waited=1
  if published_since "$asked"; then
    printf '%s\n' "$out"
    exit 0
  fi
  if holder=$(stale_holder) && take_stale_lock "$holder"; then
    locked=1
    break
  fi
  # Past the limit, scan without the lock: printing nothing would turn scoping off.
  [ $(( $(date +%s) - asked )) -lt "$wait_limit" ] || break
  sleep 0.2
done

# The scan this project would have waited for may have published between the check above and
# taking the lock.
if fresh || { [ -n "$waited" ] && published_since "$asked"; }; then
  printf '%s\n' "$out"
  exit 0
fi

# Working tree against HEAD, plus untracked files. TVRMSMITH_SCOPE_SINCE=main widens that to
# everything the branch changed, which is the right setting when reviewing a branch rather than
# writing on it.
since=${TVRMSMITH_SCOPE_SINCE:-HEAD}
changed=$( cd "$repo_root" && {
  git diff --name-only --diff-filter=ACMR "$since" 2>/dev/null
  git ls-files --others --exclude-standard 2>/dev/null
} )

tmp=$(mktemp "$out_dir/.scope.XXXXXX") || exit 0

{
  echo '# Generated by tvrmsmith-scope-changed.sh — do not edit, it is rewritten every build.'
  echo "# Repository: $repo_root"
  echo "# Changed against: $since"
  echo
  echo 'is_global = true'
  echo 'global_level = 100'
  echo 'tvrmsmith_scope_active = true'
  echo
  for id in $ids; do echo "dotnet_diagnostic.$id.severity = none"; done
} >"$tmp"

while IFS= read -r file; do
  [ -n "$file" ] || continue
  case "$file" in
    *.cs) ;;
    *) continue ;;
  esac
  case "$file" in
    */obj/*|obj/*|*/bin/*|bin/*) continue ;;
  esac
  [ -f "$repo_root/$file" ] || continue
  # An editorconfig section header is a glob, so the literal characters that mean something in
  # one have to be escaped or a path containing them silently matches nothing.
  section=$(printf '%s/%s' "$repo_root" "$file" | sed 's/[][*?{},\\]/\\&/g')
  {
    echo
    echo "[$section]"
    echo 'tvrmsmith_changed_file = true'
    for id in $ids; do echo "dotnet_diagnostic.$id.severity = warning"; done
  } >>"$tmp"
done <<<"$changed"

# Replacing the file with identical content would still move its timestamp, and it is a csc
# input — every project in the tree would recompile on every build. Only publish a real change.
if [ -f "$out" ] && cmp -s "$tmp" "$out"; then
  touch "$out" 2>/dev/null   # refresh the TTL window; the content is already right
else
  mv "$tmp" "$out" 2>/dev/null || exit 0
fi

printf '%s\n' "$out"
