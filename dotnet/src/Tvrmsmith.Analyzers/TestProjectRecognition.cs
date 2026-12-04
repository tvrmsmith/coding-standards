using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Tvrmsmith.Analyzers;

/// <summary>
/// Decides whether a compilation is a test project, and whether an assembly name is a test name,
/// for the rules that scope by either.
/// </summary>
/// <remarks>
/// <para>
/// This is the one place both are decided, so tightening or widening either is an edit to this
/// file alone.
/// </para>
/// <para>
/// A compilation is a test project when it references a test framework assembly in
/// <see cref="FrameworkAssemblies"/>, or its assembly name is a test name. The name half keeps the
/// shared builder and support libraries tests lean on, such as <c>Acme.TestSupport</c> or
/// <c>Acme.Testing</c>, in scope: they reference no framework, and without it a test-only rule
/// would send the code it refuses in a test one project over.
/// </para>
/// <para>
/// An assembly name is a test name when a <c>.</c>-separated segment is test-named
/// (<see cref="IsTestAssemblyName"/>), which also keeps test assemblies such as
/// <c>Acme.Domain.Tests</c> out of a rule scoped by name. It is case-sensitive, and a segment that starts with <c>Test</c>
/// needs an uppercase letter or a digit next, so <c>Testimonials</c>, <c>Contest</c> and
/// <c>Latest</c> stay out.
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
        compilation.ReferencedAssemblyNames.Any(reference =>
            FrameworkAssemblies.Contains(reference.Name, StringComparer.OrdinalIgnoreCase))
        || IsTestAssemblyName(compilation.AssemblyName);

    /// <summary>
    /// Whether any <c>.</c>-separated segment of <paramref name="assemblyName"/> ends with
    /// <c>Test</c>, <c>Tests</c> or <c>Testing</c>, or is <c>Test</c> followed by nothing, an
    /// uppercase ASCII letter or a digit.
    /// </summary>
    internal static bool IsTestAssemblyName(string? assemblyName) =>
        assemblyName is not null && assemblyName.Split('.').Any(IsTestSegment);

    private static bool IsTestSegment(string segment) =>
        TestSuffixes.Any(suffix => segment.EndsWith(suffix, StringComparison.Ordinal))
        || StartsWithTestWord(segment);

    private static bool StartsWithTestWord(string segment) =>
        segment.Length > TestPrefix.Length
        && segment.StartsWith(TestPrefix, StringComparison.Ordinal)
        && segment[TestPrefix.Length] is >= 'A' and <= 'Z' or >= '0' and <= '9';
}
