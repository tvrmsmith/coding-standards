using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Tvrmsmith.Analyzers.Tests;

/// <summary>TVRM0013 <c>no-domain-static-helper</c>.</summary>
/// <remarks>
/// Sources mark each member that must be reported with <c>{|TVRM0013:...|}</c>. Tests that pin the
/// holder's additional location spell the spans out, because markup cannot express one.
/// </remarks>
public class NoDomainStaticHelperAnalyzerTests
{
    private const string DomainAssembly = "Acme.Orders.Domain";

    private static Task Run(string source, string assemblyName = DomainAssembly, string? pattern = null)
    {
        var test = new Test(assemblyName, pattern) { TestCode = source };
        return test.RunAsync(CancellationToken.None);
    }

    private static Task RunScoped(string source, bool fileChanged)
    {
        var config = "is_global = true\n"
            + "build_property.TvrmsmithAnalyzersScopeToChanged = true\n"
            + "tvrmsmith_scope_active = true\n"
            + (fileChanged ? "\n[/0/Test0.cs]\ntvrmsmith_changed_file = true\n" : string.Empty);
        var test = new Test(DomainAssembly, pattern: null) { TestCode = source };
        test.TestState.AnalyzerConfigFiles.Add(("/.globalconfig", config));
        return test.RunAsync(CancellationToken.None);
    }

    private static DiagnosticResult Expected(string name) =>
        new DiagnosticResult(DiagnosticIds.NoDomainStaticHelper, DiagnosticSeverity.Warning)
            .WithArguments(name);

    private const string Helper = """
        public static class PriceRules
        {
            public static decimal {|TVRM0013:Total|}(decimal net, decimal tax) => net + tax;
        }
        """;

    private const string SilentHelper = """
        public static class PriceRules
        {
            public static decimal Total(decimal net, decimal tax) => net + tax;
        }
        """;

    [Fact]
    public Task ReportsAPublicStaticMethodWithTheClassAsAdditionalLocation()
    {
        var test = new Test(DomainAssembly, null)
        {
            TestCode = """
                public static class PriceRules
                {
                    public static decimal Total(decimal net, decimal tax) => net + tax;
                }
                """,
        };
        test.ExpectedDiagnostics.Add(Expected("PriceRules.Total").WithSpan(3, 27, 3, 32).WithSpan(1, 21, 1, 31));
        return test.RunAsync(CancellationToken.None);
    }

    [Fact]
    public Task ReportsAGenericMethod() =>
        Run("""
            public static class Lists
            {
                public static T {|TVRM0013:First|}<T>(T[] items) => items[0];
            }
            """);

    [Fact]
    public Task ReportsAnAsyncMethod() =>
        Run("""
            using System.Threading.Tasks;
            public static class Loader
            {
                public static async Task<int> {|TVRM0013:LoadAsync|}() { await Task.Yield(); return 1; }
            }
            """);

    [Fact]
    public Task ReportsABlockBodiedMethod() =>
        Run("""
            public static class Clock
            {
                public static void {|TVRM0013:Tick|}() { }
            }
            """);

    [Fact]
    public Task ReportsAMethodOnAGenericHolder() =>
        Run("""
            public static class Holder<T>
            {
                public static T {|TVRM0013:Echo|}(T value) => value;
            }
            """);

    [Fact]
    public Task ReportsEachPartOfAPartialClassWithTheClassLocationFromItsOwnFile()
    {
        var test = new Test(DomainAssembly, null);
        test.TestState.Sources.Add(("/A.cs", """
            public static partial class PriceRules
            {
                public static int A() => 1;
            }
            """));
        test.TestState.Sources.Add(("/B.cs", """
            public static partial class PriceRules
            {
                public static int B() => 2;
            }
            """));
        test.ExpectedDiagnostics.Add(Expected("PriceRules.A").WithSpan("/A.cs", 3, 23, 3, 24).WithSpan("/A.cs", 1, 29, 1, 39));
        test.ExpectedDiagnostics.Add(Expected("PriceRules.B").WithSpan("/B.cs", 3, 23, 3, 24).WithSpan("/B.cs", 1, 29, 1, 39));
        return test.RunAsync(CancellationToken.None);
    }

    [Fact]
    public Task ReportsASealedClassWithAPrivateConstructorAndOnlyStaticMethods() =>
        Run("""
            public sealed class PriceRules
            {
                private PriceRules() { }
                public static decimal {|TVRM0013:Total|}(decimal net, decimal tax) => net + tax;
            }
            """);

