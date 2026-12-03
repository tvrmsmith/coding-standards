using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Tvrmsmith.Analyzers.Tests;

/// <summary>TVRM0010 <c>no-subtype-branching</c>.</summary>
/// <remarks>
/// Every syntactic form fires against <c>Shape</c>, a class hierarchy, and stays silent against
/// <c>Outcome</c>, a record union tested from outside it. Sources mark each expected report with
/// <c>[|...|]</c>.
/// </remarks>
public class NoSubtypeBranchingAnalyzerTests
{
    private const string Hierarchies = """

        public abstract class Shape { }
        public sealed class Circle : Shape { public double Radius { get; init; } }
        public sealed class Square : Shape { }

        public abstract record Outcome
        {
            public sealed record Done(int Value) : Outcome;
            public sealed record Failed(string Reason) : Outcome;
        }

        public interface IDrawable { }
        public interface IResizable : IDrawable { }
        """;

    private static Task Run(string source, params DiagnosticResult[] expected)
    {
        var test = new Test { TestCode = "#nullable enable\nusing System; using System.Linq; using System.Collections.Generic;\n" + source + Hierarchies };
        test.ExpectedDiagnostics.AddRange(expected);
        return test.RunAsync(CancellationToken.None);
    }

    [Fact]
    public Task FiresOnASwitchOverAClassHierarchyNamingTheBaseAndTheSubtype() =>
        Run("""
            class Geometry
            {
                double Area(Shape shape) => shape switch
                {
                    {|#0:Circle c|} => c.Radius * c.Radius * Math.PI,
                    {|#1:Square|} => 1,
                    _ => 0,
                };
            }
            """,
            Expect.Diagnostic(Descriptors.NoSubtypeBranching).WithLocation(0).WithArguments("Shape", "Circle"),
            Expect.Diagnostic(Descriptors.NoSubtypeBranching).WithLocation(1).WithArguments("Shape", "Square"));

    [Fact]
    public Task SilentOnACallerSwitchingOverARecordOutcomeUnion() =>
        Run("""
            class Handler
            {
                Outcome Run() => new Outcome.Done(1);

                string Describe() => Run() switch
                {
                    Outcome.Done done => done.Value.ToString(),
                    Outcome.Failed failed => failed.Reason,
                    _ => "",
                };
            }
            """);

    [Fact]
    public Task FiresWhenARecordBaseTestsWhichOfItsSubtypesThisIs() =>
        Run("""
            abstract record Command
            {
                public sealed record Start : Command;
                public sealed record Stop : Command;

                public string Verb() => this switch
                {
                    {|#0:Start|} => "start",
                    _ => "stop",
                };

                public bool IsStop => {|#1:this is Stop|};
            }
            """,
            Expect.Diagnostic(Descriptors.NoSubtypeBranching).WithLocation(0).WithArguments("Command", "Command.Start"),
            Expect.Diagnostic(Descriptors.NoSubtypeBranching).WithLocation(1).WithArguments("Command", "Command.Stop"));

    [Fact]
    public Task FiresWhenARecordSubtypeTestsASiblingThroughTheBase() =>
        Run("""
            abstract record Step
            {
                public Step? Next { get; init; }
            }

            sealed record Last : Step;

            sealed record Middle : Step
            {
                public bool Ends => [|Next is Last|];
            }
            """);

    [Fact]
    public Task FiresOnASwitchStatementCaseLabel() =>
        Run("""
            class C
            {
                int M(Shape shape)
                {
                    switch (shape)
                    {
                        case [|Circle c|]:
                            return 1;
                        case [|Square|]:
                            return 2;
                        default:
                            return 0;
                    }
                }
            }
            """);

    [Fact]
    public Task SilentOnASwitchStatementOverARecordUnion() =>
        Run("""
            class C
            {
                int M(Outcome outcome)
                {
                    switch (outcome)
                    {
                        case Outcome.Done done:
                            return done.Value;
                        default:
                            return 0;
                    }
                }
            }
            """);

    [Fact]
    public Task FiresOnARecursivePattern() =>
        Run("""
            class C
            {
                bool M(Shape shape) => shape is [|Circle { Radius: > 1 }|];
            }
            """);

    [Fact]
    public Task SilentOnARecursivePatternOverARecordUnion() =>
        Run("""
            class C
            {
                bool M(Outcome outcome) => outcome is Outcome.Done { Value: > 1 };
            }
            """);

    [Fact]
    public Task FiresOnASubtypeNestedInAPropertyPattern() =>
        Run("""
            class Frame { public Shape Content { get; init; } = null!; }

            class C
            {
                bool M(Frame frame) => frame is { Content: [|Circle|] };
            }
            """);

    [Fact]
    public Task FiresOnANegatedPattern() =>
        Run("""
            class C
            {
                bool M(Shape shape) => shape is not [|Circle|];
            }
            """);

    [Fact]
    public Task SilentOnANegatedPatternOverARecordUnion() =>
        Run("""
            class C
            {
                bool M(Outcome outcome) => outcome is not Outcome.Done;
            }
            """);

    [Fact]
    public Task FiresOnIsWithAType() =>
        Run("""
            class C
            {
                bool M(Shape shape) => [|shape is Circle|];
            }
            """);

