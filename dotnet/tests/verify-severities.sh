#!/usr/bin/env bash
#
# Proves the curated severities actually reach a build through the phase-1 bare-DLL path.
#
# Two builds of tests/Consumer, which references neither Tvrmsmith.Analyzers nor
# AwesomeAssertions.Analyzers and has Central Package Management on:
#
#   baseline  no CustomAfterMicrosoftCommonProps  -> zero FAA, TVRM and Sonar diagnostics
#   injected  with it                             -> every id in injected_ids as a *warning*
#
# For the FAA ids the severity is the load-bearing part: both ship as Info, which never surfaces
# in a build, so "warning FAA0001" can only mean the .globalconfig was applied and not merely
# that the DLL loaded. The TVRM ids default to warning in their own descriptors, so what they
# prove is delivery — that the custom analyzers reach the compiler by both routes.
# S3776 ships disabled, so it proves the Sonar config enabled it; the injected build also
# asserts its threshold of 15 and that no other Sonar rule reports.

set -euo pipefail

dotnet_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
consumer="$dotnet_root/tests/Consumer/Consumer.csproj"
artifacts="$dotnet_root/artifacts/local"
# -P matters: on macOS mktemp hands back /var/..., a symlink to /private/var/.... MSBuild
# normalises a project path but does not resolve symlinks, so an unresolved path here and a
# resolved one in a StartsWith condition never match (research caveat 2). Resolve once, at the
# source, so every path derived from it agrees.
workdir="$(cd "$(mktemp -d)" && pwd -P)"
trap 'rm -rf "$workdir"' EXIT

fail() { printf '\nFAIL: %s\n' "$1" >&2; exit 1; }

# The ids tests/Consumer is written to violate, asserted identically by all three delivery
# sections below. One list, so adding a rule cannot be half-wired into the verification.
injected_ids=(FAA0001 FAA0002 TVRM0001 TVRM0002 TVRM0003 TVRM0004 TVRM0005 TVRM0006 TVRM0007 TVRM0008 TVRM0009 TVRM0010 TVRM0011 TVRM0012 TVRM0013 TVRM0014 TVRM0015 TVRM0016 TVRM0017 TVRM0018 S3776)

# Single source of truth for the assertion-library version lives in Directory.Build.props.
aa_version="$(sed -n 's/.*<AwesomeAssertionsVersion>\(.*\)<\/AwesomeAssertionsVersion>.*/\1/p' \
  "$dotnet_root/Directory.Build.props")"
[ -n "$aa_version" ] || fail "could not read AwesomeAssertionsVersion from Directory.Build.props"

# Same for xunit, so the generated projects below cannot fall behind the real test projects.
xunit_version="$(sed -n 's/.*<XunitVersion>\(.*\)<\/XunitVersion>.*/\1/p' \
  "$dotnet_root/Directory.Build.props")"
[ -n "$xunit_version" ] || fail "could not read XunitVersion from Directory.Build.props"

sonar_version="$(sed -n 's/.*<SonarAnalyzerCSharpVersion>\(.*\)<\/SonarAnalyzerCSharpVersion>.*/\1/p' \
  "$dotnet_root/Directory.Build.props")"
[ -n "$sonar_version" ] || fail "could not read SonarAnalyzerCSharpVersion from Directory.Build.props"

# Sonar reports S3776 on the method name, so its line is the line of the declaration.
complexity_cs="$dotnet_root/tests/Consumer/CognitiveComplexity.cs"
at_limit_line="$(grep -n 'AtTheLimit(int a)' "$complexity_cs" | cut -d: -f1)"
over_limit_line="$(grep -n 'OverTheLimit(int a)' "$complexity_cs" | cut -d: -f1)"
[ -n "$at_limit_line" ] && [ -n "$over_limit_line" ] \
  || fail "could not find AtTheLimit and OverTheLimit in $complexity_cs"

# Every Sonar diagnostic but S3776 has to be muted, or each becomes a blocking lint finding.
assert_only_s3776() {
  local others
  others="$(grep -oE 'warning S[0-9]+' <<<"$2" | grep -v '^warning S3776$' | sort -u | tr '\n' ' ')" || true
  [ -z "$others" ] || fail "$1: Sonar rules other than S3776 reported: $others"
}