    [Fact]
    public Task ReportsAnAbstractClassWithOnlyStaticMethods() =>
        Run("""
            public abstract class PriceRules
            {
                public static decimal {|TVRM0013:Total|}(decimal net, decimal tax) => net + tax;
            }
            """);

    [Fact]
    public Task ReportsARecordWithNoInstanceMembers() =>
        Run("""
            public record PriceRules
            {
                public static decimal {|TVRM0013:Total|}(decimal net, decimal tax) => net + tax;
            }
            """);

    [Fact]
    public Task ReportsAStructWithNoInstanceMembers() =>
        Run("""
            public struct PriceRules
            {
                public static decimal {|TVRM0013:Total|}(decimal net, decimal tax) => net + tax;
            }
            """);

    [Fact]
    public Task ReportsAStaticNonAbstractInterfaceMethod() =>
        Run("""
            public interface IPriceRules
            {
                public static decimal {|TVRM0013:Total|}(decimal net, decimal tax) => net + tax;
            }
            """);

    [Fact]
    public Task ReportsAPublicStaticClassNestedInAPublicEntity() =>
        Run("""
            public class Order
            {
                public int Id { get; set; }
                public static class Rules
                {
                    public static bool {|TVRM0013:IsValid|}(int id) => id > 0;
                }
            }
            """);

    [Fact]
    public Task ReportsOnlyThePlainMethodInAClassMixingExtensionMethods() =>
        Run("""
            public static class Money
            {
                public static decimal Doubled(this decimal value) => value * 2;
                public static decimal {|TVRM0013:Sum|}(decimal a, decimal b) => a + b;
            }
            """);

    [Fact]
    public Task SilentOnAStaticReadonlyDelegateField() =>
        Run("""
            using System;
            public static class Maths
            {
                public static readonly Func<int, int> Double = x => x * 2;
            }
            """);

    [Fact]
    public Task SilentOnAStaticDelegateProperty() =>
        Run("""
            using System;
            public static class Hooks
            {
                public static Action OnSave { get; } = () => { };
            }
            """);

    [Fact]
    public Task SilentOnACustomDelegateTypedStaticReadonlyField() =>
        Run("""
            public delegate int Pricer(int net);
            public static class Pricers
            {
                public static readonly Pricer Flat = net => net;
            }
            """);

    [Fact]
    public Task ReportsTheMethodButNotTheDelegateFieldBesideIt() =>
        Run("""
            using System;
            public static class Maths
            {
                public static readonly Func<int, int> Double = x => x * 2;
                public static int {|TVRM0013:Triple|}(int x) => x * 3;
            }
            """);

    [Fact]
    public Task SilentOnConstantsOnly() =>
        Run("""
            public static class Limits
            {
                public const int MaxItems = 10;
                public const string Currency = "GBP";
            }
            """);

    [Fact]
    public Task SilentOnStaticReadonlyDataFields() =>
        Run("""
            using System;
            public static class Defaults
            {
                public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
                public static readonly string[] Regions = { "eu", "us" };
            }
            """);

    [Fact]
    public Task SilentOnNonDelegateStaticProperties() =>
        Run("""
            public static class Defaults
            {
                public static int Retries { get; } = 3;
            }
            """);

    [Fact]
    public Task SilentOnAPureExtensionMethodClass() =>
        Run("""
            public static class MoneyExtensions
            {
                public static decimal Doubled(this decimal value) => value * 2;
                public static decimal Halved(this decimal value) => value / 2;
            }
            """);

    [Fact]
    public Task SilentOnAnInternalStaticClass() =>
        Run("""
            internal static class PriceRules
            {
                public static decimal Total(decimal net, decimal tax) => net + tax;
            }
            """);

    [Fact]
    public Task SilentOnAPublicStaticClassNestedInAnInternalClass() =>
        Run("""
            internal class Order
            {
                public static class Rules
                {
                    public static bool IsValid(int id) => id > 0;
                }
            }
            """);

    [Fact]
    public Task SilentOnNonPublicStaticMethods() =>
        Run("""
            public static class PriceRules
            {
                internal static decimal Total(decimal net, decimal tax) => net + tax;
                private static decimal Tax(decimal net) => net / 5;
            }
            """);

    [Fact]
    public Task SilentOnAnEntityWithAStaticFactory() =>
        Run("""
            public sealed class Order
            {
                private Order(int id) => Id = id;
                public int Id { get; }
                public static Order Create(int id) => new(id);
            }
            """);

