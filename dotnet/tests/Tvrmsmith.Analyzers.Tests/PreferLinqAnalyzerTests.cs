using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Tvrmsmith.Analyzers.Tests;

/// <summary>TVRM0014 to TVRM0018, the <c>prefer-linq-*</c> rules.</summary>
/// <remarks>
/// Each snippet is the body of a class in a production assembly, behind the usings below, and
/// marks each loop that must be reported with <c>{|TVRM00xx:foreach|}</c>. Tests that pin the
/// additional location spell the spans out, because markup cannot express one.
/// </remarks>
public class PreferLinqAnalyzerTests
{
    private const string ProductionAssembly = "Acme.Orders";

    private const string Usings = """
        using System;
        using System.Collections;
        using System.Collections.Generic;
        using System.Linq;
        using System.Threading.Tasks;

        """;

    private static Task Run(string members, string assemblyName = ProductionAssembly)
    {
        var test = new Test(assemblyName) { TestCode = Usings + "public class Subject\n{\n" + members + "\n}\n" };
        return test.RunAsync(CancellationToken.None);
    }

    private static Task RunScoped(string members, bool fileChanged)
    {
        var config = "is_global = true\n"
            + "build_property.TvrmsmithAnalyzersScopeToChanged = true\n"
            + "tvrmsmith_scope_active = true\n"
            + (fileChanged ? "\n[/0/Test0.cs]\ntvrmsmith_changed_file = true\n" : string.Empty);
        var test = new Test(ProductionAssembly) { TestCode = Usings + "public class Subject\n{\n" + members + "\n}\n" };
        test.TestState.AnalyzerConfigFiles.Add(("/.globalconfig", config));
        return test.RunAsync(CancellationToken.None);
    }

    private const string Accumulate = """
        public static List<string> Names(IEnumerable<int> ids)
        {
            var names = new List<string>();
            {|TVRM0014:foreach|} (var id in ids)
            {
                var name = "item " + id;
                names.Add(name.Trim());
            }
            return names;
        }
        """;

    [Fact]
    public Task ReportsTheLoopKeywordWithTheAddAsAdditionalLocation()
    {
        var test = new Test(ProductionAssembly)
        {
            TestCode = """
                using System.Collections.Generic;
                public class Subject
                {
                    public static List<string> Names(IEnumerable<int> ids)
                    {
                        var names = new List<string>();
                        foreach (var id in ids)
                            names.Add(id.ToString());
                        return names;
                    }
                }
                """,
        };
        test.ExpectedDiagnostics.Add(
            new DiagnosticResult(DiagnosticIds.PreferLinqProjection, DiagnosticSeverity.Warning)
                .WithSpan(7, 9, 7, 16)
                .WithSpan(8, 13, 8, 38)
                .WithArguments("names", "Select(...).ToList()"));
        return test.RunAsync(CancellationToken.None);
    }

    [Fact]
    public Task ReportsAListFilledByAMappingLoop() => Run(Accumulate);

    [Fact]
    public Task ReportsAGuardedAdd() =>
        Run("""
            public static List<int> Positives(int[] values)
            {
                var result = new List<int>(values.Length);
                {|TVRM0014:foreach|} (var value in values)
                {
                    if (value > 0)
                    {
                        result.Add(value);
                    }
                }
                return result;
            }
            """);

    [Fact]
    public Task ReportsAnAddRangeAndASetAndACollectionExpression() =>
        Run("""
            public static List<int> Flatten(List<int[]> groups)
            {
                List<int> all = [];
                {|TVRM0014:foreach|} (var group in groups) all.AddRange(group);
                return all;
            }

            public static HashSet<string> Keys(IEnumerable<string> raw)
            {
                var keys = new HashSet<string>(StringComparer.Ordinal);
                {|TVRM0014:foreach|} (var key in raw) keys.Add(key.ToUpperInvariant());
                return keys;
            }
            """);

    [Fact]
    public Task ReportsASumAndAGuardedSum() =>
        Run("""
            public static decimal Total(IEnumerable<decimal> prices, bool[] flags)
            {
                var total = 0m;
                {|TVRM0015:foreach|} (var price in prices) total += price * 2;

                var trues = 0;
                {|TVRM0016:foreach|} (var flag in flags)
                {
                    if (flag) trues += 1;
                }

                return total + trues;
            }
            """);

    [Fact]
    public Task ReportsEveryCounterIncrement() =>
        Run("""
            public static long Counts(string[] words)
            {
                var a = 0;
                {|TVRM0016:foreach|} (var word in words) a++;

                long b = 0;
                {|TVRM0016:foreach|} (var word in words)
                {
                    var length = word.Length;
                    if (length > 3) ++b;
                }

                return a + b;
            }
            """);

    [Fact]
    public Task ReportsAnyAndAll() =>
        Run("""
            public static bool HasNegative(IEnumerable<int> values)
            {
                {|TVRM0017:foreach|} (var value in values)
                {
                    if (value < 0) return true;
                }
                return false;
            }

            public static bool AllShort(List<string> words)
            {
                {|TVRM0017:foreach|} (var word in words)
                {
                    if (word.Length > 10)
                    {
                        return false;
                    }
                }
                return true;
            }
            """);

