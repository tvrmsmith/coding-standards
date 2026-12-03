using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Tvrmsmith.Analyzers;

/// <summary>
/// Decides whether a compilation is a test project, for the rules that apply only there.
/// </summary>
/// <remarks>
/// <para>
/// This is the one place test-project scope is decided, so tightening or widening it is an edit
/// to this file alone. A compilation is a test project when either half holds.
/// </para>
/// <para>
/// It references a test framework assembly in <see cref="FrameworkAssemblies"/>. That is what
/// makes a project a test project in practice, whatever it is named.
/// </para>
/// <para>
/// Or its assembly name has a test-named segment (<see cref="IsTestAssemblyName"/>). That half
/// catches the shared fixture and builder libraries tests lean on, which reference no framework.
/// It is case-sensitive, and a segment that starts with <c>Test</c> needs an uppercase letter or
/// a digit next, so <c>Testimonials</c>, <c>Contest</c> and <c>Latest</c> stay out.
/// </para>
/// </remarks>
internal static class TestProjectRecognition
{
    /// <summary>
    /// Assembly names of the test frameworks: xunit v2 and v3, NUnit, MSTest and TUnit. Compared
    /// ignoring case.
    /// </summary>
    internal static readonly ImmutableArray<string> FrameworkAssemblies = ImmutableArray.Create(
        "xunit.core",
        "xunit.v3.core",
        "nunit.framework",
        "Microsoft.VisualStudio.TestPlatform.TestFramework",
        "TUnit.Core");

    private static readonly ImmutableArray<string> TestSuffixes = ImmutableArray.Create("Test", "Tests", "Testing");

    private const string TestPrefix = "Test";

    internal static bool IsTestProject(Compilation compilation) =>
        ReferencesTestFramework(compilation) || IsTestAssemblyName(compilation.AssemblyName);

    /// <summary>
    /// Whether any <c>.</c>-separated segment of <paramref name="assemblyName"/> ends with
    /// <c>Test</c>, <c>Tests</c> or <c>Testing</c>, or is <c>Test</c> followed by nothing, an
    /// uppercase ASCII letter or a digit.
    /// </summary>
    internal static bool IsTestAssemblyName(string? assemblyName) =>
        assemblyName is not null && assemblyName.Split('.').Any(IsTestSegment);

    private static bool ReferencesTestFramework(Compilation compilation) =>
        compilation.ReferencedAssemblyNames.Any(reference =>
            FrameworkAssemblies.Contains(reference.Name, StringComparer.OrdinalIgnoreCase));

    private static bool IsTestSegment(string segment) =>
        TestSuffixes.Any(suffix => segment.EndsWith(suffix, StringComparison.Ordinal))
        || StartsWithTestWord(segment);

    private static bool StartsWithTestWord(string segment) =>
        segment.Length > TestPrefix.Length
        && segment.StartsWith(TestPrefix, StringComparison.Ordinal)
        && segment[TestPrefix.Length] is >= 'A' and <= 'Z' or >= '0' and <= '9';
}
