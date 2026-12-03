using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Tvrmsmith.Analyzers;

/// <summary>
/// TVRM0009 <c>no-domain-static-helper</c>: a public static helper in a domain project, which pulls
/// behaviour away from the type it belongs to.
/// </summary>
/// <remarks>
/// <para>
/// Judged on symbols, not syntax, so a rewrite of the same thing cannot dodge it. A type is a
/// helper holder when it is a class, struct or interface that is either <c>static</c> or declares
/// no instance member other than constructors and nested types: a sealed class with a private
/// constructor, an abstract class, a record or struct holding only static methods all qualify. An
/// entity with instance state and a static factory does not.
/// </para>
/// <para>
/// In a holder that is public all the way out, each public static ordinary method that is not an
/// extension method is reported, and so is each public static field or property of a delegate
/// type, because <c>static readonly Func&lt;int, int&gt;</c> holds behaviour, not data. Constants,
/// other static fields and properties, and extension methods are exempt. Static abstract and
/// virtual interface members are contracts, not helpers, and are exempt too.
/// </para>
/// <para>
/// C# 14 extension blocks surface as nested types of <see cref="TypeKind"/> <c>Extension</c>, whose
/// static members do not report <see cref="IMethodSymbol.IsExtensionMethod"/>. The type-kind filter
/// is what keeps them silent.
/// </para>
/// <para>
/// A domain project is one whose assembly name matches the regex in
/// <see cref="DomainAssemblyPatternKey"/>. The scope is decided there and nowhere else.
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
    /// to a file. A missing, blank or unparseable value falls back to
    /// <see cref="DefaultDomainAssemblyPattern"/>: a blank pattern would match every assembly.
    /// </remarks>
    internal const string DomainAssemblyPatternKey = "tvrmsmith_domain_assembly_pattern";

    /// <summary>
    /// An assembly named <c>Domain</c>, or ending in the dot-segment <c>.Domain</c>. Deliberately
    /// misses <c>Acme.Domain.Tests</c>, where static test builders are legitimate.
    /// </summary>
    internal const string DefaultDomainAssemblyPattern = @"(^|\.)Domain$";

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
        assemblyName is not null && ReadPattern(options).IsMatch(assemblyName);

    private static Regex ReadPattern(AnalyzerConfigOptions options) =>
        options.TryGetValue(DomainAssemblyPatternKey, out var raw)
        && !string.IsNullOrWhiteSpace(raw)
        && TryBuild(raw) is { } configured
            ? configured
            : Build(DefaultDomainAssemblyPattern);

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

        foreach (var location in member.Locations.Where(l => l.IsInSource))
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
        && (type.IsStatic || !type.GetMembers().Any(IsInstanceBehaviourOrState));

    private static bool IsInstanceBehaviourOrState(ISymbol member) =>
        !member.IsStatic
        && !member.IsImplicitlyDeclared
        && member is not INamedTypeSymbol
        && member is not IMethodSymbol { MethodKind: MethodKind.Constructor };

    private static bool IsHelperMember(ISymbol member) =>
        member.IsStatic
        && member.DeclaredAccessibility == Accessibility.Public
        && !member.IsImplicitlyDeclared
        && member switch
        {
            IMethodSymbol method => IsHelperMethod(method),
            IFieldSymbol field => IsDelegate(field.Type),
            IPropertySymbol property => IsDelegate(property.Type),
            _ => false,
        };

    private static bool IsHelperMethod(IMethodSymbol method) =>
        method.MethodKind == MethodKind.Ordinary
        && !method.IsExtensionMethod
        && !method.IsAbstract
        && !method.IsVirtual;

    private static bool IsDelegate(ITypeSymbol type) => type.TypeKind == TypeKind.Delegate;
}