    [Fact]
    public Task ReportsADictionaryFilledByAdd() =>
        Run("""
            public static Dictionary<int, string> ById(IEnumerable<(int Id, string Name)> rows)
            {
                var byId = new Dictionary<int, string>();
                {|TVRM0018:foreach|} (var row in rows) byId.Add(row.Id, row.Name);
                return byId;
            }
            """);

    [Fact]
    public Task ReportsAnExplicitlyTypedLoopVariableOfTheElementType() =>
        Run("""
            public static List<string> Upper(List<string> words)
            {
                var upper = new List<string>();
                {|TVRM0014:foreach|} (string word in words) upper.Add(word.ToUpperInvariant());
                return upper;
            }
            """);

    [Fact]
    public Task StaysSilentWhenTheLoopCastsEachElement() =>
        Run("""
            public class Animal
            {
                public bool Loud;
            }

            public class Dog : Animal
            {
                public string Bark() => "woof";
            }

            public static List<string> Barks(List<Animal> animals)
            {
                var barks = new List<string>();
                foreach (Dog dog in animals) barks.Add(dog.Bark());
                return barks;
            }

            public static bool AnyLoudDog(List<Animal> animals)
            {
                foreach (Dog dog in animals)
                {
                    if (dog.Loud) return true;
                }
                return false;
            }

            public static long Widened(List<int> values)
            {
                long total = 0;
                foreach (long value in values) total += value;
                return total;
            }
            """);

    [Fact]
    public Task StaysSilentWhenTheCoreConvertsWhatItAdds() =>
        Run("""
            public class Animal
            {
            }

            public class Dog : Animal
            {
            }

            public static List<long> Longs(List<int> values)
            {
                var longs = new List<long>();
                foreach (var value in values) longs.Add(value);
                return longs;
            }

            public static List<int?> Nullables(List<int> values)
            {
                var maybe = new List<int?>();
                foreach (var value in values) maybe.Add(value);
                return maybe;
            }

            public static HashSet<Animal> Pack(List<Dog> dogs)
            {
                var pack = new HashSet<Animal>();
                foreach (var dog in dogs) pack.Add(dog);
                return pack;
            }

            public static List<Animal> Kennels(List<List<Dog>> kennels)
            {
                var all = new List<Animal>();
                foreach (var kennel in kennels) all.AddRange(kennel);
                return all;
            }

            public static Dictionary<string, long> Lengths(string[] words)
            {
                var lengths = new Dictionary<string, long>();
                foreach (var word in words) lengths.Add(word, word.Length);
                return lengths;
            }

            public static double Total(List<int> values)
            {
                long sum = 0;
                foreach (var value in values) sum += value;

                double ratio = 0;
                foreach (var value in values) ratio += value;

                return sum + ratio;
            }
            """);

    [Fact]
    public Task StaysSilentOnTheIssuesLoopWithALazyFetchAndAnEarlyReturn() =>
        Run("""
            public static async Task<List<string>?> Summaries(IEnumerable<int?> ids)
            {
                Dictionary<int, string>? catalog = null;
                var lines = new List<string>();
                foreach (var id in ids)
                {
                    var name = id?.ToString();
                    if (name is null && id is { } known)
                    {
                        catalog ??= await LoadCatalogAsync();
                        if (catalog is null) return null;
                        name = catalog.GetValueOrDefault(known);
                    }

                    lines.Add(name ?? "item");
                }
                return lines;
            }

            private static Task<Dictionary<int, string>?> LoadCatalogAsync() =>
                Task.FromResult<Dictionary<int, string>?>(new Dictionary<int, string>());
            """);

    [Fact]
    public Task StaysSilentWhenTheBodyAwaits() =>
        Run("""
            public static async Task<List<string>> Load(IEnumerable<int> ids)
            {
                var names = new List<string>();
                foreach (var id in ids)
                {
                    var name = await Task.FromResult(id.ToString());
                    names.Add(name);
                }
                return names;
            }

            public static async Task<List<int>> Stream(IAsyncEnumerable<int> ids)
            {
                var all = new List<int>();
                await foreach (var id in ids) all.Add(id);
                return all;
            }
            """);

    [Fact]
    public Task StaysSilentWhenTheBodyDoesAnythingElse() =>
        Run("""
            public static List<int> Mixed(int[] values)
            {
                var kept = new List<int>();
                foreach (var value in values)
                {
                    Console.WriteLine(value);
                    kept.Add(value);
                }

                var evens = new List<int>();
                foreach (var value in values)
                {
                    if (value < 0) break;
                    evens.Add(value);
                }

                var split = new List<int>();
                foreach (var value in values)
                {
                    if (value > 0) split.Add(value); else split.Add(-value);
                }

                return kept.Concat(evens).Concat(split).ToList();
            }
            """);