    [Fact]
    public Task SilentOnIsWithATypeOverARecordUnion() =>
        Run("""
            class C
            {
                bool M(Outcome outcome) => outcome is Outcome.Done;
            }
            """);

    [Fact]
    public Task FiresOnIsWithADeclaration() =>
        Run("""
            class C
            {
                double M(Shape shape) => shape is [|Circle circle|] ? circle.Radius : 0;
            }
            """);

    [Fact]
    public Task FiresOnAs() =>
        Run("""
            class C
            {
                Circle? M(Shape shape) => [|shape as Circle|];
            }
            """);

    [Fact]
    public Task SilentOnAsOverARecordUnion() =>
        Run("""
            class C
            {
                Outcome.Done? M(Outcome outcome) => outcome as Outcome.Done;
            }
            """);

    [Fact]
    public Task FiresOnOfType() =>
        Run("""
            class C
            {
                IEnumerable<Circle> M(List<Shape> shapes) => [|shapes.OfType<Circle>()|];

                IEnumerable<Square> N(Shape[] shapes) => [|Enumerable.OfType<Square>(shapes)|];
            }
            """);

    [Fact]
    public Task SilentOnOfTypeOverARecordUnionOrObjects() =>
        Run("""
            class C
            {
                IEnumerable<Outcome.Done> M(List<Outcome> outcomes) => outcomes.OfType<Outcome.Done>();

                IEnumerable<Circle> N(List<object> items) => items.OfType<Circle>();
            }
            """);

    [Fact]
    public Task FiresOnGetTypeComparedWithTypeOf() =>
        Run("""
            class C
            {
                bool M(Shape shape) => [|shape.GetType() == typeof(Circle)|];

                bool N(Shape shape) => [|typeof(Square) != shape.GetType()|];
            }
            """);

    [Fact]
    public Task SilentOnGetTypeOverARecordUnionOrTheBaseItself() =>
        Run("""
            class C
            {
                bool M(Outcome outcome) => outcome.GetType() == typeof(Outcome.Done);

                bool N(Shape shape) => shape.GetType() == typeof(Shape);
            }
            """);

    [Fact]
    public Task FiresOnIsAssignableFrom() =>
        Run("""
            class C
            {
                bool M(Shape shape) => [|typeof(Circle).IsAssignableFrom(shape.GetType())|];
            }
            """);

    [Fact]
    public Task SilentOnIsAssignableFromOverARecordUnion() =>
        Run("""
            class C
            {
                bool M(Outcome outcome) => typeof(Outcome.Done).IsAssignableFrom(outcome.GetType());
            }
            """);

    [Fact]
    public Task FiresOnIsInstanceOfType() =>
        Run("""
            class C
            {
                bool M(Shape shape) => [|typeof(Circle).IsInstanceOfType(shape)|];
            }
            """);

    [Fact]
    public Task SilentOnIsInstanceOfTypeOverARecordUnion() =>
        Run("""
            class C
            {
                bool M(Outcome outcome) => typeof(Outcome.Done).IsInstanceOfType(outcome);
            }
            """);

    [Fact]
    public Task FiresOnIsSubclassOf() =>
        Run("""
            class C
            {
                bool M(Shape shape) => [|shape.GetType().IsSubclassOf(typeof(Circle))|];
            }
            """);

    [Fact]
    public Task SilentOnIsSubclassOfOverARecordUnion() =>
        Run("""
            class C
            {
                bool M(Outcome outcome) => outcome.GetType().IsSubclassOf(typeof(Outcome.Done));
            }
            """);

    [Fact]
    public Task SilentOnObjectAndValueTypes() =>
        Run("""
            class C
            {
                bool M(object value) => value is Circle;

                bool N(int value) => value is 3;

                bool O(object value) => value is int;
            }
            """);

    [Fact]
    public Task SilentOnABaseDeclaredInAnotherAssembly() =>
        Run("""
            sealed class TooLarge : Exception { }

            class C
            {
                bool M(Exception error) => error is TooLarge || error is ArgumentException;
            }
            """);

    [Fact]
    public Task SilentOnAnInterfaceCapabilityProbe() =>
        Run("""
            sealed class Canvas : IResizable { }

            class C
            {
                bool M(IDrawable drawable) => drawable is IResizable || drawable is Canvas;

                bool N(Shape shape) => shape is IDrawable;
            }
            """);

    [Fact]
    public Task SilentOnACastWithNoTest() =>
        Run("""
            class C
            {
                double M(Shape shape) => ((Circle)shape).Radius;
            }
            """);

    [Fact]
    public Task SilentOnTestsThatAreNotForASubtype() =>
        Run("""
            class C
            {
                bool M(Shape? shape) => shape is null || shape is Shape || shape is var _ || shape is { };
            }
            """);

    [Fact]
    public Task SilentInGeneratedCode()
    {
        var test = new Test();
        test.TestState.Sources.Add(("Shapes.g.cs", """
            class C
            {
                bool M(Shape shape) => shape is Circle;
            }
            """ + Hierarchies));
        return test.RunAsync(CancellationToken.None);
    }

    private sealed class Test : CSharpAnalyzerTest<NoSubtypeBranchingAnalyzer, DefaultVerifier>
    {
        public Test() => ReferenceAssemblies = ReferenceAssemblies.Net.Net80;
    }
}