    [Fact]
    public Task SilentOnAnEntityThatInheritsItsStateAndHasAStaticFactory() =>
        Run("""
            using System;
            public abstract class Entity
            {
                protected Entity(Guid id) => Id = id;
                public Guid Id { get; }
            }

            public sealed class Order : Entity
            {
                private Order(Guid id) : base(id) { }
                public static Order Create() => new(Guid.NewGuid());
            }
            """);

    [Fact]
    public Task SilentOnARecordThatInheritsItsStateAndHasAStaticFactory() =>
        Run("""
            using System;
            public abstract record DomainEvent(Guid Id);

            public sealed record OrderPlaced(Guid Id) : DomainEvent(Id)
            {
                public static OrderPlaced For(Guid orderId) => new(orderId);
            }
            """);

    [Fact]
    public Task SilentOnAnEntityWhoseBaseOnlyHasInstanceBehaviour() =>
        Run("""
            public abstract class Entity
            {
                public override string ToString() => GetType().Name;
            }

            public sealed class Order : Entity
            {
                public static Order Create() => new();
            }
            """);

    [Fact]
    public Task ReportsAHelperWhoseBaseIsAnotherHelperHolder() =>
        Run("""
            public abstract class RulesBase
            {
                public static int {|TVRM0013:Seed|}() => 1;
            }

            public sealed class PriceRules : RulesBase
            {
                private PriceRules() { }
                public static decimal {|TVRM0013:Total|}(decimal net, decimal tax) => net + tax;
            }
            """);

    [Fact]
    public Task SilentOnAStaticAbstractInterfaceMember() =>
        Run("""
            public interface IParsable<TSelf>
            {
                static abstract TSelf Parse(string text);
            }
            """);

    [Fact]
    public Task SilentOnAStaticConstructor() =>
        Run("""
            public static class Registry
            {
                public static readonly int Seed;
                static Registry() => Seed = 1;
            }
            """);

    [Fact]
    public Task SilentOnAnEnum() =>
        Run("""
            public enum Status { Open, Closed }
            """);

    [Fact]
    public Task SilentOnGeneratedCode() =>
        Run("""
            // <auto-generated/>
            public static class PriceRules
            {
                public static decimal Total(decimal net, decimal tax) => net + tax;
            }
            """);

    [Fact]
    public Task SilentOnAnErrorCatalogReturningErrorAndResultTypes() =>
        Run("""
            public class Error { }
            public sealed class NotFoundError : Error { }
            public class Result { }
            public sealed class Result<T> : Result { }

            public static class OrderErrors
            {
                public static Error Missing(int id) => new();
                public static NotFoundError NotFound(int id) => new();
                public static Result Failed() => new();
                public static Result<int> Rejected(int id) => new();
            }
            """);

    [Fact]
    public Task ReportsAnErrorCatalogMethodReturningAnythingElse() =>
        Run("""
            public static class OrderErrors
            {
                public static string {|TVRM0013:MissingMessage|}(int id) => "missing";
            }
            """);

    [Fact]
    public Task ReportsAHelperReturningAResultOutsideAnErrorCatalog() =>
        Run("""
            public class Error { }
            public class Result { }
            public sealed class Result<T> : Result { }
            public sealed class Order { }

            public static class OrderRules
            {
                public static Result<Order> {|TVRM0013:Place|}(Order order, decimal total) => new();
                public static Error {|TVRM0013:Validate|}(Order order) => new();
            }
            """);

    [Fact]
    public Task ReportsAHelperWhoseFirstParameterIsAnEnumOfTheSameProject() =>
        Run("""
            public enum Status { Open, Closed }

            public static class StatusRules
            {
                public static bool {|TVRM0013:IsTerminal|}(Status status, int attempts) => status == Status.Closed;
            }
            """);

    [Fact]
    public Task SilentOnAnExtensionMethodOnAnEnumOfTheSameProject() =>
        Run("""
            public enum Status { Open, Closed }

            public static class StatusRules
            {
                public static bool IsTerminal(this Status status, int attempts) => status == Status.Closed;
            }
            """);

    [Fact]
    public Task ReportsAHelperWhoseFirstParameterIsAnEnumOfAnotherAssembly() =>
        Run("""
            public static class Calendar
            {
                public static bool {|TVRM0013:IsWeekend|}(System.DayOfWeek day) => day == System.DayOfWeek.Sunday;
            }
            """);

