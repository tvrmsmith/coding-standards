using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Tvrmsmith.Analyzers;

/// <summary>
/// The body of a <c>foreach</c> that does one thing per element: plain local declarations, then one
/// statement, the <see cref="Core"/>, optionally under an <c>if</c> with no <c>else</c>.
/// </summary>
/// <remarks>
/// That grammar is what makes the body a lambda: the locals become a block body or a <c>Select</c>,
/// the <c>if</c> becomes a <c>Where</c>, and the core says which LINQ call collects the result. A
/// body with any other statement, an <c>await</c> outside a nested function, or a write other than
/// the core's own does not parse.
/// </remarks>
internal sealed class LoopBody
{
    private LoopBody(bool hasLocals, ExpressionSyntax? guard, StatementSyntax core)
    {
        HasLocals = hasLocals;
        Guard = guard;
        Core = core;
    }

    /// <summary>Whether a local is declared before the core, inside or outside the guard.</summary>
    public bool HasLocals { get; }

    /// <summary>The condition of the <c>if</c> around the core, or <see langword="null"/>.</summary>
    public ExpressionSyntax? Guard { get; }

    /// <summary>
    /// An expression statement, or, under a guard only, a <c>return</c>. An unguarded
    /// <c>return</c> ends the loop on its first element and is not a per-element body.
    /// </summary>
    public StatementSyntax Core { get; }

    /// <summary>The core's expression, or <see langword="null"/> when the core is a <c>return</c>.</summary>
    public ExpressionSyntax? CoreExpression => (Core as ExpressionStatementSyntax)?.Expression;

    /// <summary>Parses <paramref name="statement"/>, a loop's body, or returns <see langword="null"/>.</summary>
    public static LoopBody? Parse(StatementSyntax statement)
    {
        if (SplitLocals(statement) is not ({ } hasLocals, var last))
        {
            return null;
        }

        var parsed = last is IfStatementSyntax { Else: null } guarded
            ? ParseGuarded(hasLocals, guarded)
            : IsCore(last, guarded: false) ? new LoopBody(hasLocals, guard: null, last) : null;

        return parsed is not null && !AwaitsOrWritesOutsideCore(statement, parsed.CoreExpression) ? parsed : null;
    }

    private static LoopBody? ParseGuarded(bool outerLocals, IfStatementSyntax guarded) =>
        SplitLocals(guarded.Statement) is ({ } innerLocals, var core) && IsCore(core, guarded: true)
            ? new LoopBody(outerLocals || innerLocals, guarded.Condition, core)
            : null;

    private static (bool? HasLocals, StatementSyntax Last) SplitLocals(StatementSyntax statement)
    {
        var statements = statement is BlockSyntax block ? block.Statements.ToList() : new List<StatementSyntax> { statement };
        if (statements.Count == 0)
        {
            return (null, statement);
        }

        var leading = statements.Take(statements.Count - 1).ToList();
        return leading.All(IsPlainLocal) ? (leading.Count > 0, statements[statements.Count - 1]) : (null, statement);
    }

    private static bool IsPlainLocal(StatementSyntax statement) =>
        statement is LocalDeclarationStatementSyntax local
        && local.UsingKeyword.IsKind(SyntaxKind.None)
        && local.AwaitKeyword.IsKind(SyntaxKind.None)
        && local.Declaration.Type is not RefTypeSyntax;

    private static bool IsCore(StatementSyntax statement, bool guarded) =>
        statement is ExpressionStatementSyntax || (guarded && statement is ReturnStatementSyntax);

    private static bool AwaitsOrWritesOutsideCore(StatementSyntax statement, ExpressionSyntax? coreExpression) =>
        statement.DescendantNodes(node => node is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax)
            .OfType<AwaitExpressionSyntax>()
            .Any()
        || statement.DescendantNodes().Any(node => node != coreExpression && IsWrite(node));

    private static bool IsWrite(SyntaxNode node) =>
        node is AssignmentExpressionSyntax
        || node.IsKind(SyntaxKind.PreIncrementExpression)
        || node.IsKind(SyntaxKind.PreDecrementExpression)
        || node.IsKind(SyntaxKind.PostIncrementExpression)
        || node.IsKind(SyntaxKind.PostDecrementExpression);
}