# And for EF Core, which MigrationViolations.cs references so TVRM0010 has a migration to report.
ef_version="$(sed -n 's/.*<EntityFrameworkCoreVersion>\(.*\)<\/EntityFrameworkCoreVersion>.*/\1/p' \
  "$dotnet_root/Directory.Build.props")"
[ -n "$ef_version" ] || fail "could not read EntityFrameworkCoreVersion from Directory.Build.props"

migrations_cs="$dotnet_root/tests/Consumer/Migrations/MigrationViolations.cs"
production_loops_cs="$dotnet_root/tests/Consumer/Migrations/ProductionLoops.cs"

# TVRM0010 and TVRM0014 to TVRM0018 skip test projects, and every consumer below references xunit
# so TVRM0009 has a test project to report in. So, as in tests/Consumer, their violations build in
# a sibling project under the consumer's Migrations/, which the consumer references. Arguments: the
# consumer directory, the sibling's TreatWarningsAsErrors, and any further item for its ItemGroup.
add_migrations_project() {
  mkdir -p "$1/Migrations"
  cp "$migrations_cs" "$production_loops_cs" "$1/Migrations/"
  cat > "$1/Migrations/Migrations.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <Nullable>enable</Nullable>
    <IsPackable>false</IsPackable>
    <TreatWarningsAsErrors>$2</TreatWarningsAsErrors>
    <WarningsAsErrors />
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.EntityFrameworkCore.Relational" Version="$ef_version" />
    ${3:-}
  </ItemGroup>
</Project>
EOF
}

# The consumer's half of that: compile none of the sibling's sources, and reference it.
migrations_reference='<Compile Remove="Migrations/**" />
    <ProjectReference Include="Migrations/Migrations.csproj" />'

# The hook's diagnostics guard expects every DLL and globalconfig staged here to be injected, so
# one an older layout left behind would refuse every commit. Staging has to clear it.
mkdir -p "$artifacts"
touch "$artifacts/Stale.Analyzers.dll" "$artifacts/Stale.globalconfig"

echo "==> Building Tvrmsmith.Analyzers"
dotnet build "$dotnet_root/src/Tvrmsmith.Analyzers/Tvrmsmith.Analyzers.csproj" \
  -c Release --nologo -v quiet

for f in Stale.Analyzers.dll Stale.globalconfig; do
  [ ! -e "$artifacts/$f" ] || fail "staging left $f in $artifacts; the hook's guard would refuse every commit"
done

for f in Tvrmsmith.Analyzers.dll AwesomeAssertions.Analyzers.dll SonarAnalyzer.CSharp.dll \
         Tvrmsmith.Analyzers.globalconfig Tvrmsmith.Sonar.globalconfig \
         Tvrmsmith.Analyzers.Local.props tvrmsmith-scope-changed.sh; do
  [ -f "$artifacts/$f" ] || fail "the build did not stage $f into $artifacts"
done
[ -x "$artifacts/tvrmsmith-scope-changed.sh" ] \
  || fail "tvrmsmith-scope-changed.sh is not executable; scoping would silently do nothing"
echo "    staged: $artifacts"

# The injected props file, exactly as it would live at ~/.config/coding-standards/personal.props.
# The StartsWith condition is what scopes the blast radius; here it scopes to the consumer tree,
# which also means the baseline build below is a genuine control.
cat > "$workdir/personal.props" <<EOF
<Project>
  <Import Project="$artifacts/Tvrmsmith.Analyzers.Local.props"
          Condition="\$(MSBuildProjectDirectory.StartsWith('$dotnet_root/tests/Consumer'))" />
</Project>
EOF

# Changed-file scoping off throughout this script's severity assertions. It is on by default and
# tests/Consumer is a committed, unmodified file in this repository, so with it on the correct
# answer is zero diagnostics — which is indistinguishable from an injection that never arrived.
# Scoping gets its own section at the end, in a repository built for it.
scope_off=-p:TvrmsmithAnalyzersScopeToChanged=false

build_consumer() {
  dotnet build "$consumer" -c Debug --nologo --no-incremental "$scope_off" -v normal 2>&1 || true
}