    [Fact]
    public Task StaysSilentWhenTheBodyWritesAnythingDeclaredOutsideIt() =>
        Run("""
            private int _seen;

            public static List<int> Track(int[] values, ref int last)
            {
                var a = new List<int>();
                var previous = 0;
                foreach (var value in values)
                {
                    var delta = value - previous;
                    a.Add(previous = delta);
                }

                var b = new List<int>();
                foreach (var value in values)
                {
                    var parsed = int.TryParse(value.ToString(), out last);
                    b.Add(value);
                }

                return a.Concat(b).ToList();
            }

            public List<int> Fields(int[] values)
            {
                var c = new List<int>();
                foreach (var value in values) c.Add(_seen++);
                return c;
            }
            """);

    [Fact]
    public Task StaysSilentWhenTheBodyReadsWhatALambdaCannotCapture() =>
        Run("""
            public static List<int> Offsets(int[] values, ref int origin, Span<int> buffer)
            {
                var a = new List<int>();
                foreach (var value in values) a.Add(value - origin);

                var b = new List<int>();
                foreach (var value in values) b.Add(buffer[value]);

                return a.Concat(b).ToList();
            }
            """
            + "\n}\n\npublic struct Point\n{\n"
            + """
            public int X;

            public List<int> Shifted(int[] values)
            {
                var shifted = new List<int>();
                foreach (var value in values) shifted.Add(value + X);
                return shifted;
            }
            """);

    [Fact]
    public Task StaysSilentWhenTheAccumulatorIsNotAFreshEmptyLocal() =>
        Run("""
            private readonly List<int> _items = new();

            public List<int> NotEmpty(int[] values, List<int> given)
            {
                var seeded = new List<int> { 1 };
                foreach (var value in values) seeded.Add(value);

                var copied = new List<int>(given);
                foreach (var value in values) copied.Add(value);

                var total = 10;
                foreach (var value in values) total += value;

                foreach (var value in values) _items.Add(value);
                foreach (var value in values) given.Add(value);

                return seeded.Concat(copied).Append(total).ToList();
            }

            public static List<int> Touched(int[] values, bool head)
            {
                var touched = new List<int>();
                if (head) touched.Add(0);
                foreach (var value in values) touched.Add(value);

                var self = new List<int>();
                foreach (var value in self) self.Add(value);

                var outer = new List<int>();
                if (head)
                {
                    foreach (var value in values) outer.Add(value);
                }

                return touched.Concat(self).Concat(outer).ToList();
            }
            """);

    [Fact]
    public Task StaysSilentWhenTheBodyReadsTheAccumulator() =>
        Run("""
            public static List<int> Distinct(int[] values)
            {
                var unique = new List<int>();
                foreach (var value in values)
                {
                    if (!unique.Contains(value)) unique.Add(value);
                }

                var running = new List<int>();
                foreach (var value in values) running.Add(running.Count + value);

                return unique.Concat(running).ToList();
            }
            """);

    [Fact]
    public Task StaysSilentOnShapesWhoseLinqFormWouldChangeBehaviour() =>
        Run("""
            public static Dictionary<int, string> LastWins(IEnumerable<(int Id, string Name)> rows)
            {
                var byId = new Dictionary<int, string>();
                foreach (var row in rows) byId[row.Id] = row.Name;
                return byId;
            }

            public static string Joined(string[] words)
            {
                var text = "";
                foreach (var word in words) text += word;
                return text;
            }
            """);

    [Fact]
    public Task StaysSilentWhenTheReturnsDoNotFormAnyOrAll() =>
        Run("""
            public static bool Same(int[] values)
            {
                foreach (var value in values)
                {
                    if (value < 0) return true;
                }
                return true;
            }

            public static int First(int[] values)
            {
                foreach (var value in values)
                {
                    if (value < 0) return value;
                }
                return 0;
            }

            public static bool Unguarded(int[] values)
            {
                foreach (var value in values)
                {
                    return true;
                }
                return false;
            }
            """);

    [Fact]
    public Task StaysSilentOverWhatLinqDoesNotExtend() =>
        Run("""
            public static List<object?> Untyped(IEnumerable raw, Span<int> span)
            {
                var a = new List<object?>();
                foreach (var item in raw) a.Add(item);

                var b = new List<object?>();
                foreach (var item in span) b.Add(item);

                return a.Concat(b).ToList();
            }
            """);

    [Fact]
    public Task StaysSilentInATestProject() => Run(Accumulate.Replace("{|TVRM0014:foreach|}", "foreach"), "Acme.Orders.Tests");

    [Fact]
    public Task StaysSilentInAnUnchangedFileWhenScoped() =>
        RunScoped(Accumulate.Replace("{|TVRM0014:foreach|}", "foreach"), fileChanged: false);

    [Fact]
    public Task ReportsInAChangedFileWhenScoped() => RunScoped(Accumulate, fileChanged: true);

    private sealed class Test : CSharpAnalyzerTest<PreferLinqAnalyzer, DefaultVerifier>
    {
        public Test(string assemblyName)
        {
            ReferenceAssemblies = ReferenceAssemblies.Net.Net80;
            SolutionTransforms.Add((solution, projectId) => solution.WithProjectAssemblyName(projectId, assemblyName));
        }
    }
}
