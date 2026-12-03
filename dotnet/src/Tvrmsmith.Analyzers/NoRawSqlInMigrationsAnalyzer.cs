using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Tvrmsmith.Analyzers;

/// <summary>
/// TVRM0009 <c>no-raw-sql-in-migrations</c>. Raw SQL handed to an EF Core migration, in any of
/// the ways C# can hand it over.
/// </summary>
/// <remarks>
/// <para>
/// Raw SQL in a migration escapes the model, so nothing about it is reviewed the way a model
/// change is. Every raw statement a migration runs is a <c>SqlOperation</c>, and source can only
/// produce one of those two ways: call <c>MigrationBuilder.Sql</c>, or construct the operation
/// itself and add it to <c>MigrationBuilder.Operations</c>. Reporting both, plus a
/// <c>Sql</c> method group and any override of <c>Sql</c>, is what makes the rule about the
/// concept rather than one spelling of it.
/// </para>
/// <para>
/// The report lands where the SQL is written, not where a migration class is declared. A helper
/// extension that wraps <c>Sql</c> reports once inside the helper, which is where its waiver
/// belongs, and its callers stay silent.
/// </para>
/// <para>
/// Generated code is analyzed too. A migration is scaffolded and then edited by hand, so an
/// <c>&lt;auto-generated&gt;</c> header is no evidence the SQL in it was generated, and skipping
/// it would let one header line hide the SQL from the rule.
/// </para>
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NoRawSqlInMigrationsAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(Descriptors.NoRawSqlInMigrations);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(
            GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (RawSqlEntryPoints.In(start.Compilation) is not { } entryPoints)
            {
                return;
            }

            start.RegisterOperationAction(
                operation => ReportIf(entryPoints.IsSqlMethod(((IInvocationOperation)operation.Operation).TargetMethod), operation),
                OperationKind.Invocation);
            start.RegisterOperationAction(
                operation => ReportIf(entryPoints.IsSqlMethod(((IMethodReferenceOperation)operation.Operation).Method), operation),
                OperationKind.MethodReference);
            start.RegisterOperationAction(
                operation => ReportIf(entryPoints.IsSqlOperation(operation.Operation.Type), operation),
                OperationKind.ObjectCreation);
        });
    }

    private static void ReportIf(bool isRawSql, OperationAnalysisContext context)
    {
        if (isRawSql)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.NoRawSqlInMigrations, context.Operation.Syntax.GetLocation()));
        }
    }

    /// <summary>
    /// The EF Core symbols that hand raw SQL to a migration. This is the rule's whole scope:
    /// widening or narrowing what TVRM0009 reports is an edit here and nowhere else.
    /// </summary>
    private sealed class RawSqlEntryPoints
    {
        private readonly ImmutableArray<IMethodSymbol> _sqlMethods;
        private readonly INamedTypeSymbol _sqlOperation;

        private RawSqlEntryPoints(ImmutableArray<IMethodSymbol> sqlMethods, INamedTypeSymbol sqlOperation)
        {
            _sqlMethods = sqlMethods;
            _sqlOperation = sqlOperation;
        }

        /// <summary>
        /// The entry points as <paramref name="compilation"/> binds them, or <see langword="null"/>
        /// when it does not reference EF Core's relational migrations, so a project without EF
        /// registers no per-operation work at all.
        /// </summary>
        public static RawSqlEntryPoints? In(Compilation compilation)
        {
            var migrationBuilder = compilation.GetTypeByMetadataName("Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder");
            var sqlOperation = compilation.GetTypeByMetadataName("Microsoft.EntityFrameworkCore.Migrations.Operations.SqlOperation");
            if (migrationBuilder is null || sqlOperation is null)
            {
                return null;
            }

            return new RawSqlEntryPoints(
                migrationBuilder.GetMembers("Sql").OfType<IMethodSymbol>().ToImmutableArray(),
                sqlOperation);
        }

        /// <summary>
        /// Whether <paramref name="method"/> is <c>MigrationBuilder.Sql</c> or an override of it,
        /// so a <c>MigrationBuilder</c> subclass cannot route the same call past the rule.
        /// </summary>
        public bool IsSqlMethod(IMethodSymbol method)
        {
            for (IMethodSymbol? current = method.OriginalDefinition; current is not null; current = current.OverriddenMethod)
            {
                if (_sqlMethods.Contains(current, SymbolEqualityComparer.Default))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Whether <paramref name="type"/> is <c>SqlOperation</c> or derives from it.</summary>
        public bool IsSqlOperation(ITypeSymbol? type)
        {
            for (var current = type; current is not null; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(current, _sqlOperation))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