echo "==> Baseline build (no injection)"
rm -rf "$dotnet_root/tests/Consumer/obj" "$dotnet_root/tests/Consumer/bin" \
  "$dotnet_root/tests/Consumer/Migrations/obj" "$dotnet_root/tests/Consumer/Migrations/bin"
baseline="$(unset CustomAfterMicrosoftCommonProps; build_consumer)"
if grep -qE '\b(FAA[0-9]{4}|TVRM[0-9]{4}|S[0-9]{3,4})\b' <<<"$baseline"; then
  grep -E '\b(FAA[0-9]{4}|TVRM[0-9]{4}|S[0-9]{3,4})\b' <<<"$baseline" | head -5 >&2
  fail "the consumer emitted analyzer diagnostics without injection — the control is not clean"
fi
grep -q 'Build succeeded' <<<"$baseline" || fail "baseline build did not succeed"
echo "    clean: no FAA, TVRM or Sonar diagnostics, build succeeded"

echo "==> Injected build (CustomAfterMicrosoftCommonProps)"
rm -rf "$dotnet_root/tests/Consumer/obj" "$dotnet_root/tests/Consumer/bin" \
  "$dotnet_root/tests/Consumer/Migrations/obj" "$dotnet_root/tests/Consumer/Migrations/bin"
injected="$(CustomAfterMicrosoftCommonProps="$workdir/personal.props" build_consumer)"

for id in "${injected_ids[@]}"; do
  grep -q "warning $id" <<<"$injected" \
    || fail "expected '$id' at severity warning; got: $(grep -oE "(warning|info|error) $id" <<<"$injected" | sort -u | tr '\n' ' ')"
  echo "    $id: warning"
done

grep -qE "CognitiveComplexity\.cs\($over_limit_line,[0-9]+\): warning S3776" <<<"$injected" \
  || fail "S3776 did not report OverTheLimit, which scores 16"
grep -qE "CognitiveComplexity\.cs\($at_limit_line,[0-9]+\): warning S3776" <<<"$injected" \
  && fail "S3776 reported AtTheLimit, which scores 15: the threshold is no longer 15"
echo "    S3776: silent at 15, reports at 16"
assert_only_s3776 "injected build" "$injected"
echo "    no other Sonar rule reported"

# CPM is on in the consumer, and a bare <Analyzer Include> must not trip it.
if grep -qE 'error (NU1008|NU1010)' <<<"$injected"; then
  fail "Central Package Management rejected the injection"
fi
grep -q 'Build succeeded' <<<"$injected" || fail "injected build did not succeed"
echo "    build succeeded, no NU1008/NU1010"

#
# TreatWarningsAsErrors, which most repos set and which is what makes "warning"
# the load-bearing word above.
#
# 58 of the target's 60 build trees set it, so without WarningsNotAsErrors every id this
# package emits arrives as a build error and injection breaks builds that succeeded before it.
# Both halves have to hold, and the second is why this is not just "assert the build passed":
#
#   our ids       demoted back to warning, build succeeds
#   everything else  still fatal — WarningsNotAsErrors is an allowlist, not a switch
#
# One consumer, built twice: once clean, once with a file carrying a plain CS0219.
#
echo "==> TreatWarningsAsErrors=true consumer (bare-DLL injection)"

twae="$workdir/twae"
mkdir -p "$twae"
cp "$dotnet_root/tests/Consumer/SloppyAssertions.cs" \
   "$dotnet_root/tests/Consumer/CustomRuleViolations.cs" "$complexity_cs" "$twae/"
add_migrations_project "$twae" true

cat > "$workdir/personal-twae.props" <<EOF
<Project>
  <Import Project="$artifacts/Tvrmsmith.Analyzers.Local.props"
          Condition="\$(MSBuildProjectDirectory.StartsWith('$twae'))" />
</Project>
EOF

# Mirrors a typical consumer's Directory.Build.props: CPM on, warnings fatal, empty
# WarningsAsErrors, and no reference to either analyzer package.
cat > "$twae/Twae.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <Nullable>enable</Nullable>
    <IsPackable>false</IsPackable>
    <AssemblyName>Twae.Domain</AssemblyName>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <WarningsAsErrors />
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="AwesomeAssertions" Version="$aa_version" />
    <PackageReference Include="xunit" Version="$xunit_version" />
    $migrations_reference
  </ItemGroup>
