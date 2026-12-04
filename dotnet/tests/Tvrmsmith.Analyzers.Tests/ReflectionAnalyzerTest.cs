using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;

namespace Tvrmsmith.Analyzers.Tests;

/// <summary>
/// Runs <see cref="NoReflectionMemberWriteAnalyzer"/> over a snippet compiled against .NET 8, where
/// every reflection API the rule binds to exists.
/// </summary>
/// <remarks>
/// Unless told otherwise, the compilation references xunit, which makes it a test project, so
/// <see cref="Fires"/> and <see cref="Silent"/> exercise the forms and <see cref="InAssembly"/>
/// exercises recognition.
/// </remarks>
internal static class ReflectionAnalyzerTest
{
    private const string Preamble = """
        #nullable enable
        using System;
        using System.ComponentModel;
        using System.Linq.Expressions;
        using System.Reflection;
        using System.Reflection.Emit;
        using System.Runtime.CompilerServices;
        using System.Runtime.Serialization;

        """;

    private static readonly string XunitVersion = Assembly.GetExecutingAssembly()
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "XunitVersion")
        .Value!;

    /// <summary>Asserts the analyzer stays silent on a near-miss snippet.</summary>
    public static Task Silent(string source) => Fires(source);

    /// <summary>
    /// Asserts the analyzer produces exactly <paramref name="expected"/> in a recognised test
    /// project.
    /// </summary>
    public static Task Fires(string source, params DiagnosticResult[] expected) =>
        Run(new Test(), source, expected);

    /// <summary>
    /// Asserts the analyzer produces exactly <paramref name="expected"/> in a compilation named
    /// <paramref name="assemblyName"/>, with or without a reference to xunit.
    /// </summary>
    public static Task InAssembly(
        string assemblyName, bool referencesXunit, string source, params DiagnosticResult[] expected)
    {
        var test = new Test(referencesXunit);
        test.SolutionTransforms.Add((solution, projectId) => solution.WithProjectAssemblyName(projectId, assemblyName));
        return Run(test, source, expected);
    }

    /// <summary>
    /// Asserts the analyzer produces exactly <paramref name="expected"/> under a global analyzer
    /// config whose body is <paramref name="globalConfig"/>. The snippet is <c>/0/Test0.cs</c>.
    /// </summary>
    public static Task UnderGlobalConfig(string globalConfig, string source, params DiagnosticResult[] expected)
    {
        var test = new Test();
        test.TestState.AnalyzerConfigFiles.Add(("/.globalconfig", "is_global = true\n" + globalConfig));
        return Run(test, source, expected);
    }

    private static Task Run(Test test, string source, DiagnosticResult[] expected)
    {
        test.TestCode = Preamble + source;
        test.ExpectedDiagnostics.AddRange(expected);
        return test.RunAsync(CancellationToken.None);
    }

    private sealed class Test : CSharpAnalyzerTest<NoReflectionMemberWriteAnalyzer, DefaultVerifier>
    {
        public Test(bool referencesXunit = true)
        {
            ReferenceAssemblies = referencesXunit
                ? ReferenceAssemblies.Net.Net80.AddPackages([new PackageIdentity("xunit", XunitVersion)])
                : ReferenceAssemblies.Net.Net80;
        }
    }
}
