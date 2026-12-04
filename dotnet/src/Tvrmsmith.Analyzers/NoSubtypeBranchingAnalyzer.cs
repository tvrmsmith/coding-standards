using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Tvrmsmith.Analyzers;

/// <summary>
/// TVRM0011 <c>no-subtype-branching</c>: reports a test of which subtype a value is, when
/// <see cref="SubtypeTestScope"/> puts the hierarchy in scope.
/// </summary>
/// <remarks>
/// <para>
/// Written against the concept rather than one syntax. Every way C# asks "is this value one of my
/// subtypes" is recognised: a type, declaration or recursive pattern wherever it appears (an
/// <c>is</c>, a <c>switch</c> statement or expression, under <c>not</c>, nested in a property
/// pattern), <c>is</c> with a type, <c>as</c>, <c>OfType&lt;T&gt;()</c>,
/// <c>GetType() == typeof(T)</c> and <c>!=</c>, and the reflection checks
/// <c>IsAssignableFrom</c>, <c>IsInstanceOfType</c> and <c>IsSubclassOf</c>.
/// </para>
/// <para>
/// A cast with no test is not reported: it asserts the subtype rather than branching on it.
/// Generated code is skipped by Roslyn through <see cref="GeneratedCodeAnalysisFlags.None"/>.
/// </para>
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NoSubtypeBranchingAnalyzer : DiagnosticAnalyzer
{
    private static readonly SymbolDisplayFormat TypeName = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(Descriptors.NoSubtypeBranching);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var systemType = start.Compilation.GetTypeByMetadataName("System.Type");

            start.RegisterOperationAction(
                AnalyzePattern,
                OperationKind.TypePattern,
                OperationKind.DeclarationPattern,
                OperationKind.RecursivePattern);
            start.RegisterOperationAction(AnalyzeIsType, OperationKind.IsType);
            start.RegisterOperationAction(AnalyzeConversion, OperationKind.Conversion);
            start.RegisterOperationAction(AnalyzeTypeEquality, OperationKind.Binary);
            start.RegisterOperationAction(
                operation => AnalyzeInvocation(operation, systemType),
                OperationKind.Invocation);
        });
    }

    private static void AnalyzePattern(OperationAnalysisContext context)
    {
        var pattern = (IPatternOperation)context.Operation;
        var matched = pattern switch
        {
            ITypePatternOperation type => type.MatchedType,
            IDeclarationPatternOperation declaration => declaration.MatchedType,
            IRecursivePatternOperation recursive => recursive.MatchedType,
            _ => null,
        };

        Report(context, pattern.InputType, matched);
    }

    private static void AnalyzeIsType(OperationAnalysisContext context)
    {
        var isType = (IIsTypeOperation)context.Operation;
        Report(context, StaticType(isType.ValueOperand), isType.TypeOperand);
    }

    private static void AnalyzeConversion(OperationAnalysisContext context)
    {
        var conversion = (IConversionOperation)context.Operation;
        if (conversion.IsTryCast)
        {
            Report(context, StaticType(conversion.Operand), conversion.Type);
        }
    }

    /// <summary><c>x.GetType() == typeof(T)</c> and <c>!=</c>, either way round.</summary>
    private static void AnalyzeTypeEquality(OperationAnalysisContext context)
    {
        var binary = (IBinaryOperation)context.Operation;
        if (binary.OperatorKind is not (BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals))
        {
            return;
        }

        var (getType, typeOf) = (Unwrap(binary.LeftOperand), Unwrap(binary.RightOperand)) switch
        {
            (IInvocationOperation left, ITypeOfOperation right) => (left, right),
            (ITypeOfOperation left, IInvocationOperation right) => (right, left),
            _ => (null, null),
        };

        if (getType is not null && typeOf is not null && IsGetType(getType))
        {
            Report(context, StaticType(getType.Instance), typeOf.TypeOperand);
        }
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context, INamedTypeSymbol? systemType)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var method = invocation.TargetMethod;

        if (method.Name == "OfType" && IsLinq(method.ContainingType) && method.TypeArguments.Length == 1)
        {
            var source = invocation.Instance ?? invocation.Arguments.FirstOrDefault()?.Value;
            Report(context, ElementType(StaticType(source)), method.TypeArguments[0]);
            return;
        }

        if (systemType is null
            || !SymbolEqualityComparer.Default.Equals(method.ContainingType, systemType)
            || invocation.Arguments.Length != 1)
        {
            return;
        }

        var argument = Unwrap(invocation.Arguments[0].Value);
        switch (method.Name)
        {
            case "IsAssignableFrom" when Unwrap(invocation.Instance) is ITypeOfOperation subtype
                                         && argument is IInvocationOperation getType
                                         && IsGetType(getType):
                Report(context, StaticType(getType.Instance), subtype.TypeOperand);
                break;

            case "IsInstanceOfType" when Unwrap(invocation.Instance) is ITypeOfOperation subtype:
                Report(context, StaticType(argument), subtype.TypeOperand);
                break;

            case "IsSubclassOf" when Unwrap(invocation.Instance) is IInvocationOperation getType
                                     && IsGetType(getType)
                                     && argument is ITypeOfOperation subtype:
                Report(context, StaticType(getType.Instance), subtype.TypeOperand);
                break;
        }
    }

    private static void Report(OperationAnalysisContext context, ITypeSymbol? tested, ITypeSymbol? subtype)
    {
        var enclosingType = context.ContainingSymbol as INamedTypeSymbol ?? context.ContainingSymbol.ContainingType;
        if (!SubtypeTestScope.IsInScope(tested, subtype, enclosingType, context.Compilation.Assembly)
            || !ChangedFileScope.Reports(context.Options, context.Operation.Syntax.SyntaxTree))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            Descriptors.NoSubtypeBranching,
            context.Operation.Syntax.GetLocation(),
            tested!.ToDisplayString(TypeName),
            subtype!.ToDisplayString(TypeName)));
    }

    private static bool IsGetType(IInvocationOperation invocation) =>
        invocation.TargetMethod is { Name: "GetType", Parameters.Length: 0, ContainingType.SpecialType: SpecialType.System_Object };

    private static bool IsLinq(INamedTypeSymbol type) =>
        type.Name is "Enumerable" or "Queryable"
        && type.ContainingNamespace.ToDisplayString() == "System.Linq";

    /// <summary>
    /// The value's own type, before any implicit conversion the call site applied, such as the
    /// boxing to <c>object</c> on the way into <c>IsInstanceOfType</c> or <c>GetType</c>.
    /// </summary>
    private static ITypeSymbol? StaticType(IOperation? operation) => Unwrap(operation)?.Type;

    private static IOperation? Unwrap(IOperation? operation)
    {
        while (operation is IConversionOperation { IsImplicit: true } conversion)
        {
            operation = conversion.Operand;
        }

        return operation;
    }

    /// <summary>
    /// The <c>T</c> a source sequence enumerates, when it enumerates exactly one. The LINQ
    /// <c>OfType</c> source parameter is non-generic, so the element type is read off the argument.
    /// </summary>
    private static ITypeSymbol? ElementType(ITypeSymbol? source)
    {
        if (source is IArrayTypeSymbol array)
        {
            return array.ElementType;
        }

        if (source is not INamedTypeSymbol named)
        {
            return null;
        }

        var sequences = named.AllInterfaces
            .Add(named)
            .Where(type => type.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
            .Select(type => type.TypeArguments[0])
            .Distinct<ITypeSymbol>(SymbolEqualityComparer.Default)
            .ToList();

        return sequences.Count == 1 ? sequences[0] : null;
    }
}