    [Fact]
    public Task ReportsAHelperTakingAnEnumOfTheSameProjectAfterItsFirstParameter() =>
        Run("""
            public enum Status { Open, Closed }

            public static class StatusRules
            {
                public static bool {|TVRM0013:IsTerminal|}(int attempts, Status status) => status == Status.Closed;
            }
            """);

    [Fact]
    public Task SilentOutsideADomainAssembly() => Run(SilentHelper, "Acme.Orders.Api");

    [Theory]
    [InlineData("Acme.Domain.Orders")]
    [InlineData("Domain.Orders")]
    public Task ReportsInAnAssemblyWithADomainSegmentBeforeTheLast(string assemblyName) =>
        Run(Helper, assemblyName);

    [Theory]
    [InlineData("Acme.DomainModel")]
    [InlineData("Acme.CoreDomain")]
    public Task SilentInAnAssemblyWhereDomainIsOnlyPartOfASegment(string assemblyName) =>
        Run(SilentHelper, assemblyName);

    [Fact]
    public Task SilentInATestAssemblyWithADomainSegmentBeforeTheLast() =>
        Run(SilentHelper, "Acme.Domain.Orders.Tests");

    [Fact]
    public Task ReportsInADomainTestAssemblyWhenAConfiguredPatternIncludesIt() =>
        Run(Helper, "Acme.Orders.Domain.Tests", @"\.Domain\.Tests$");

    [Fact]
    public Task SilentInADomainTestAssembly() => Run(SilentHelper, "Acme.Orders.Domain.Tests");

    [Theory]
    [InlineData("Acme.Domain.Test")]
    [InlineData("Acme.Domain.Testing")]
    [InlineData("Acme.Domain.IntegrationTest")]
    [InlineData("Acme.Domain.IntegrationTests")]
    [InlineData("Acme.Domain.TestHelpers")]
    [InlineData("Acme.Domain.Test2")]
    [InlineData("Acme.Test.Domain")]
    public Task SilentInADomainAssemblyWithATestNamedSegment(string assemblyName) =>
        Run(SilentHelper, assemblyName);

    [Theory]
    [InlineData("Acme.Domain.Testimonials")]
    [InlineData("Acme.Domain.Contest")]
    [InlineData("Acme.Domain.Latest")]
    [InlineData("Acme.Domain.Testable")]
    [InlineData("Acme.Domain.Tests2")]
    [InlineData("Acme.Domain.tests")]
    public Task ReportsInADomainAssemblyWhoseSegmentOnlyLooksTestNamed(string assemblyName) =>
        Run(Helper, assemblyName);

    [Fact]
    public Task ReportsInAnAssemblyNamedDomain() => Run(Helper, "Domain");

    [Fact]
    public Task ReportsInAnAssemblyMatchingAConfiguredPattern() => Run(Helper, "Acme.Core", @"^Acme\.Core$");

    [Fact]
    public Task SilentInTheDefaultDomainAssemblyWhenAConfiguredPatternExcludesIt() =>
        Run(SilentHelper, DomainAssembly, @"^Acme\.Core$");

    [Theory]
    [InlineData("")]
    [InlineData("(")]
    public Task ReportsUnderTheDefaultPatternWhenTheConfiguredOneIsUnusable(string pattern) =>
        Run(Helper, DomainAssembly, pattern);

    [Theory]
    [InlineData("")]
    [InlineData("(")]
    public Task SilentOutsideTheDefaultPatternWhenTheConfiguredOneIsUnusable(string pattern) =>
        Run(SilentHelper, "Acme.Orders.Api", pattern);

    [Fact]
    public Task ReportsOnAChangedFileOfAScopedBuild() => RunScoped(Helper, fileChanged: true);

    [Fact]
    public Task SilentOnAnUnchangedFileOfAScopedBuild() => RunScoped(SilentHelper, fileChanged: false);

    private sealed class Test : CSharpAnalyzerTest<NoDomainStaticHelperAnalyzer, DefaultVerifier>
    {
        public Test(string assemblyName, string? pattern)
        {
            ReferenceAssemblies = ReferenceAssemblies.Net.Net80;
            SolutionTransforms.Add((solution, projectId) => solution.WithProjectAssemblyName(projectId, assemblyName));

            if (pattern is not null)
            {
                TestState.AnalyzerConfigFiles.Add((
                    "/.globalconfig",
                    $"is_global = true\n{NoDomainStaticHelperAnalyzer.DomainAssemblyPatternKey} = {pattern}\n"));
            }
        }
    }
}