</Project>
EOF

build_twae() {
  CustomAfterMicrosoftCommonProps="$workdir/personal-twae.props" \
    dotnet build "$twae/Twae.csproj" -c Debug --nologo --no-incremental "$scope_off" -v normal 2>&1 || true
}

twae_clean="$(build_twae)"
for id in "${injected_ids[@]}"; do
  grep -q "warning $id" <<<"$twae_clean" \
    || fail "TreatWarningsAsErrors: expected '$id' at severity warning; got: $(grep -oE "(warning|error) $id" <<<"$twae_clean" | sort -u | tr '\n' ' ')"
done
grep -qE 'error (FAA[0-9]{4}|TVRM[0-9]{4}|S[0-9]+)' <<<"$twae_clean" \
  && fail "TreatWarningsAsErrors: an injected diagnostic became an error — WarningsNotAsErrors did not apply"
grep -q 'Build succeeded' <<<"$twae_clean" \
  || fail "TreatWarningsAsErrors: injection broke a build that has no errors of its own"
echo "    ${#injected_ids[@]} injected diagnostics stayed warnings, build succeeded"

# The allowlist half. CS0219 (assigned but never used) is an ordinary warning the target repo
# would fail on today; it must keep failing with the injection in place, or WarningsNotAsErrors
# has been read as a blanket opt-out.
cat > "$twae/PlainCsWarning.cs" <<'EOF'
namespace Twae;

public static class PlainCsWarning
{
    public static void Method()
    {
        int unused = 1; // CS0219: the variable is assigned but its value is never used
    }
}
EOF

twae_cs="$(build_twae)"
grep -q 'error CS0219' <<<"$twae_cs" \
  || fail "WarningsNotAsErrors leaked: CS0219 should still be fatal, got: $(grep -oE '(warning|error) CS0219' <<<"$twae_cs" | sort -u | tr '\n' ' ')"
grep -q 'warning TVRM0001' <<<"$twae_cs" \
  || fail "TVRM0001 should still report as a warning in the same compilation"
echo "    CS0219 still fatal alongside them — the allowlist is an allowlist"
rm -f "$twae/PlainCsWarning.cs"

#
# Phase 2: the same severities, through the nupkg.
#
# Not the shipping path yet, but the package layout is easy to get subtly wrong in ways that
# only show up at consumption — a dependency with exclude="Analyzers" restores clean and emits
# nothing. So consume it for real from a local feed.
#
echo "==> Packing and consuming the nupkg"

# A unique version per run. NuGet caches by id/version in the global packages folder, so a
# rebuilt 0.1.0 restores as whatever 0.1.0 was the first time it was seen — which would quietly
# verify a stale package.
pkg_version="0.1.0-verify.$(date +%s)"

dotnet pack "$dotnet_root/src/Tvrmsmith.Analyzers/Tvrmsmith.Analyzers.csproj" \
  -c Release --nologo -v quiet -o "$workdir/feed" -p:Version="$pkg_version"

pkgconsumer="$workdir/pkgconsumer"
mkdir -p "$pkgconsumer"
cp "$dotnet_root/tests/Consumer/SloppyAssertions.cs" \
   "$dotnet_root/tests/Consumer/CustomRuleViolations.cs" "$complexity_cs" "$pkgconsumer/"
add_migrations_project "$pkgconsumer" false \
  "<PackageReference Include=\"Tvrmsmith.Analyzers\" Version=\"$pkg_version\" />"

cat > "$pkgconsumer/nuget.config" <<EOF
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="$workdir/feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
</configuration>
EOF

cat > "$pkgconsumer/PkgConsumer.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <Nullable>enable</Nullable>
    <IsPackable>false</IsPackable>
    <AssemblyName>PkgConsumer.Domain</AssemblyName>
    <TreatWarningsAsErrors>false</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="AwesomeAssertions" Version="$aa_version" />
    <PackageReference Include="xunit" Version="$xunit_version" />
    $migrations_reference
    <!-- No PrivateAssets here on purpose: developmentDependency=true in the nuspec should be
         what keeps this from leaking downstream. -->
    <PackageReference Include="Tvrmsmith.Analyzers" Version="$pkg_version" />
  </ItemGroup>
