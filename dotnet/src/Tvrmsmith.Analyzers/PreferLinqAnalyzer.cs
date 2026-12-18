using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Tvrmsmith.Analyzers;

/// <summary>
/// TVRM0014 to TVRM0018, the <c>prefer-linq-*</c> rules: a <c>foreach</c> in production code whose
/// only job is to build a list or set, a sum, a count, a dictionary or a yes-or-no answer, which
/// one LINQ call says as an expression.
/// </summary>
/// <remarks>
/// <para>
/// One diagnostic per shape, so a shape that misfires can be measured and waived on its own. Every
/// shape needs the same three things. The loop is a plain <c>foreach</c> over an
/// <see cref="IEnumerable{T}"/>, which is what LINQ extends, and takes each element as it is, with
/// no cast to the loop variable's type, which a lambda over the sequence would not make. Its body
/// is a <see cref="LoopBody"/>.
/// And the body lifts into a lambda unchanged: it writes nothing declared outside it but the
/// accumulator, and reads no <c>ref</c>, <c>in</c> or <c>out</c> parameter, ref local, ref struct
/// or struct <c>this</c>, none of which a lambda can capture.
/// </para>
/// <para>
/// An accumulator is a local declared earlier in the same block and starts empty: a
/// <c>List&lt;T&gt;</c>, <c>HashSet&lt;T&gt;</c> or <c>Dictionary&lt;TKey, TValue&gt;</c> created
/// with no elements, or a number initialised to a constant zero. Nothing touches it between its
/// declaration and the loop, and the loop body names it once, in the core. What the core adds to it
/// is already its element, key, value or number type: LINQ infers the result from the lambda, so a
/// conversion the loop made silently, such as an <c>int</c> into a <c>List&lt;long&gt;</c>, would
/// leave the LINQ form a different type that does not compile. A dictionary counts only
/// when filled by <c>Add</c>, which throws on a duplicate key as <c>ToDictionary</c> does; an indexer
/// write keeps the last value, so its LINQ form would change behaviour.
/// </para>
/// <para>
/// A body that awaits is not reported. Its LINQ form is a sequence of tasks, and the fix is to hoist
/// the I/O out of the per-element mapping, which is a design choice the analyzer cannot make. So is
/// a loop with any other statement in it, an <c>else</c>, a <c>break</c> or a <c>continue</c>.
/// Calls are taken as pure: a call with a side effect in the body still reports.
/// </para>
/// <para>
/// The loop is reported at its <c>foreach</c> keyword, with the core statement as an additional
/// location, so an edit inside an existing loop body touches the finding and an edit elsewhere in the
/// method does not. Test projects are skipped: test-side loops have rules of their own.
/// </para>
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class PreferLinqAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(
        Descriptors.PreferLinqProjection,
        Descriptors.PreferLinqSum,
        Descriptors.PreferLinqCount,
        Descriptors.PreferLinqAnyAll,
        Descriptors.PreferLinqToDictionary);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (!TestProjectRecognition.IsTestProject(start.Compilation)
                && Collections.From(start.Compilation) is { } collections)
            {
                start.RegisterSyntaxNodeAction(
                    node => AnalyzeLoop(node, collections),
                    SyntaxKind.ForEachStatement);
            }
        });
    }

    private static void AnalyzeLoop(SyntaxNodeAnalysisContext context, Collections collections)
    {
        var loop = (ForEachStatementSyntax)context.Node;
        var model = context.SemanticModel;

        if (loop.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword)
            || loop.Parent is not BlockSyntax block
            || LoopBody.Parse(loop.Statement) is not { } body
            || !IteratesGenericEnumerable(loop, model)
            || !model.GetForEachStatementInfo(loop).ElementConversion.IsIdentity
            || !ChangedFileScope.Reports(context.Options, loop.SyntaxTree))
        {
            return;
        }

        var finding = body.Core is ReturnStatementSyntax
            ? AnyOrAll(loop, block, body)
            : Accumulation(loop, block, body, model, collections);

        if (finding is not null && LiftsIntoLambda(loop.Statement, finding.Accumulator, model))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                finding.Descriptor,
                loop.ForEachKeyword.GetLocation(),
                finding.AdditionalLocations,
                finding.Subject,
                finding.Suggestion));
        }
    }

    private static bool IteratesGenericEnumerable(ForEachStatementSyntax loop, SemanticModel model) =>
        model.GetTypeInfo(loop.Expression).Type is { } type
        && (IsEnumerableOfT(type) || type.AllInterfaces.Any(IsEnumerableOfT));

    private static bool IsEnumerableOfT(ITypeSymbol type) =>
        type.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T;

    private static Finding? AnyOrAll(ForEachStatementSyntax loop, BlockSyntax block, LoopBody body)
    {
        var next = block.Statements.IndexOf(loop) + 1;
        if (next >= block.Statements.Count
            || ReturnedBool(body.Core) is not { } inside
            || ReturnedBool(block.Statements[next]) is not { } after
            || inside == after)
        {
            return null;
        }

        var (subject, call) = inside ? ("any element matches", "Any(...)") : ("every element matches", "All(...)");
        return new Finding(Descriptors.PreferLinqAnyAll, subject, call, accumulator: null, body.Core, block.Statements[next]);
    }

    private static bool? ReturnedBool(StatementSyntax statement) =>
        (statement as ReturnStatementSyntax)?.Expression?.Kind() switch
        {
            SyntaxKind.TrueLiteralExpression => true,
            SyntaxKind.FalseLiteralExpression => false,
            _ => null,
        };

    private static Finding? Accumulation(
        ForEachStatementSyntax loop, BlockSyntax block, LoopBody body, SemanticModel model, Collections collections)
    {
        var shape = body.CoreExpression switch
        {
            InvocationExpressionSyntax invocation => Filled(invocation, loop, body, model, collections),
            AssignmentExpressionSyntax { Left: IdentifierNameSyntax total } assignment
                when assignment.IsKind(SyntaxKind.AddAssignmentExpression) => Summed(total, assignment.Right, body, model),
            PostfixUnaryExpressionSyntax { Operand: IdentifierNameSyntax counter } postfix
                when postfix.IsKind(SyntaxKind.PostIncrementExpression) => Counted(counter, body, model),
            PrefixUnaryExpressionSyntax { Operand: IdentifierNameSyntax counter } prefix
                when prefix.IsKind(SyntaxKind.PreIncrementExpression) => Counted(counter, body, model),
            _ => null,
        };

        return shape is not null && StartsEmpty(shape, loop, block, model) && NamedOnceInBody(shape.Accumulator, loop, model)
            ? new Finding(shape.Descriptor, shape.Accumulator.Name, shape.Suggestion, shape.Accumulator, body.Core)
            : null;
    }

    private static Shape? Filled(
        InvocationExpressionSyntax invocation, ForEachStatementSyntax loop, LoopBody body, SemanticModel model, Collections collections)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax receiver }
            || model.GetSymbolInfo(receiver).Symbol is not ILocalSymbol accumulator
            || model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method)
        {
            return null;
        }

        var collection = method.ContainingType.OriginalDefinition;
        var element = method.ContainingType.TypeArguments;
        var filter = body.Guard is null ? Array.Empty<string>() : new[] { "Where(...)" };
        var argument = invocation.ArgumentList.Arguments;
        var unconverted = method.Name == "AddRange"
            ? argument.Count == 1 && EnumeratesExactly(argument[0].Expression, element[0], model)
            : argument.All(added => model.GetConversion(added.Expression).IsIdentity);

        if (!unconverted)
        {
            return null;
        }

        return (method.Name, argument.Count) switch
        {
            ("Add", 1) when Same(collection, collections.List) =>
                Projection(accumulator, collection, filter, Mapping(body, loop, argument[0]), "ToList()"),
            ("AddRange", 1) when Same(collection, collections.List) =>
                Projection(accumulator, collection, filter, "SelectMany(...)", "ToList()"),
            ("Add", 1) when Same(collection, collections.HashSet) =>
                Projection(accumulator, collection, filter, Mapping(body, loop, argument[0]), "ToHashSet()"),
            ("Add", 2) when Same(collection, collections.Dictionary) =>
                new Shape(Descriptors.PreferLinqToDictionary, accumulator, Chain(filter, "ToDictionary(...)"), collection),
            _ => null,
        };
    }

    private static bool EnumeratesExactly(ExpressionSyntax range, ITypeSymbol element, SemanticModel model)
    {
        if (model.GetTypeInfo(range).Type is not { } type)
        {
            return false;
        }

        var yielded = new[] { type }
            .Concat(type.AllInterfaces)
            .OfType<INamedTypeSymbol>()
            .Where(IsEnumerableOfT)
            .Select(enumerable => enumerable.TypeArguments[0])
            .Distinct<ITypeSymbol>(SymbolEqualityComparer.Default)
            .Take(2)
            .ToList();

        return yielded.Count == 1 && SymbolEqualityComparer.Default.Equals(yielded[0], element);
    }

    private static Shape Projection(
        ILocalSymbol accumulator, INamedTypeSymbol collection, string[] filter, string? mapping, string terminal) =>
        new(Descriptors.PreferLinqProjection, accumulator, Chain(filter.Concat(new[] { mapping, terminal })), collection);

    private static string? Mapping(LoopBody body, ForEachStatementSyntax loop, ArgumentSyntax added) =>
        !body.HasLocals && added.Expression is IdentifierNameSyntax element && element.Identifier.ValueText == loop.Identifier.ValueText
            ? null
            : "Select(...)";

    private static Shape? Summed(IdentifierNameSyntax total, ExpressionSyntax added, LoopBody body, SemanticModel model)
    {
        if (model.GetSymbolInfo(total).Symbol is not ILocalSymbol accumulator || !IsSummable(accumulator.Type))
        {
            return null;
        }

        if (IsConstant(model, added, 1))
        {
            return Counted(accumulator, body);
        }

        return SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(added).Type, accumulator.Type)
            ? new Shape(
                Descriptors.PreferLinqSum,
                accumulator,
                Chain(body.Guard is null ? Array.Empty<string>() : new[] { "Where(...)" }, "Sum(...)"),
                collection: null)
            : null;
    }

    private static Shape? Counted(IdentifierNameSyntax counter, LoopBody body, SemanticModel model) =>
        model.GetSymbolInfo(counter).Symbol is ILocalSymbol accumulator && IsSummable(accumulator.Type)
            ? Counted(accumulator, body)
            : null;

    private static Shape Counted(ILocalSymbol accumulator, LoopBody body) =>
        new(Descriptors.PreferLinqCount, accumulator, body.Guard is null ? "Count()" : "Count(...)", collection: null);

    private static bool IsSummable(ITypeSymbol type) =>
        type.SpecialType is SpecialType.System_Int32
            or SpecialType.System_Int64
            or SpecialType.System_Single
            or SpecialType.System_Double
            or SpecialType.System_Decimal;

    private static string Chain(IEnumerable<string?> steps) => string.Join(".", steps.Where(step => step is not null));

    private static string Chain(string[] filter, string last) => Chain(filter.Concat(new[] { last }));

    private static bool StartsEmpty(Shape shape, ForEachStatementSyntax loop, BlockSyntax block, SemanticModel model)
    {
        if (shape.Accumulator.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not VariableDeclaratorSyntax
            {
                Initializer.Value: var initial,
                Parent.Parent: LocalDeclarationStatementSyntax declaration,
            }
            || declaration.Parent != block)
        {
            return false;
        }

        var from = block.Statements.IndexOf(declaration);
        var to = block.Statements.IndexOf(loop);
        var between = block.Statements.Skip(from + 1).Take(to - from - 1).Cast<SyntaxNode>().Append(loop.Expression);

        return from < to
            && !between.Any(node => References(node, shape.Accumulator, model) > 0)
            && (shape.Collection is null
                ? IsConstant(model, initial, 0)
                : IsEmptyCollection(initial, shape.Collection, model));
    }

    private static bool NamedOnceInBody(ILocalSymbol accumulator, ForEachStatementSyntax loop, SemanticModel model) =>
        References(loop.Statement, accumulator, model) == 1;

    private static int References(SyntaxNode node, ILocalSymbol local, SemanticModel model) =>
        node.DescendantNodesAndSelf()
            .OfType<IdentifierNameSyntax>()
            .Count(name => name.Identifier.ValueText == local.Name
                && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name).Symbol, local));

    private static bool IsEmptyCollection(ExpressionSyntax initial, INamedTypeSymbol collection, SemanticModel model) =>
        initial switch
        {
            CollectionExpressionSyntax { Elements.Count: 0 } =>
                model.GetTypeInfo(initial).ConvertedType is { } target && Same(target.OriginalDefinition, collection),
            BaseObjectCreationExpressionSyntax creation =>
                model.GetTypeInfo(creation).Type is { } created
                && Same(created.OriginalDefinition, collection)
                && (creation.Initializer is null || creation.Initializer.Expressions.Count == 0)
                && model.GetSymbolInfo(creation).Symbol is IMethodSymbol constructor
                && constructor.Parameters.All(IsCapacityOrComparer),
            _ => false,
        };

    /// <summary>
    /// A constructor parameter that sizes the collection or compares its keys, which leaves it empty.
    /// <c>ToHashSet</c> and <c>ToDictionary</c> take the comparer too; the capacity is dropped.
    /// </summary>
    private static bool IsCapacityOrComparer(IParameterSymbol parameter) =>
        parameter.Type.SpecialType == SpecialType.System_Int32
        || parameter.Type is INamedTypeSymbol { Name: "IEqualityComparer", Arity: 1 } comparer
            && comparer.ContainingNamespace.ToDisplayString() == "System.Collections.Generic";

    private static bool IsConstant(SemanticModel model, ExpressionSyntax expression, int expected) =>
        model.GetConstantValue(expression) is { HasValue: true, Value: var value }
        && value is int or long or float or double or decimal
        && Convert.ToDecimal(value, CultureInfo.InvariantCulture) == expected;

    private static bool Same(ITypeSymbol type, INamedTypeSymbol other) =>
        SymbolEqualityComparer.Default.Equals(type, other);

    /// <summary>
    /// Whether <paramref name="body"/> can become a lambda: everything it writes is declared inside
    /// it, or is the accumulator the LINQ call replaces, and it reads nothing a lambda cannot
    /// capture.
    /// </summary>
    private static bool LiftsIntoLambda(StatementSyntax body, ILocalSymbol? accumulator, SemanticModel model)
    {
        var flow = model.AnalyzeDataFlow(body);
        if (flow is null || !flow.Succeeded)
        {
            return false;
        }

        var declaredInside = flow.VariablesDeclared;
        var outside = flow.ReadInside.Concat(flow.WrittenInside).Where(symbol => !declaredInside.Contains(symbol));

        return flow.WrittenInside.All(symbol =>
                declaredInside.Contains(symbol) || SymbolEqualityComparer.Default.Equals(symbol, accumulator))
            && !outside.Any(CannotBeCaptured);
    }

    private static bool CannotBeCaptured(ISymbol symbol) =>
        symbol switch
        {
            IParameterSymbol { IsThis: true } self => self.Type.IsValueType,
            IParameterSymbol parameter => parameter.RefKind != RefKind.None || parameter.Type.IsRefLikeType,
            ILocalSymbol local => local.IsRef || local.Type.IsRefLikeType,
            _ => false,
        };

    private sealed class Shape
    {
        public Shape(
            DiagnosticDescriptor descriptor, ILocalSymbol accumulator, string suggestion, INamedTypeSymbol? collection)
        {
            Descriptor = descriptor;
            Accumulator = accumulator;
            Suggestion = suggestion;
            Collection = collection;
        }

        public DiagnosticDescriptor Descriptor { get; }

        public ILocalSymbol Accumulator { get; }

        public string Suggestion { get; }

        /// <summary>The collection type the accumulator fills, or <see langword="null"/> for a number.</summary>
        public INamedTypeSymbol? Collection { get; }
    }

    private sealed class Finding
    {
        public Finding(
            DiagnosticDescriptor descriptor,
            string subject,
            string suggestion,
            ILocalSymbol? accumulator,
            params SyntaxNode[] additional)
        {
            Descriptor = descriptor;
            Subject = subject;
            Suggestion = suggestion;
            Accumulator = accumulator;
            AdditionalLocations = additional.Select(node => node.GetLocation());
        }

        public DiagnosticDescriptor Descriptor { get; }

        public string Subject { get; }

        public string Suggestion { get; }

        public ILocalSymbol? Accumulator { get; }

        public IEnumerable<Location> AdditionalLocations { get; }
    }

    /// <summary>The collection types an accumulator can be, resolved once per compilation.</summary>
    private sealed class Collections
    {
        private Collections(INamedTypeSymbol list, INamedTypeSymbol hashSet, INamedTypeSymbol dictionary)
        {
            List = list;
            HashSet = hashSet;
            Dictionary = dictionary;
        }

        public INamedTypeSymbol List { get; }

        public INamedTypeSymbol HashSet { get; }

        public INamedTypeSymbol Dictionary { get; }

        /// <summary>
        /// The three types, or <see langword="null"/> when the compilation has no
        /// <c>System.Linq.Enumerable</c> to rewrite the loop with.
        /// </summary>
        public static Collections? From(Compilation compilation) =>
            compilation.GetTypeByMetadataName("System.Linq.Enumerable") is not null
            && compilation.GetTypeByMetadataName("System.Collections.Generic.List`1") is { } list
            && compilation.GetTypeByMetadataName("System.Collections.Generic.HashSet`1") is { } hashSet
            && compilation.GetTypeByMetadataName("System.Collections.Generic.Dictionary`2") is { } dictionary
                ? new Collections(list, hashSet, dictionary)
                : null;
    }
}
