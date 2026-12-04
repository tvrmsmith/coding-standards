using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Tvrmsmith.Analyzers;

/// <summary>
/// TVRM0012 <c>no-assertion-in-loop</c>. A loop in a test method that asserts once per iteration
/// stops at the first failing case and hides the rest. Reported once per loop, at its keyword, with
/// each assertion it repeats as an additional location.
/// </summary>
/// <remarks>
/// <para>
/// Written against the concept rather than one syntax. A loop is <c>for</c>, <c>foreach</c>
/// (<c>await foreach</c> and deconstructing <c>foreach</c> included), <c>while</c>, <c>do</c>, and
/// a delegate passed to a method named in <see cref="ForEachMethodNames"/>, whether a lambda, an
/// anonymous method or a local function's method group. An assertion inside a local function
/// counts wherever the test method calls or passes that local function, so moving the loop body
/// into one does not hide it.
/// </para>
/// <para>
/// An assertion is a root <c>.Should()</c> (the shape <see cref="AssertionSyntax"/> recognises
/// across AwesomeAssertions, FluentAssertions and bespoke extensions) or a static call on an
/// <c>*Assert</c> type of a framework in <see cref="ClassicAssertNamespaces"/>, the libraries
/// FAA0002 to FAA0004 recognise.
/// </para>
/// <para>
/// An <c>AssertionScope</c> that encloses every loop the assertion runs in exempts it, so every
/// iteration's failure is collected before any is thrown. A scope opened inside the loop body is
/// not exempt: it throws at the end of the first failing iteration and hides the rest just the
/// same. A loop that runs a fixed count, <c>for (var i = 0; i &lt; N; i++)</c> with constant
/// bounds, repeats rather than iterates cases and is not a loop here. Nor is a <c>foreach</c> over
/// an inline table of at most <see cref="MaxInlineTableRows"/> rows. An assertion whose subject
/// reads one of <see cref="ClockMembers"/> guards a poll's deadline, and is not counted when the
/// loop it repeats in is a <c>while</c> or <c>do</c>.
/// </para>
/// <para>
/// The scope is decided by the named sets and constants at the top of the class, so tightening
/// the rule after measurement is an edit to one of them.
/// </para>
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NoAssertionInLoopAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// A method is a test method when one of its attributes is, or derives from, one of these.
    /// Matched by name so every version of each framework reads the same way, and by base type so
    /// xUnit's <c>Theory</c>, MSTest's <c>DataTestMethod</c> and custom attributes such as
    /// <c>SkippableFact</c> count with the attribute they extend.
    /// </summary>
    private static readonly ImmutableHashSet<string> TestAttributeNames = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "FactAttribute",
        "TheoryAttribute",
        "TestAttribute",
        "TestCaseAttribute",
        "TestCaseSourceAttribute",
        "TestMethodAttribute");

    /// <summary>Methods that run a delegate once per element: <c>List&lt;T&gt;.ForEach</c>,
    /// <c>Array.ForEach</c>, <c>Parallel.ForEach</c>, <c>Parallel.ForEachAsync</c> and their
    /// look-alikes.</summary>
    private static readonly ImmutableHashSet<string> ForEachMethodNames = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "ForEach",
        "ForEachAsync");

    /// <summary>The namespaces whose static <c>*Assert</c> types are assertions: xUnit, NUnit
    /// (with its legacy classic asserts) and MSTest.</summary>
    private static readonly ImmutableHashSet<string> ClassicAssertNamespaces = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Xunit",
        "NUnit.Framework",
        "NUnit.Framework.Legacy",
        "Microsoft.VisualStudio.TestTools.UnitTesting");

    private const string AssertTypeSuffix = "Assert";

    /// <summary>The most rows an inline case table in a <c>foreach</c> header may have and still
    /// read as a table rather than a collection under test.</summary>
    private const int MaxInlineTableRows = 3;

    /// <summary>
    /// Members that read the current time, by containing type. An assertion whose subject reads one
    /// is a poll or deadline guard: it checks the wait has not run out, not a case.
    /// </summary>
    private static readonly ImmutableDictionary<string, ImmutableHashSet<string>> ClockMembers =
        new Dictionary<string, ImmutableHashSet<string>>(StringComparer.Ordinal)
        {
            ["System.DateTime"] = ImmutableHashSet.Create(StringComparer.Ordinal, "Now", "UtcNow"),
            ["System.DateTimeOffset"] = ImmutableHashSet.Create(StringComparer.Ordinal, "Now", "UtcNow"),
            ["System.Diagnostics.Stopwatch"] = ImmutableHashSet.Create(
                StringComparer.Ordinal, "Elapsed", "ElapsedMilliseconds", "ElapsedTicks"),
            ["System.TimeProvider"] = ImmutableHashSet.Create(StringComparer.Ordinal, "GetUtcNow", "GetLocalNow"),
        }.ToImmutableDictionary(StringComparer.Ordinal);

    /// <summary>
    /// Parameters of a framework assert that carry its failure message rather than what it checks:
    /// xUnit's <c>userMessage</c>, NUnit's <c>message</c>, <c>getExceptionMessage</c> and
    /// <c>args</c>, MSTest's <c>message</c> and <c>parameters</c>.
    /// </summary>
    private static readonly ImmutableHashSet<string> AssertMessageParameterNames = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "userMessage",
        "message",
        "getExceptionMessage",
        "args",
        "parameters");

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(Descriptors.NoAssertionInLoop);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeMethod, SyntaxKind.MethodDeclaration);
    }

    private static void AnalyzeMethod(SyntaxNodeAnalysisContext context)
    {
        var method = (MethodDeclarationSyntax)context.Node;
        if (method.AttributeLists.Count == 0
            || !ChangedFileScope.Reports(context.Options, method.SyntaxTree)
            || !IsTestMethod(method, context.SemanticModel, context.CancellationToken))
        {
            return;
        }

        var walk = new Walk(method, context.SemanticModel, context.CancellationToken);
        var assertionsByLoop = new Dictionary<SyntaxNode, List<Location>>();
        var counted = new List<TextSpan>();

        foreach (var invocation in method.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (!IsAssertion(invocation, context.SemanticModel, context.CancellationToken))
            {
                continue;
            }

            var assertion = WholeAssertion(invocation);
            if (counted.Exists(span => span.Contains(assertion.Span)))
            {
                continue;
            }

            var loops = new HashSet<SyntaxNode>();
            CollectUnscopedLoops(assertion, null, walk, loops);
            var exemptPolls = IsDeadlineGuard(invocation, context.SemanticModel, context.CancellationToken)
                ? loops.RemoveWhere(IsPoll)
                : 0;

            // A guard exempt from its poll does not stand for assertions nested in it, such as an
            // Assert.All lambda's; they are judged on their own.
            if (exemptPolls == 0)
            {
                counted.Add(assertion.Span);
            }

            AddToLoops(assertionsByLoop, loops, assertion.GetLocation());
        }

        foreach (var entry in assertionsByLoop.OrderBy(entry => entry.Key.SpanStart))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                Descriptors.NoAssertionInLoop,
                LoopHead(entry.Key).GetLocation(),
                entry.Value));
        }
    }

    private static void AddToLoops(
        Dictionary<SyntaxNode, List<Location>> assertionsByLoop,
        IEnumerable<SyntaxNode> loops,
        Location assertion)
    {
        foreach (var loop in loops)
        {
            if (!assertionsByLoop.TryGetValue(loop, out var assertions))
            {
                assertions = new List<Location>();
                assertionsByLoop.Add(loop, assertions);
            }

            assertions.Add(assertion);
        }
    }

    private static bool IsTestMethod(
        MethodDeclarationSyntax method,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        if (semanticModel.GetDeclaredSymbol(method, cancellationToken) is not { } symbol)
        {
            return false;
        }

        foreach (var attribute in symbol.GetAttributes())
        {
            for (var type = attribute.AttributeClass; type is not null; type = type.BaseType)
            {
                if (TestAttributeNames.Contains(type.Name))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsAssertion(
        InvocationExpressionSyntax invocation,
        SemanticModel semanticModel,
        CancellationToken cancellationToken) =>
        invocation.IsShouldInvocation(semanticModel, cancellationToken)
            ? IsRootShould(invocation, semanticModel, cancellationToken)
            : IsClassicAssertion(invocation, semanticModel, cancellationToken);

    /// <summary>
    /// The leftmost <c>.Should()</c> of a chain, so <c>.Which.Should()</c> further along is not
    /// counted as a second assertion.
    /// </summary>
    private static bool IsRootShould(
        InvocationExpressionSyntax should,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        foreach (var node in AssertionSyntax.WalkReceiverSpine(should.ShouldReceiver()))
        {
            if (node is InvocationExpressionSyntax earlier
                && earlier.IsShouldInvocation(semanticModel, cancellationToken))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsClassicAssertion(
        InvocationExpressionSyntax invocation,
        SemanticModel semanticModel,
        CancellationToken cancellationToken) =>
        semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol
        {
            IsStatic: true,
            ContainingType: { } type,
        }
        && type.Name.EndsWith(AssertTypeSuffix, StringComparison.Ordinal)
        && ClassicAssertNamespaces.Contains(type.ContainingNamespace.ToDisplayString());

    /// <summary>
    /// The whole assertion expression an entry point belongs to: <c>x.Should()</c> grows into
    /// <c>await x.Should().ContainSingle().Which.Should().Be(1)</c>. An assertion nested in
    /// another's arguments then reports once, as part of the outer one.
    /// </summary>
    private static ExpressionSyntax WholeAssertion(InvocationExpressionSyntax entry)
    {
        ExpressionSyntax current = entry;

        while (true)
        {
            switch (current.Parent)
            {
                case MemberAccessExpressionSyntax memberAccess when memberAccess.Expression == current:
                    current = memberAccess;
                    continue;
                case InvocationExpressionSyntax invocation when invocation.Expression == current:
                    current = invocation;
                    continue;
                case AwaitExpressionSyntax await:
                    current = await;
                    continue;
                default:
                    return current;
            }
        }
    }

    /// <summary>
    /// Is <paramref name="assertion"/> a deadline guard, one whose subject reads the clock? The
    /// subject is a <c>.Should()</c> receiver, or the arguments of a framework assert other than
    /// its message. A guard is exempt only in a poll, see <see cref="IsPoll"/>.
    /// </summary>
    private static bool IsDeadlineGuard(
        InvocationExpressionSyntax assertion,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        IEnumerable<SyntaxNode> subjects = assertion.IsShouldInvocation(semanticModel, cancellationToken)
            ? assertion.ShouldReceiver() is { } receiver ? new[] { receiver } : Array.Empty<SyntaxNode>()
            : AssertedArguments(assertion, semanticModel, cancellationToken);

        return subjects
            .SelectMany(subject => subject.DescendantNodesAndSelf())
            .Any(node => node is IdentifierNameSyntax && ReadsTheClock(node, semanticModel, cancellationToken));
    }

    private static IEnumerable<SyntaxNode> AssertedArguments(
        InvocationExpressionSyntax assertion,
        SemanticModel semanticModel,
        CancellationToken cancellationToken) =>
        semanticModel.GetOperation(assertion, cancellationToken) is IInvocationOperation invocation
            ? invocation.Arguments
                .Where(argument => !argument.IsImplicit
                    && argument.Parameter is { } parameter
                    && !AssertMessageParameterNames.Contains(parameter.Name))
                .Select(argument => argument.Syntax)
            : Array.Empty<SyntaxNode>();

    /// <summary>
    /// A poll waits in a <c>while</c> or <c>do</c> until a condition holds; a loop over cases is a
    /// <c>for</c>, <c>foreach</c> or <c>ForEach</c>.
    /// </summary>
    private static bool IsPoll(SyntaxNode loop) => loop is WhileStatementSyntax or DoStatementSyntax;

    private static bool ReadsTheClock(SyntaxNode name, SemanticModel semanticModel, CancellationToken cancellationToken) =>
        semanticModel.GetSymbolInfo(name, cancellationToken).Symbol is { ContainingType: { } type } member
        && ClockMembers.TryGetValue(type.ToDisplayString(), out var members)
        && members.Contains(member.Name);

    /// <summary>
    /// Walks out from <paramref name="start"/> to the test method, and adds to
    /// <paramref name="loops"/> the innermost loop it runs in that no <c>AssertionScope</c>
    /// encloses, if there is one.
    /// </summary>
    /// <remarks>
    /// <paramref name="unscopedLoop"/> is that loop as reached so far. A scope met further out
    /// clears it, because the scope collects that loop's failures; a loop met further out still
    /// repeats the whole scope, and becomes the loop. A local function is left through each place
    /// the test method names it, carrying the loop reached so far, so the loop that matters is the
    /// one around the call, and each call site adds its own.
    /// </remarks>
    private static void CollectUnscopedLoops(
        SyntaxNode start,
        SyntaxNode? unscopedLoop,
        Walk walk,
        ISet<SyntaxNode> loops)
    {
        var child = start;

        for (var node = start.Parent; node is not null && node != walk.Method; child = node, node = node.Parent)
        {
            if (RepeatingLoop(node, child, walk) is { } loop)
            {
                unscopedLoop ??= loop;
            }
            else if (unscopedLoop is not null
                && node.OpensAssertionScope(walk.SemanticModel, walk.CancellationToken))
            {
                unscopedLoop = null;
            }
            else if (node is LocalFunctionStatementSyntax localFunction)
            {
                CollectFromCallSites(localFunction, unscopedLoop, walk, loops);
                return;
            }
        }

        if (unscopedLoop is not null)
        {
            loops.Add(unscopedLoop);
        }
    }

    /// <summary>
    /// The loop <paramref name="node"/> is when <paramref name="child"/> is a part of it that runs
    /// once per iteration, or <see langword="null"/>. A <c>foreach</c> collection or a <c>for</c>
    /// initializer runs once, so neither counts, and an exempt loop is not one.
    /// </summary>
    private static SyntaxNode? RepeatingLoop(SyntaxNode node, SyntaxNode child, Walk walk) =>
        node switch
        {
            CommonForEachStatementSyntax forEach =>
                child == forEach.Statement && !IsSmallInlineTable(forEach.Expression) ? forEach : null,
            ForStatementSyntax forStatement =>
                child != forStatement.Declaration
                && !forStatement.Initializers.Contains(child)
                && !IsFixedCount(forStatement, walk.SemanticModel, walk.CancellationToken)
                    ? forStatement
                    : null,
            WhileStatementSyntax or DoStatementSyntax => node,
            ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax invocation } } =>
                ForEachName(invocation) is not null ? invocation : null,
            _ => null,
        };

    /// <summary>
    /// <c>for (var i = 0; i &lt; N; i++)</c> with constant bounds: a repetition count, not cases.
    /// </summary>
    private static bool IsFixedCount(
        ForStatementSyntax forStatement,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        if (forStatement is not
            {
                Declaration.Variables: { Count: 1 } variables,
                Condition: BinaryExpressionSyntax
                {
                    RawKind: (int)SyntaxKind.LessThanExpression or (int)SyntaxKind.LessThanOrEqualExpression,
                    Left: IdentifierNameSyntax tested,
                    Right: { } bound,
                },
                Incrementors: { Count: 1 } incrementors,
            }
            || variables[0] is not { Initializer.Value: { } first } counter)
        {
            return false;
        }

        var name = counter.Identifier.ValueText;
        return tested.Identifier.ValueText == name
            && IncrementedName(incrementors[0]) == name
            && semanticModel.GetConstantValue(first, cancellationToken).HasValue
            && semanticModel.GetConstantValue(bound, cancellationToken).HasValue;
    }

    private static string? IncrementedName(ExpressionSyntax incrementor) =>
        incrementor switch
        {
            PostfixUnaryExpressionSyntax
            {
                RawKind: (int)SyntaxKind.PostIncrementExpression,
                Operand: IdentifierNameSyntax operand,
            } => operand.Identifier.ValueText,
            PrefixUnaryExpressionSyntax
            {
                RawKind: (int)SyntaxKind.PreIncrementExpression,
                Operand: IdentifierNameSyntax operand,
            } => operand.Identifier.ValueText,
            _ => null,
        };

    /// <summary>
    /// A <c>foreach</c> over an array or collection expression written in its header, with at
    /// most <see cref="MaxInlineTableRows"/> elements and no spread.
    /// </summary>
    private static bool IsSmallInlineTable(ExpressionSyntax collection) =>
        InlineRowCount(collection.Unparenthesize()) is <= MaxInlineTableRows;

    private static int? InlineRowCount(ExpressionSyntax collection) =>
        collection switch
        {
            ImplicitArrayCreationExpressionSyntax array => array.Initializer.Expressions.Count,
            ArrayCreationExpressionSyntax { Initializer: { } initializer } => initializer.Expressions.Count,
            CollectionExpressionSyntax table when table.Elements.All(element => element is ExpressionElementSyntax) =>
                table.Elements.Count,
            CastExpressionSyntax cast => InlineRowCount(cast.Expression.Unparenthesize()),
            _ => null,
        };

    private static SimpleNameSyntax? ForEachName(InvocationExpressionSyntax invocation)
    {
        var name = invocation.Expression switch
        {
            MemberAccessExpressionSyntax memberAccess => memberAccess.Name,
            MemberBindingExpressionSyntax memberBinding => memberBinding.Name,
            SimpleNameSyntax simpleName => simpleName,
            _ => null,
        };

        return name is not null && ForEachMethodNames.Contains(name.Identifier.ValueText) ? name : null;
    }

    /// <summary>The keyword or method name a loop is reported at.</summary>
    private static SyntaxToken LoopHead(SyntaxNode loop) =>
        loop switch
        {
            CommonForEachStatementSyntax forEach => forEach.ForEachKeyword,
            ForStatementSyntax forStatement => forStatement.ForKeyword,
            WhileStatementSyntax whileStatement => whileStatement.WhileKeyword,
            DoStatementSyntax doStatement => doStatement.DoKeyword,
            _ => ForEachName((InvocationExpressionSyntax)loop)!.Identifier,
        };

    private static void CollectFromCallSites(
        LocalFunctionStatementSyntax localFunction,
        SyntaxNode? unscopedLoop,
        Walk walk,
        ISet<SyntaxNode> loops)
    {
        if (walk.SemanticModel.GetDeclaredSymbol(localFunction, walk.CancellationToken) is not { } symbol
            || !walk.OnPath.Add(symbol))
        {
            return;
        }

        try
        {
            var name = localFunction.Identifier.ValueText;

            foreach (var reference in walk.Method.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                if (reference.Identifier.ValueText == name
                    && SymbolEqualityComparer.Default.Equals(
                        walk.SemanticModel.GetSymbolInfo(reference, walk.CancellationToken).Symbol,
                        symbol))
                {
                    CollectUnscopedLoops(reference, unscopedLoop, walk, loops);
                }
            }
        }
        finally
        {
            walk.OnPath.Remove(symbol);
        }
    }

    /// <summary>The fixed inputs of one test method's walk, and the local functions it is inside.</summary>
    private sealed class Walk
    {
        public Walk(MethodDeclarationSyntax method, SemanticModel semanticModel, CancellationToken cancellationToken)
        {
            Method = method;
            SemanticModel = semanticModel;
            CancellationToken = cancellationToken;
        }

        public MethodDeclarationSyntax Method { get; }

        public SemanticModel SemanticModel { get; }

        public CancellationToken CancellationToken { get; }

        /// <summary>Guards recursion through a local function that calls itself.</summary>
        public HashSet<ISymbol> OnPath { get; } = new(SymbolEqualityComparer.Default);
    }
}
