using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Tvrmsmith.Analyzers;

/// <summary>
/// Suppresses CA1505 on the class of an EF Core migration that has a generated half.
/// </summary>
/// <remarks>
/// CA1505 scores a class over all its partial declarations and reports on the hand-editable one.
/// EF Core writes the whole model into the generated half's <c>BuildTargetModel</c>, so on a large
/// model even a one-column migration reports, with nothing in the reported file to simplify. The
/// report on a single member is kept: its score comes from that member alone.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MigrationMaintainabilitySuppressor : DiagnosticSuppressor
{
    private static readonly SuppressionDescriptor GeneratedHalf = new(
        id: "TVRMSPR001",
        suppressedDiagnosticId: "CA1505",
        justification: "The score of an EF Core migration class includes its generated half, which holds the whole model.");

    /// <inheritdoc />
    public override ImmutableArray<SuppressionDescriptor> SupportedSuppressions { get; } =
        ImmutableArray.Create(GeneratedHalf);

    /// <inheritdoc />
    public override void ReportSuppressions(SuppressionAnalysisContext context)
    {
        if (context.Compilation.GetTypeByMetadataName("Microsoft.EntityFrameworkCore.Migrations.Migration") is not { } migration)
        {
            return;
        }

        foreach (var diagnostic in context.ReportedDiagnostics)
        {
            if (ReportedClass(diagnostic, context) is { } type
                && SubtypeTestScope.DerivesFrom(type, migration)
                && type.DeclaringSyntaxReferences.Any(half => half.SyntaxTree.FilePath.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase)))
            {
                context.ReportSuppression(Suppression.Create(GeneratedHalf, diagnostic));
            }
        }
    }

    private static INamedTypeSymbol? ReportedClass(Diagnostic diagnostic, SuppressionAnalysisContext context) =>
        diagnostic.Location.SourceTree is { } tree
        && tree.GetRoot(context.CancellationToken).FindNode(diagnostic.Location.SourceSpan) is ClassDeclarationSyntax declaration
            ? context.GetSemanticModel(tree).GetDeclaredSymbol(declaration, context.CancellationToken) as INamedTypeSymbol
            : null;
}