</Project>
EOF

packaged="$(dotnet build "$pkgconsumer/PkgConsumer.csproj" -c Debug --nologo --no-incremental "$scope_off" -v normal 2>&1 || true)"
for id in "${injected_ids[@]}"; do
  grep -q "warning $id" <<<"$packaged" \
    || fail "packaged consumption: expected '$id' at severity warning; got: $(grep -oE "(warning|info|error) $id" <<<"$packaged" | sort -u | tr '\n' ' ')"
  echo "    $id: warning"
done
assert_only_s3776 "packaged consumption" "$packaged"
grep -q 'Build succeeded' <<<"$packaged" || fail "packaged consumer build did not succeed"
echo "    build succeeded, no other Sonar rule reported"

#
# A target that already runs Sonar.
#
# It owns every Sonar rule, S3776 included: ours must stand aside, or every Sonar diagnostic
# reports twice and our Sonar config silences rules the target already relies on. S1186 is one of
# those defaults, and CognitiveComplexity.EmptyBody trips it. The target also sets S3776 to error
# itself, under TreatWarningsAsErrors and in a committed git tree with scoping on, so each way
# ours could weaken it shows: WarningsNotAsErrors would demote it to a warning, the scoping config
# would silence it on an unchanged file, and a second level-0 S3776 key would cancel the target's.
#
echo "==> A target that already runs Sonar (bare-DLL injection)"

ownsonar="$workdir/ownsonar"
mkdir -p "$ownsonar"
cp "$complexity_cs" "$ownsonar/"

cat > "$workdir/personal-ownsonar.props" <<EOF
<Project>
  <Import Project="$artifacts/Tvrmsmith.Analyzers.Local.props"
          Condition="\$(MSBuildProjectDirectory.StartsWith('$ownsonar'))" />
</Project>
EOF

cat > "$ownsonar/OwnSonar.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <Nullable>enable</Nullable>
    <IsPackable>false</IsPackable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="SonarAnalyzer.CSharp" Version="$sonar_version" PrivateAssets="all" />
    <GlobalAnalyzerConfigFiles Include="team.globalconfig" />
  </ItemGroup>
</Project>
EOF

printf 'is_global = true\ndotnet_diagnostic.S3776.severity = error\n' > "$ownsonar/team.globalconfig"
printf 'bin/\nobj/\n' > "$ownsonar/.gitignore"
git -C "$ownsonar" init -q
git -C "$ownsonar" add -A
git -C "$ownsonar" -c user.name=verify -c user.email=verify@localhost -c commit.gpgsign=false \
  commit -qm 'baseline'

own_sonar="$(TVRMSMITH_SCOPE_TTL=0 CustomAfterMicrosoftCommonProps="$workdir/personal-ownsonar.props" \
  dotnet build "$ownsonar/OwnSonar.csproj" -c Debug --nologo --no-incremental -v normal 2>&1 || true)"
grep -qE '/analyzer:[^ ]*SonarAnalyzer\.CSharp\.dll' <<<"$own_sonar" \
  || fail "own-Sonar: no SonarAnalyzer.CSharp.dll reached the compiler at all"
grep -qF "/analyzer:$artifacts/SonarAnalyzer.CSharp.dll" <<<"$own_sonar" \
  && fail "own-Sonar: our SonarAnalyzer.CSharp.dll still reached the compiler alongside the target's"
grep -qE "CognitiveComplexity\.cs\($over_limit_line,[0-9]+\): error S3776" <<<"$own_sonar" \
  || fail "own-Sonar: the target's own S3776 error was demoted, silenced or cancelled"
grep -q 'error S1186' <<<"$own_sonar" || fail "own-Sonar: the target's default Sonar rules were muted"
echo "    ours stood aside: the target's Sonar ran with its defaults and its own S3776 severity"

#
# CA1505 on an EF Core migration.
#
# CA1505 scores a class over all its partial halves, and a migration's generated half holds the
# whole model, so on a large model a one-line migration would report. HandWritten is the control:
# a partial class of the same bulk with no generated half has to keep reporting, or this section
# would pass with CA1505 off.
#
echo "==> CA1505 on a small migration with a large generated half (bare-DLL injection)"

