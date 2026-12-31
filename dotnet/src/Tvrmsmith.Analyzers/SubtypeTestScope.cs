using Microsoft.CodeAnalysis;

namespace Tvrmsmith.Analyzers;

/// <summary>
/// Decides which subtype tests <c>TVRM0011</c> reports, once for every syntactic form the
/// analyzer recognises.
/// </summary>
/// <remarks>
/// The scope was set by measurement: unscoped, the rule mostly reported record outcome unions
/// interpreted by their callers and interface capability probes, neither of which is behavior
/// that belongs on a base. Re-measuring should only ever need to change this class.
/// </remarks>
internal static class SubtypeTestScope
{
    /// <summary>
    /// Whether testing a value of static type <paramref name="tested"/> for
    /// <paramref name="subtype"/>, from code inside <paramref name="enclosingType"/>, is in scope.
    /// </summary>
    /// <remarks>
    /// Both types must be declared in the compiling assembly and the subtype must derive from the
    /// tested type. Beyond that, a class base is always in scope, and a record base only when the
    /// test sits inside the hierarchy itself. An interface is never a base here: <c>object</c>,
    /// value types, interfaces and type parameters all fall out on <see cref="TypeKind.Class"/>
    /// or on the assembly check.
    /// </remarks>
    public static bool IsInScope(
        ITypeSymbol? tested,
        ITypeSymbol? subtype,
        INamedTypeSymbol? enclosingType,
        IAssemblySymbol compilingAssembly)
    {
        if (tested is not INamedTypeSymbol { TypeKind: TypeKind.Class } baseType
            || subtype is not INamedTypeSymbol { TypeKind: TypeKind.Class } derivedType
            || !IsDeclaredIn(baseType, compilingAssembly)
            || !IsDeclaredIn(derivedType, compilingAssembly)
            || !DerivesFrom(derivedType, baseType))
        {
            return false;
        }

        return !baseType.IsRecord || IsInsideHierarchy(enclosingType, baseType);
    }

    private static bool IsInsideHierarchy(INamedTypeSymbol? enclosingType, INamedTypeSymbol baseType) =>
        enclosingType is not null
        && (SameDefinition(enclosingType, baseType) || DerivesFrom(enclosingType, baseType));

    private static bool IsDeclaredIn(INamedTypeSymbol type, IAssemblySymbol assembly) =>
        SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, assembly);

    /// <summary>Whether <paramref name="baseType"/> is anywhere above <paramref name="type"/>.</summary>
    internal static bool DerivesFrom(INamedTypeSymbol type, INamedTypeSymbol baseType)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (SameDefinition(current, baseType))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SameDefinition(INamedTypeSymbol left, INamedTypeSymbol right) =>
        SymbolEqualityComparer.Default.Equals(left.OriginalDefinition, right.OriginalDefinition);
}
