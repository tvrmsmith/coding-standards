using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Tvrmsmith.Analyzers;

/// <summary>
/// Recognition of the syntax that opens an <c>AssertionScope</c>, shared by the rules that exempt
/// assertions running under one.
/// </summary>
internal static class AssertionScopeSyntax
{
    private const string AssertionScopeTypeName = "AssertionScope";

    /// <summary>
    /// Does <paramref name="node"/> open an <c>AssertionScope</c> over the statements inside it?
    /// Both spellings count: <c>using (new AssertionScope())</c>, and a block holding
    /// <c>using var scope = new AssertionScope();</c>.
    /// </summary>
    /// <remarks>
    /// A using-*declaration* is treated as covering its whole block rather than only the statements
    /// that follow it: the ordering that would make the difference, assertions above the
    /// declaration, is not a shape worth the extra machinery.
    /// </remarks>
    public static bool OpensAssertionScope(
        this SyntaxNode node,
        SemanticModel semanticModel,
        CancellationToken cancellationToken) =>
        node switch
        {
            UsingStatementSyntax usingStatement =>
                CreatesAssertionScope(usingStatement.Expression, semanticModel, cancellationToken)
                || DeclaresAssertionScope(usingStatement.Declaration, semanticModel, cancellationToken),
            BlockSyntax block => HasAssertionScopeUsingDeclaration(block, semanticModel, cancellationToken),
            _ => false,
        };

    private static bool HasAssertionScopeUsingDeclaration(
        BlockSyntax block,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        foreach (var statement in block.Statements)
        {
            if (statement is LocalDeclarationStatementSyntax declaration
                && declaration.UsingKeyword.IsKind(SyntaxKind.UsingKeyword)
                && DeclaresAssertionScope(declaration.Declaration, semanticModel, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }

    private static bool DeclaresAssertionScope(
        VariableDeclarationSyntax? declaration,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        if (declaration is null)
        {
            return false;
        }

        foreach (var variable in declaration.Variables)
        {
            if (CreatesAssertionScope(variable.Initializer?.Value, semanticModel, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Matched on the type name alone, so AwesomeAssertions and FluentAssertions read the same
    /// way: the namespaces differ, the type does not.
    /// </summary>
    private static bool CreatesAssertionScope(
        ExpressionSyntax? expression,
        SemanticModel semanticModel,
        CancellationToken cancellationToken) =>
        expression is not null
        && semanticModel.GetTypeInfo(expression, cancellationToken).Type?.Name == AssertionScopeTypeName;
}