bulky="$workdir/bulky"
mkdir -p "$bulky"

cat > "$workdir/personal-bulky.props" <<EOF
<Project>
  <Import Project="$artifacts/Tvrmsmith.Analyzers.Local.props"
          Condition="\$(MSBuildProjectDirectory.StartsWith('$bulky'))" />
</Project>
EOF

cat > "$bulky/Bulky.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <Nullable>enable</Nullable>
    <IsPackable>false</IsPackable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.EntityFrameworkCore.Relational" Version="$ef_version" />
  </ItemGroup>
</Project>
EOF

# 600 entities leave the score above CA1505's threshold; 1200 take it well below.
model_body() {
  local i
  for ((i = 0; i < 1200; i++)); do
    printf '        modelBuilder.Entity("E%d", b => { b.Property<int>("Id").HasColumnType("INTEGER"); });\n' "$i"
  done
}

cat > "$bulky/20260101000000_AddExtra.cs" <<'EOF'
using Microsoft.EntityFrameworkCore.Migrations;

namespace Bulky.Migrations;

public partial class AddExtra : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("UPDATE T SET Extra = 0");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "Extra", table: "T");
}
EOF
{
  printf '// <auto-generated />\nusing Microsoft.EntityFrameworkCore;\n\nnamespace Bulky.Migrations;\n\n'
  printf 'partial class AddExtra\n{\n    protected override void BuildTargetModel(ModelBuilder modelBuilder)\n    {\n'
  model_body
  printf '    }\n}\n'
} > "$bulky/20260101000000_AddExtra.Designer.cs"

cat > "$bulky/HandWritten.cs" <<'EOF'
namespace Bulky;

public partial class HandWritten
{
    public void Up() => Down();

    public void Down() => Up();
}
EOF
{
  printf 'using Microsoft.EntityFrameworkCore;\n\nnamespace Bulky;\n\n'
  printf 'public partial class HandWritten\n{\n    public void Build(ModelBuilder modelBuilder)\n    {\n'
  model_body
  printf '    }\n}\n'
} > "$bulky/HandWritten.Model.cs"

bulky_build="$(CustomAfterMicrosoftCommonProps="$workdir/personal-bulky.props" \
  dotnet build "$bulky/Bulky.csproj" -c Debug --nologo --no-incremental "$scope_off" -v normal 2>&1 || true)"
grep -q 'Build succeeded' <<<"$bulky_build" || fail "CA1505: the migration project did not build"
grep -q "warning CA1505: 'HandWritten'" <<<"$bulky_build" \
  || fail "CA1505 did not report a hand-written partial class with no generated half"
grep -q "warning CA1505: 'AddExtra'" <<<"$bulky_build" \
  && fail "CA1505 reported a small migration because of its generated half"
grep -qE '_AddExtra\.cs\([0-9,]+\): warning TVRM0010' <<<"$bulky_build" \
  || fail "TVRM0010 did not report the raw SQL in the migration CA1505 is suppressed on"
echo "    migration: no CA1505, TVRM0010 still reports; hand-written partial class: CA1505 reports"

#
# Changed-file scoping.
#
# A throwaway git repository holding the five violation files, all committed, and then four of
# them modified. The files carry disjoint id sets (SloppyAssertions.cs the FAA ones,
# CustomRuleViolations.cs, MigrationViolations.cs and ProductionLoops.cs the TVRM ones,
# CognitiveComplexity.cs S3776), so "scoped correctly" and "suppressed everything" are
# distinguishable, which is the failure this section exists to catch. S3776 reaches the scoping script by a different route than the
# generated ids, so it is checked on its own.
#
echo "==> Changed-file scoping"

scoped="$workdir/scoped"
mkdir -p "$scoped"
cp "$dotnet_root/tests/Consumer/SloppyAssertions.cs" \
   "$dotnet_root/tests/Consumer/CustomRuleViolations.cs" "$complexity_cs" "$scoped/"
add_migrations_project "$scoped" false

