using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Tvrmsmith.Analyzers.Tests;

/// <summary>Which CA1505 reports <see cref="MigrationMaintainabilitySuppressor"/> suppresses.</summary>
/// <remarks>
/// The real CA1505 ships in the SDK, not in a package these tests load, so
/// <see cref="ReportsEveryClassAndMethod"/> stands in for it. <c>verify-severities.sh</c> proves
/// the suppressor against the real one.
/// </remarks>
public class MigrationMaintainabilitySuppressorTests
{
    private const string HandWrittenHalf = """
        using Microsoft.EntityFrameworkCore.Migrations;

        public partial class AddExtra : Migration
        {
            protected override void Up(MigrationBuilder migrationBuilder) { }
        }
        """;

    private const string OtherHalf = """
        partial class AddExtra
        {
        }
        """;

    private static readonly string EntityFrameworkCoreVersion = Assembly.GetExecutingAssembly()
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "EntityFrameworkCoreVersion")
        .Value!;

    [Fact]
    public async Task SuppressesOnlyTheClassReportOfAMigrationWithAGeneratedHalf() =>
        Assert.Equal(["Up"], await Kept(("AddExtra.cs", HandWrittenHalf), ("AddExtra.Designer.cs", OtherHalf)));

    [Fact]
    public async Task SuppressesTheClassReportOfAMigrationThatDerivesThroughAProjectBaseClass() =>
        Assert.Equal(
            ["ProjectMigration", "Up"],
            await Kept(
                ("ProjectMigration.cs", "public abstract class ProjectMigration : Microsoft.EntityFrameworkCore.Migrations.Migration { }"),
                ("AddExtra.cs", HandWrittenHalf.Replace(": Migration", ": ProjectMigration")),
                ("AddExtra.Designer.cs", OtherHalf)));

    [Fact]
    public async Task KeepsTheClassReportOfAMigrationWithNoGeneratedHalf() =>
        Assert.Equal(["AddExtra", "Up"], await Kept(("AddExtra.cs", HandWrittenHalf), ("AddExtra.Model.cs", OtherHalf)));

    [Fact]
    public async Task KeepsTheClassReportOfAClassThatIsNotAMigration() =>
        Assert.Equal(
            ["AddExtra"],
            await Kept(("AddExtra.cs", "public partial class AddExtra { }"), ("AddExtra.Designer.cs", OtherHalf)));

    /// <summary>The names whose CA1505 report survives.</summary>
    private static async Task<IEnumerable<string>> Kept(params (string Path, string Source)[] files)
    {
        var references = await ReferenceAssemblies.Net.Net80
            .AddPackages([new PackageIdentity("Microsoft.EntityFrameworkCore.Relational", EntityFrameworkCoreVersion)])
            .ResolveAsync(LanguageNames.CSharp, CancellationToken.None);
        var compilation = CSharpCompilation.Create(
            "Orders.Data",
            files.Select(file => CSharpSyntaxTree.ParseText(file.Source, path: file.Path)),
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

        var diagnostics = await compilation
            .WithAnalyzers([new ReportsEveryClassAndMethod(), new MigrationMaintainabilitySuppressor()])
            .GetAnalyzerDiagnosticsAsync();
        return diagnostics.Select(diagnostic => diagnostic.GetMessage()).Order();
    }

#pragma warning disable RS1029, RS1036, RS1038, RS1041, RS2008 // A stub for these tests, never shipped.
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    private sealed class ReportsEveryClassAndMethod : DiagnosticAnalyzer
    {
        private static readonly DiagnosticDescriptor Rule =
            new("CA1505", "Stub", "{0}", "Stub", DiagnosticSeverity.Warning, isEnabledByDefault: true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [Rule];

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterSymbolAction(
                symbol => symbol.ReportDiagnostic(Diagnostic.Create(Rule, symbol.Symbol.Locations[0], symbol.Symbol.Name)),
                SymbolKind.NamedType,
                SymbolKind.Method);
        }
    }
#pragma warning restore RS1029, RS1036, RS1038, RS1041, RS2008
}
