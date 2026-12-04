using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Tvrmsmith.Analyzers;

/// <summary>
/// TVRM0013 <c>no-domain-static-helper</c>: a public static helper in a domain project, which pulls
/// behaviour away from the type it belongs to.
/// </summary>
/// <remarks>
/// <para>
/// Judged on symbols, not syntax, so a rewrite of the same thing cannot dodge it. A type is a
/// helper holder when it is a class, struct or interface that is either <c>static</c> or has no
/// instance member other than constructors and nested types, declared or inherited from a base
/// type below <see cref="object"/>: a sealed class with a private constructor, an abstract class,
/// a record or struct holding only static methods all qualify. An entity with instance state and a
/// static factory does not, and neither does <c>Order : Entity</c> that inherits its state.
/// </para>
/// <para>
/// In a holder that is public all the way out, each public static ordinary method that is not an
/// extension method is reported. Constants, <c>static readonly</c> fields and every other static
/// field or property are data and exempt, whatever their type, as the rule's issue sets out. So
/// are extension methods. Static abstract and virtual interface members are contracts, not
/// helpers, and are exempt too.
/// </para>
/// <para>
/// Two shapes are exempt by what the method takes or returns. A factory that returns an error or
/// result type (<see cref="IsErrorOrResultFactory"/>) is the Result-pattern idiom, not misplaced
/// behaviour. A helper whose first parameter is an enum declared in the same project
/// (<see cref="TakesDomainEnumFirst"/>) has nowhere else to live, because a C# enum cannot carry
/// methods.
/// </para>
/// <para>
/// C# 14 extension blocks surface as nested types of <see cref="TypeKind"/> <c>Extension</c>, whose
/// static members do not report <see cref="IMethodSymbol.IsExtensionMethod"/>. The type-kind filter
/// is what keeps them silent.
/// </para>
/// <para>
/// A domain project is one whose assembly name matches the regex in
/// <see cref="DomainAssemblyPatternKey"/>, or, when none is usable, one the default in
/// <see cref="IsDefaultDomainAssembly"/> accepts. The scope is decided there and nowhere else.
/// </para>
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NoDomainStaticHelperAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The global analyzer-config key holding the regex an assembly name must match to be a domain
    /// project.
    /// </summary>
    /// <remarks>
    /// Read from the global options because being a domain project belongs to the compilation, not
    /// to a file. A configured pattern decides alone. A missing, blank or unparseable value falls
    /// back to <see cref="IsDefaultDomainAssembly"/>: a blank pattern would match every assembly.
    /// </remarks>
    internal const string DomainAssemblyPatternKey = "tvrmsmith_domain_assembly_pattern";

    /// <summary>
    /// An assembly name with a <c>.</c>-separated segment that is exactly <c>Domain</c>:
    /// <c>Domain</c>, <c>Acme.Domain</c> and <c>Acme.Domain.Orders</c>, but not
    /// <c>Acme.DomainModel</c>.
    /// </summary>
    internal const string DefaultDomainAssemblyPattern = @"(^|\.)Domain(\.|$)";

    private static readonly Regex DefaultDomainSegment = Build(DefaultDomainAssemblyPattern);

    private static readonly ImmutableArray<string> ErrorOrResultTypeNames = ImmutableArray.Create("Error", "Result");

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(Descriptors.NoDomainStaticHelper);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    private static void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        if (IsDomainAssembly(context.Compilation.AssemblyName, context.Options.AnalyzerConfigOptionsProvider.GlobalOptions))
        {
            context.RegisterSymbolAction(AnalyzeType, SymbolKind.NamedType);
        }
    }

    private static bool IsDomainAssembly(string? assemblyName, AnalyzerConfigOptions options) =>
        assemblyName is not null
        && (ReadConfiguredPattern(options) is { } configured
            ? configured.IsMatch(assemblyName)
            : IsDefaultDomainAssembly(assemblyName));

    /// <summary>
    /// Whether <paramref name="assemblyName"/> matches <see cref="DefaultDomainAssemblyPattern"/>
    /// and has no segment <see cref="TestProjectRecognition.IsTestAssemblyName"/> calls a test
    /// name, so <c>Acme.Domain.Tests</c>, where static test builders are legitimate, stays out.
    /// </summary>
    private static bool IsDefaultDomainAssembly(string assemblyName) =>
        DefaultDomainSegment.IsMatch(assemblyName) && !TestProjectRecognition.IsTestAssemblyName(assemblyName);

    private static Regex? ReadConfiguredPattern(AnalyzerConfigOptions options) =>
        options.TryGetValue(DomainAssemblyPatternKey, out var raw) && !string.IsNullOrWhiteSpace(raw)
            ? TryBuild(raw)
            : null;

    private static Regex? TryBuild(string pattern)
    {
        try
        {
            return Build(pattern);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static Regex Build(string pattern) =>
        new(pattern, RegexOptions.CultureInvariant);

    private static void AnalyzeType(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;

        if (!IsEffectivelyPublic(type) || !IsHolder(type))
        {
            return;
        }

        foreach (var member in type.GetMembers().Where(IsHelperMember))
        {
            Report(context, type, member);
        }
    }

    private static void Report(SymbolAnalysisContext context, INamedTypeSymbol type, ISymbol member)
    {
        var name = type.Name + "." + member.Name;

        foreach (var location in member.Locations.Where(
            l => l.IsInSource && ChangedFileScope.Reports(context.Options, l.SourceTree!)))
        {
            var holderInSameTree = type.Locations.Where(l => l.SourceTree == location.SourceTree);
            context.ReportDiagnostic(
                Diagnostic.Create(Descriptors.NoDomainStaticHelper, location, holderInSameTree, name));
        }
    }

    private static bool IsEffectivelyPublic(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
        {
            if (current.DeclaredAccessibility != Accessibility.Public)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsHolder(INamedTypeSymbol type) =>
        type.TypeKind is TypeKind.Class or TypeKind.Struct or TypeKind.Interface
        && (type.IsStatic || !SelfAndBases(type).Any(t => t.GetMembers().Any(IsInstanceBehaviourOrState)));

    private static IEnumerable<INamedTypeSymbol> SelfAndBases(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type;
             current is not null && current.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType);
             current = current.BaseType)
        {
            yield return current;
        }
    }

    private static bool IsInstanceBehaviourOrState(ISymbol member) =>
        !member.IsStatic
        && !member.IsImplicitlyDeclared
        && member is not INamedTypeSymbol
        && member is not IMethodSymbol { MethodKind: MethodKind.Constructor };

    private static bool IsHelperMember(ISymbol member) =>
        member is IMethodSymbol method
        && method.IsStatic
        && method.DeclaredAccessibility == Accessibility.Public
        && !method.IsImplicitlyDeclared
        && IsHelperMethod(method);

    private static bool IsHelperMethod(IMethodSymbol method) =>
        method.MethodKind == MethodKind.Ordinary
        && !method.IsExtensionMethod
        && !method.IsAbstract
        && !method.IsVirtual
        && !IsErrorOrResultFactory(method)
        && !TakesDomainEnumFirst(method);

    /// <summary>
    /// Whether the method returns a type named <c>Error</c> or <c>Result</c>, of any arity and from
    /// any assembly, or a type deriving from one, such as <c>Result&lt;T&gt;</c> or
    /// <c>NotFoundError : Error</c>.
    /// </summary>
    private static bool IsErrorOrResultFactory(IMethodSymbol method)
    {
        for (var type = method.ReturnType; type is not null; type = type.BaseType)
        {
            if (ErrorOrResultTypeNames.Contains(type.Name))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TakesDomainEnumFirst(IMethodSymbol method) =>
        method.Parameters.FirstOrDefault()?.Type is { TypeKind: TypeKind.Enum } enumType
        && SymbolEqualityComparer.Default.Equals(enumType.ContainingAssembly, method.ContainingAssembly);
}