cat > "$workdir/personal-scoped.props" <<EOF
<Project>
  <Import Project="$artifacts/Tvrmsmith.Analyzers.Local.props"
          Condition="\$(MSBuildProjectDirectory.StartsWith('$scoped'))" />
</Project>
EOF

cat > "$scoped/Scoped.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <Nullable>enable</Nullable>
    <IsPackable>false</IsPackable>
    <AssemblyName>Scoped.Domain</AssemblyName>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="AwesomeAssertions" Version="$aa_version" />
    <PackageReference Include="xunit" Version="$xunit_version" />
    $migrations_reference
  </ItemGroup>
</Project>
EOF

printf 'bin/\nobj/\n' > "$scoped/.gitignore"
git -C "$scoped" init -q
git -C "$scoped" add -A
# commit.gpgsign=false: a throwaway repo has no reason to sign, and inheriting a global signing
# config makes this gate fail whenever the developer's key agent is locked.
git -C "$scoped" -c user.name=verify -c user.email=verify@localhost -c commit.gpgsign=false \
  commit -qm 'baseline'

# TVRMSMITH_SCOPE_TTL=0 because these builds run back to back and the generated config is
# normally reused for 30 seconds — without it the second build would read the first one's.
# An environment variable and not -p:, because Exec does not export global properties.
build_scoped() {
  TVRMSMITH_SCOPE_TTL=0 CustomAfterMicrosoftCommonProps="$workdir/personal-scoped.props" \
    dotnet build "$scoped/Scoped.csproj" -c Debug --nologo --no-incremental "$@" -v normal 2>&1 || true
}

clean_tree="$(build_scoped)"
if grep -qE ': warning (FAA[0-9]{4}|TVRM[0-9]{4}|S3776)' <<<"$clean_tree"; then
  grep -E ': warning (FAA[0-9]{4}|TVRM[0-9]{4}|S3776)' <<<"$clean_tree" | head -5 >&2
  fail "nothing is modified, so every injected id should be suppressed"
fi
grep -q 'Build succeeded' <<<"$clean_tree" || fail "scoped build of a clean tree did not succeed"
echo "    clean tree: no injected diagnostics"

printf '\n// touched\n' >> "$scoped/CustomRuleViolations.cs"
printf '\n// touched\n' >> "$scoped/CognitiveComplexity.cs"
printf '\n// touched\n' >> "$scoped/Migrations/MigrationViolations.cs"
printf '\n// touched\n' >> "$scoped/Migrations/ProductionLoops.cs"
one_changed="$(build_scoped)"
grep -q 'warning TVRM0001' <<<"$one_changed" \
  || fail "the modified file's diagnostics were suppressed too — scoping suppressed everything"
grep -qE "CognitiveComplexity\.cs\($over_limit_line,[0-9]+\): warning S3776" <<<"$one_changed" \
  || fail "the modified file's S3776 was suppressed"
# TVRM0009 and every rule after it ignore the config's severity lines, so each reports here only
# if the script's changed-file mark reaches ChangedFileScope.
for id in TVRM0009 TVRM0010 TVRM0011 TVRM0012 TVRM0013 TVRM0014 TVRM0015 TVRM0016 TVRM0017 TVRM0018; do
  grep -q "warning $id" <<<"$one_changed" \
    || fail "$id did not report on the modified file, so the scope script's mark never reached ChangedFileScope"
done
if grep -q 'warning FAA' <<<"$one_changed"; then
  fail "an unmodified file still reported: $(grep -oE 'warning FAA[0-9]{4}' <<<"$one_changed" | sort -u | tr '\n' ' ')"
fi
echo "    four files modified: their ids (S3776 included) report, the other file's do not"

# The escape hatch, on the same tree: the whole standing backlog is still one flag away.
both="$(build_scoped -p:TvrmsmithAnalyzersScopeToChanged=false)"
grep -q 'warning FAA0001' <<<"$both" \
  || fail "TvrmsmithAnalyzersScopeToChanged=false did not restore the unmodified file's diagnostics"
echo "    scoping off: the unmodified file reports again"

printf '\nPASS: curated severities, every custom analyzer and S3776 at 15 apply through both the bare-DLL path and the nupkg, scoped to changed files, stand aside for a target that runs its own Sonar, and leave a small migration free of CA1505.\n'
