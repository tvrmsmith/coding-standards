using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Tvrmsmith.Analyzers;

/// <summary>
/// TVRM0010 <c>no-raw-sql-in-migrations</c>. Raw SQL handed to an EF Core migration, in any of
/// the ways C# can hand it over.
/// </summary>
/// <remarks>
/// <para>
/// Raw SQL in a migration escapes the model, so nothing about it is reviewed the way a model
/// change is. Every raw statement a migration runs is a <c>SqlOperation</c>, and source that
/// names it can produce one two ways: call <c>MigrationBuilder.Sql</c>, or construct the operation
/// itself and add it to <c>MigrationBuilder.Operations</c>. Reporting both in every binding C#
/// gives them (an override, a method group, a late-bound <c>dynamic</c> call, <c>new T()</c> on a
/// type parameter constrained to <c>SqlOperation</c>) is what makes the rule about the concept
/// rather than one spelling of it. Reflection is the one route left open: a member or type named
/// by a string at run time has no symbol for an analyzer to see.
/// </para>
/// <para>
/// Only SQL the EF model could express is reported. Where the source states the text as a
/// constant, the <c>sql</c> argument of a <c>Sql</c> call or the <c>Sql</c> a <c>new SqlOperation</c>
/// initializer sets, <see cref="MigrationSqlStatements"/> classifies it, and text holding only
/// statements with no EF API stays silent. Every other form reports, because its text cannot be
/// read. So does setting <c>Sql</c> on an operation that already exists, classified the same way
/// when it assigns a constant, so a classified construction cannot be given other text later. Test projects are skipped: a <c>Sql</c> call there stubs or verifies the builder, and runs
/// no migration.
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
            if (TestProjectRecognition.IsTestProject(start.Compilation)
                || RawSqlEntryPoints.In(start.Compilation) is not { } entryPoints)
            {
                return;
            }

            start.RegisterOperationAction(
                operation =>
                {
                    var invocation = (IInvocationOperation)operation.Operation;
                    ReportIf(entryPoints.IsSqlMethod(invocation.TargetMethod), RawSqlEntryPoints.StatedSql(invocation), operation);
                },
                OperationKind.Invocation);
            start.RegisterOperationAction(
                operation => ReportIf(entryPoints.IsSqlMethod(((IMethodReferenceOperation)operation.Operation).Method), statedSql: null, operation),
                OperationKind.MethodReference);
            start.RegisterOperationAction(
                operation => ReportIf(entryPoints.IsLateBoundSqlCall((IDynamicInvocationOperation)operation.Operation), statedSql: null, operation),
                OperationKind.DynamicInvocation);
            start.RegisterOperationAction(
                operation => ReportIf(entryPoints.IsSqlOperation(operation.Operation.Type), entryPoints.StatedSql(operation.Operation), operation),
                OperationKind.ObjectCreation,
                OperationKind.DynamicObjectCreation,
                OperationKind.TypeParameterObjectCreation);
            start.RegisterOperationAction(
                operation => ReportIf(entryPoints.SetsSql((IPropertyReferenceOperation)operation.Operation, out var statedSql), statedSql, operation),
                OperationKind.PropertyReference);
        });
    }

    /// <summary>
    /// Reports raw SQL unless <paramref name="statedSql"/>, the text when the source states it as
    /// a constant, holds only statements with no EF API. Text it cannot read reports.
    /// </summary>
    private static void ReportIf(bool isRawSql, string? statedSql, OperationAnalysisContext context)
    {
        if (isRawSql
            && (statedSql is null || MigrationSqlStatements.ModelCouldExpress(statedSql))
            && ChangedFileScope.Reports(context.Options, context.Operation.Syntax.SyntaxTree))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.NoRawSqlInMigrations, context.Operation.Syntax.GetLocation()));
        }
    }

    /// <summary>
    /// The EF Core symbols that hand raw SQL to a migration, and where each states its text. Which
    /// symbols count is decided here; which statements count is decided in
    /// <see cref="MigrationSqlStatements"/>.
    /// </summary>
    private sealed class RawSqlEntryPoints
    {
        private const string SqlMethodName = "Sql";
        private const string SqlPropertyName = "Sql";

        private readonly INamedTypeSymbol _migrationBuilder;
        private readonly ImmutableArray<IMethodSymbol> _sqlMethods;
        private readonly INamedTypeSymbol _sqlOperation;
        private readonly IPropertySymbol? _sqlProperty;

        private RawSqlEntryPoints(INamedTypeSymbol migrationBuilder, INamedTypeSymbol sqlOperation)
        {
            _migrationBuilder = migrationBuilder;
            _sqlMethods = migrationBuilder.GetMembers(SqlMethodName).OfType<IMethodSymbol>().ToImmutableArray();
            _sqlOperation = sqlOperation;
            _sqlProperty = sqlOperation.GetMembers(SqlPropertyName).OfType<IPropertySymbol>().FirstOrDefault();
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

            return new RawSqlEntryPoints(migrationBuilder, sqlOperation);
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

        /// <summary>
        /// Whether <paramref name="invocation"/> is a late-bound call to <c>Sql</c> that can bind
        /// to <c>MigrationBuilder.Sql</c> at run time: its receiver is <c>dynamic</c> or a
        /// <c>MigrationBuilder</c>, the latter when an argument is <c>dynamic</c>.
        /// </summary>
        public bool IsLateBoundSqlCall(IDynamicInvocationOperation invocation) =>
            invocation.Operation is IDynamicMemberReferenceOperation { MemberName: SqlMethodName } member
            && member.Instance?.Type is { } receiver
            && (receiver.TypeKind == TypeKind.Dynamic || IsOrDerivesFrom(receiver, _migrationBuilder));

        /// <summary>
        /// Whether <paramref name="type"/> is <c>SqlOperation</c>, derives from it, or is a type
        /// parameter constrained to one of those.
        /// </summary>
        public bool IsSqlOperation(ITypeSymbol? type) => IsOrDerivesFrom(type, _sqlOperation);

        /// <summary>
        /// The constant text passed as the <c>sql</c> argument of a <c>Sql</c> call, or
        /// <see langword="null"/> when it is not a constant.
        /// </summary>
        public static string? StatedSql(IInvocationOperation invocation) =>
            ConstantString(invocation.Arguments.FirstOrDefault(argument => argument.Parameter?.Ordinal == 0)?.Value);

        /// <summary>
        /// The constant text the object initializer of a <c>new SqlOperation</c> assigns to
        /// <c>Sql</c>, or <see langword="null"/>. A derived type can override <c>Sql</c> or set it
        /// in a constructor, so only <c>SqlOperation</c> itself is read.
        /// </summary>
        public string? StatedSql(IOperation creation) =>
            creation is IObjectCreationOperation { Initializer: { } initializer } objectCreation
            && SymbolEqualityComparer.Default.Equals(objectCreation.Type, _sqlOperation)
                ? ConstantString(initializer.Initializers
                    .OfType<ISimpleAssignmentOperation>()
                    .LastOrDefault(assignment => assignment.Target is IPropertyReferenceOperation { Property.Name: SqlPropertyName })
                    ?.Value)
                : null;

        /// <summary>
        /// Whether <paramref name="reference"/> sets <c>SqlOperation.Sql</c>, or an override of it,
        /// on an operation that already exists, with <paramref name="statedSql"/> the constant text a
        /// plain assignment sets. Setting it in the initializer of the operation's own construction
        /// is read there instead, so a construction cannot be classified on text a later assignment
        /// replaces.
        /// </summary>
        public bool SetsSql(IPropertyReferenceOperation reference, out string? statedSql)
        {
            statedSql = null;
            if (!IsSqlProperty(reference.Property))
            {
                return false;
            }

            switch (reference.Parent)
            {
                case ISimpleAssignmentOperation assignment when assignment.Target == reference:
                    if (assignment.Parent is IObjectOrCollectionInitializerOperation
                        {
                            Parent: IObjectCreationOperation or ITypeParameterObjectCreationOperation or IDynamicObjectCreationOperation,
                        })
                    {
                        return false;
                    }

                    statedSql = ConstantString(assignment.Value);
                    return true;
                case IAssignmentOperation assignment:
                    return assignment.Target == reference;
                default:
                    return IsDeconstructionTarget(reference);
            }
        }

        private bool IsSqlProperty(IPropertySymbol property)
        {
            for (IPropertySymbol? current = property.OriginalDefinition; current is not null; current = current.OverriddenProperty)
            {
                if (SymbolEqualityComparer.Default.Equals(current, _sqlProperty))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsDeconstructionTarget(IOperation reference)
        {
            var tuple = reference;
            while (tuple.Parent is ITupleOperation parent)
            {
                tuple = parent;
            }

            return tuple.Parent is IDeconstructionAssignmentOperation deconstruction && deconstruction.Target == tuple;
        }

        private static string? ConstantString(IOperation? value) =>
            value?.ConstantValue is { HasValue: true, Value: string text } ? text : null;

        private static bool IsOrDerivesFrom(ITypeSymbol? type, INamedTypeSymbol target)
        {
            if (type is ITypeParameterSymbol typeParameter)
            {
                return typeParameter.ConstraintTypes.Any(constraint => IsOrDerivesFrom(constraint, target));
            }

            for (var current = type; current is not null; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(current, target))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
