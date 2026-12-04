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
/// to this file alone.
/// </para>
/// <para>
/// A compilation is a test project when it references a test framework assembly in
/// <see cref="FrameworkAssemblies"/>, which is what lets it hold tests, whatever it is named. Its
/// name does not count: the shared builder and support libraries tests lean on, such as
/// <c>Acme.TestSupport</c> or <c>Acme.Testing</c>, reference no framework, and they are where a
/// test-only rule sends the code it refuses in a test.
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

    internal static bool IsTestProject(Compilation compilation) =>
        compilation.ReferencedAssemblyNames.Any(reference =>
            FrameworkAssemblies.Contains(reference.Name, StringComparer.OrdinalIgnoreCase));
}
