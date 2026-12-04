using System;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Tvrmsmith.Analyzers;

/// <summary>
/// Decides whether a rule tagged <see cref="WellKnownDiagnosticTags.NotConfigurable"/> reports in
/// a syntax tree, so changed-files scoping still applies to it.
/// </summary>
/// <remarks>
/// <para>
/// A <c>NotConfigurable</c> descriptor ignores every severity entry, so the
/// <c>severity = none</c> lines <c>tvrmsmith-scope-changed.sh</c> writes cannot scope it. The
/// script also marks the scope active and each changed file, and this reads those marks. Every
/// analyzer that reports a <c>NotConfigurable</c> descriptor must call <see cref="Reports"/>
/// before each <c>ReportDiagnostic</c>.
/// </para>
/// <para>
/// A mark only silences an unchanged file when <c>TvrmsmithAnalyzersScopeToChanged</c> is
/// <c>true</c>. The pre-commit hook passes it as a global <c>false</c> and refuses the commit when a
/// project takes it back, so marks written by hand in a target repo silence nothing the hook builds.
/// </para>
/// </remarks>
internal static class ChangedFileScope
{
    /// <summary>The MSBuild property, exposed through <c>CompilerVisibleProperty</c>.</summary>
    public const string ScopeToChangedKey = "build_property.TvrmsmithAnalyzersScopeToChanged";

    /// <summary>The global key the scope script writes when it scoped the build.</summary>
    public const string ScopeActiveKey = "tvrmsmith_scope_active";

    /// <summary>The per-file key the scope script writes in each changed file's section.</summary>
    public const string ChangedFileKey = "tvrmsmith_changed_file";

    /// <summary>
    /// Returns <see langword="false"/> only when scoping is on, the scope script ran, and
    /// <paramref name="tree"/> is not one of the changed files.
    /// </summary>
    public static bool Reports(AnalyzerOptions options, SyntaxTree tree)
    {
        var provider = options.AnalyzerConfigOptionsProvider;
        var global = provider.GlobalOptions;
        return !IsTrue(global, ScopeToChangedKey)
            || !IsTrue(global, ScopeActiveKey)
            || IsTrue(provider.GetOptions(tree), ChangedFileKey);
    }

    private static bool IsTrue(AnalyzerConfigOptions options, string key) =>
        options.TryGetValue(key, out var value)
        && string.Equals(value.Trim(), "true", StringComparison.OrdinalIgnoreCase);
}
