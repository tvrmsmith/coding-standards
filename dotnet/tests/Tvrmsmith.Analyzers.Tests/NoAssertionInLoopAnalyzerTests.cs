using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.Testing;
using Xunit;
using Verify = Tvrmsmith.Analyzers.Tests.AssertionAnalyzerTest<
    Tvrmsmith.Analyzers.NoAssertionInLoopAnalyzer>;

namespace Tvrmsmith.Analyzers.Tests;

/// <summary>TVRM0012 <c>no-assertion-in-loop</c>.</summary>
public class NoAssertionInLoopAnalyzerTests
{
    /// <summary>One diagnostic at the loop's markup, with each assertion's markup after it.</summary>
    private static DiagnosticResult Loop(int loop, params int[] assertions) =>
        assertions.Aggregate(
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(loop),
            (result, assertion) => result.WithLocation(assertion));

    [Fact]
    public Task FiresInEveryLoopStatement() =>
        Verify.Fires(
            """
            using Xunit;

            public class ItemTests
            {
                [Fact]
                public void ForEach(List<Item> items)
                {
                    {|#0:foreach|} (var item in items)
                    {
                        {|#1:item.Age.Should().BePositive()|};
                    }
                }

                [Fact]
                public void For(List<Item> items)
                {
                    {|#2:for|} (var i = 0; i < items.Count; i++)
                        {|#3:items[i].Age.Should().BePositive()|};
                }

                [Fact]
                public void While(Queue<Item> items)
                {
                    {|#4:while|} (items.Count > 0)
                    {
                        {|#5:items.Dequeue().Age.Should().BePositive()|};
                    }
                }

                [Fact]
                public void Do(Queue<Item> items)
                {
                    {|#6:do|}
                    {
                        {|#7:items.Dequeue().Age.Should().BePositive()|};
                    }
                    while (items.Count > 0);
                }
            }
            """,
            Loop(0, 1),
            Loop(2, 3),
            Loop(4, 5),
            Loop(6, 7));

    [Fact]
    public Task FiresInAwaitForEachAndDeconstructingForEach() =>
        Verify.Fires(
            """
            using Xunit;

            public class ItemTests
            {
                [Fact]
                public async Task Streamed(IAsyncEnumerable<Item> items)
                {
                    await {|#0:foreach|} (var item in items)
                    {
                        {|#1:item.Age.Should().BePositive()|};
                    }
                }

                [Fact]
                public void Deconstructed(Dictionary<string, int> ages)
                {
                    {|#2:foreach|} (var (name, age) in ages)
                    {
                        {|#3:age.Should().BePositive(name)|};
                    }
                }
            }
            """,
            Loop(0, 1),
            Loop(2, 3));

    [Fact]
    public Task FiresInDelegatesPassedToForEach() =>
        Verify.Fires(
            """
            using Xunit;

            public class ItemTests
            {
                [Fact]
                public void ListForEach(List<Item> items) =>
                    items.{|#0:ForEach|}(item => {|#1:item.Age.Should().BePositive()|});

                [Fact]
                public void ArrayForEach(Item[] items) =>
                    Array.{|#2:ForEach|}(items, delegate (Item item) { {|#3:item.Age.Should().BePositive()|}; });

                [Fact]
                public void ParallelForEach(List<Item> items) =>
                    System.Threading.Tasks.Parallel.{|#4:ForEach|}(items, item =>
                    {
                        {|#5:item.Age.Should().BePositive()|};
                    });

                [Fact]
                public Task ParallelForEachAsync(List<Item> items) =>
                    System.Threading.Tasks.Parallel.{|#6:ForEachAsync|}(items, async (item, _) =>
                    {
                        {|#7:await item.Awaiting(i => Task.CompletedTask).Should().NotThrowAsync()|};
                    });
            }
            """,
            Loop(0, 1),
            Loop(2, 3),
            Loop(4, 5),
            Loop(6, 7));

    /// <summary>Moving the loop body into a local function is the same loop, not a way out of it.</summary>
    [Fact]
    public Task FiresInALocalFunctionTheLoopCalls() =>
        Verify.Fires(
            """
            using Xunit;

            public class ItemTests
            {
                [Fact]
                public void Called(List<Item> items)
                {
                    {|#0:foreach|} (var item in items)
                    {
                        Check(item);
                    }

                    static void Check(Item item) => {|#1:item.Age.Should().BePositive()|};
                }

                [Fact]
                public void PassedAsAMethodGroup(List<Item> items)
                {
                    items.{|#2:ForEach|}(Check);

                    void Check(Item item)
                    {
                        {|#3:item.Age.Should().BePositive()|};
                    }
                }

                [Fact]
                public void ThroughAnotherLocalFunction(List<Item> items)
                {
                    {|#4:for|} (var i = 0; i < items.Count; i++)
                    {
                        Outer(items[i]);
                    }

                    void Outer(Item item) => Inner(item);

                    void Inner(Item item) => {|#5:item.Name.Should().NotBeEmpty()|};
                }

                [Fact]
                public void CalledFromTwoLoops(List<Item> items)
                {
                    {|#6:foreach|} (var item in items)
                    {
                        Check(item);
                    }

                    items.{|#7:ForEach|}(Check);

                    static void Check(Item item) => {|#8:item.Age.Should().BePositive()|};
                }
            }
            """,
            Loop(0, 1),
            Loop(2, 3),
            Loop(4, 5),
            Loop(6, 8),
            Loop(7, 8));

    [Fact]
    public Task StaysSilentOnALocalFunctionCalledOutsideALoop() =>
        Verify.Silent(
            """
            using Xunit;

            public class ItemTests
            {
                [Fact]
                public void Once(Item item)
                {
                    Check(item);

                    void Check(Item checkedItem) => checkedItem.Age.Should().BePositive();
                }

                [Fact]
                public void Recursive(Item item)
                {
                    Check(item, 0);

                    void Check(Item checkedItem, int depth)
                    {
                        if (depth < 1)
                        {
                            Check(checkedItem, depth + 1);
                        }
                    }
                }
            }
            """);

    [Fact]
    public Task StaysSilentUnderAnAssertionScopeAroundTheLoop() =>
        Verify.Silent(
            """
            using Xunit;

            public class ItemTests
            {
                [Fact]
                public void UsingStatement(List<Item> items)
                {
                    using (new AssertionScope())
                    {
                        foreach (var item in items)
                        {
                            item.Age.Should().BePositive();
                        }
                    }
                }

                [Fact]
                public void UsingDeclaration(List<Item> items)
                {
                    using var scope = new AssertionScope();

                    items.ForEach(item => item.Age.Should().BePositive());

                    for (var i = 0; i < items.Count; i++)
                    {
                        Check(items[i]);
                    }

                    static void Check(Item item) => item.Name.Should().NotBeEmpty();
                }
            }
            """);

    /// <summary>
    /// A scope disposed at the end of each iteration throws on the first failing one, so it hides
    /// the later cases exactly as a bare assertion does. The loop reported is the one outside it.
    /// </summary>
    [Fact]
    public Task FiresUnderAScopeThatDoesNotEncloseEveryLoop() =>
        Verify.Fires(
            """
            using Xunit;

            public class ItemTests
            {
                [Fact]
                public void ScopePerIteration(List<Item> items)
                {
                    {|#0:foreach|} (var item in items)
                    {
                        using var scope = new AssertionScope();
                        {|#1:item.Age.Should().BePositive()|};
                        {|#2:item.Name.Should().NotBeEmpty()|};
                    }
                }

                [Fact]
                public void ScopeBetweenNestedLoops(List<List<Item>> groups)
                {
                    {|#3:foreach|} (var group in groups)
                    {
                        using (new AssertionScope())
                        {
                            foreach (var item in group)
                            {
                                {|#4:item.Age.Should().BePositive()|};
                            }
                        }
                    }
                }
            }
            """,
            Loop(0, 1, 2),
            Loop(3, 4));

    [Fact]
    public Task FiresInTestMethodsOfEveryFramework() =>
        Verify.Fires(
            """
            public class XunitTests
            {
                [Xunit.Theory]
                [Xunit.InlineData(1)]
                public void Theory(int count)
                {
                    {|#0:for|} (var i = 0; i < count; i++)
                        {|#1:i.Should().BeLessThan(count)|};
                }
            }

            public class NUnitTests
            {
                [NUnit.Framework.Test]
                public void Test(List<Item> items)
                {
                    {|#2:foreach|} (var item in items)
                        {|#3:item.Age.Should().BePositive()|};
                }

                [NUnit.Framework.TestCase(1)]
                public void TestCase(int count)
                {
                    {|#4:for|} (var i = 0; i < count; i++)
                        {|#5:i.Should().BeLessThan(count)|};
                }
            }

            [Microsoft.VisualStudio.TestTools.UnitTesting.TestClass]
            public class MSTestTests
            {
                [Microsoft.VisualStudio.TestTools.UnitTesting.TestMethod]
                public void TestMethod(List<Item> items)
                {
                    {|#6:foreach|} (var item in items)
                        {|#7:item.Age.Should().BePositive()|};
                }
            }
            """,
            Loop(0, 1),
            Loop(2, 3),
            Loop(4, 5),
            Loop(6, 7));

    [Fact]
    public Task FiresOnTheFrameworksOwnAsserts() =>
        Verify.Fires(
            """
            using Classic = NUnit.Framework.Legacy.ClassicAssert;

            public class ItemTests
            {
                [Xunit.Fact]
                public void XunitAssert(List<Item> items)
                {
                    {|#0:foreach|} (var item in items)
                        {|#1:Xunit.Assert.True(item.Age > 0)|};
                }

                [NUnit.Framework.Test]
                public void NUnitAssert(List<Item> items)
                {
                    {|#2:foreach|} (var item in items)
                    {
                        {|#3:NUnit.Framework.Assert.That(item.Age, NUnit.Framework.Is.Positive)|};
                        {|#4:Classic.IsNotEmpty(item.Name)|};
                    }
                }

                [Microsoft.VisualStudio.TestTools.UnitTesting.TestMethod]
                public void MSTestAssert(List<Item> items)
                {
                    {|#5:foreach|} (var item in items)
                        {|#6:Microsoft.VisualStudio.TestTools.UnitTesting.Assert.IsTrue(item.Age > 0)|};
                }
            }
            """,
            Loop(0, 1),
            Loop(2, 3, 4),
            Loop(5, 6));

    [Fact]
    public Task FiresOnTheFrameworksOwnAssertsImportedStatically() =>
        Verify.Fires(
            """
            namespace XunitStyle
            {
                using static Xunit.Assert;

                public class ItemTests
                {
                    [Xunit.Fact]
                    public void Items(List<Item> items)
                    {
                        {|#0:foreach|} (var item in items)
                            {|#1:True(item.Age > 0)|};
                    }
                }
            }

            namespace NUnitStyle
            {
                using static NUnit.Framework.Assert;
                using static NUnit.Framework.Legacy.ClassicAssert;

                public class ItemTests
                {
                    [NUnit.Framework.Test]
                    public void Items(List<Item> items)
                    {
                        {|#2:foreach|} (var item in items)
                        {
                            {|#3:That(item.Age, NUnit.Framework.Is.Positive)|};
                            {|#4:IsNotEmpty(item.Name)|};
                        }
                    }
                }
            }

            namespace MSTestStyle
            {
                using static Microsoft.VisualStudio.TestTools.UnitTesting.Assert;

                public class ItemTests
                {
                    [Microsoft.VisualStudio.TestTools.UnitTesting.TestMethod]
                    public void Items(List<Item> items)
                    {
                        {|#5:foreach|} (var item in items)
                            {|#6:IsTrue(item.Age > 0)|};
                    }
                }
            }
            """,
            Loop(0, 1),
            Loop(2, 3, 4),
            Loop(5, 6));

    /// <summary>
    /// One diagnostic per loop, however many assertions it repeats. One chain, and an assertion
    /// nested in another's arguments, are one assertion.
    /// </summary>
    [Fact]
    public Task FiresOncePerLoop() =>
        Verify.Fires(
            """
            using Xunit;

            public class PageTests
            {
                [Fact]
                public void Pages(List<PagedResult> pages)
                {
                    {|#0:foreach|} (var page in pages)
                    {
                        {|#1:page.Items.Should().ContainSingle().Which.Name.Should().NotBeEmpty()|};
                        {|#2:page.Items.Should().AllSatisfy(item => item.Age.Should().BePositive())|};
                        {|#3:Assert.True(page.Page > 0)|};
                    }
                }
            }
            """,
            Loop(0, 1, 2, 3));

    /// <summary>Each assertion belongs to the innermost loop it repeats in.</summary>
    [Fact]
    public Task FiresOnceForEachNestedLoopThatAsserts() =>
        Verify.Fires(
            """
            using Xunit;

            public class PageTests
            {
                [Fact]
                public void Pages(List<PagedResult> pages)
                {
                    {|#0:foreach|} (var page in pages)
                    {
                        {|#1:page.Page.Should().BePositive()|};

                        {|#2:foreach|} (var item in page.Items)
                        {
                            {|#3:item.Age.Should().BePositive()|};
                            {|#4:item.Name.Should().NotBeEmpty()|};
                        }
                    }
                }
            }
            """,
            Loop(0, 1),
            Loop(2, 3, 4));

    /// <summary>The fixes the message names, and the parts of a loop that run once.</summary>
    [Fact]
    public Task StaysSilentOnTheFixesAndOnWhatRunsOnce() =>
        Verify.Silent(
            """
            using Xunit;

            public class ItemTests
            {
                [Theory]
                [InlineData(1)]
                [InlineData(2)]
                public void OneCasePerRow(int age) => age.Should().BePositive();

                [Fact]
                public void CollectedAndAssertedOnce(List<Item> items)
                {
                    var ages = new List<int>();
                    foreach (var item in items)
                    {
                        ages.Add(item.Age);
                    }

                    ages.Should().AllSatisfy(age => age.Should().BePositive());
                    Assert.All(items, item => Assert.True(item.Age > 0));
                }

                [Fact]
                public void OnlyTheCollectionIsAsserted(List<Item> items)
                {
                    foreach (var item in items.Should().NotBeEmpty().And.Subject)
                    {
                        item.Age = 1;
                    }

                    for (items.Should().NotBeNull(); items.Count > 3;)
                    {
                        items.RemoveAt(0);
                    }
                }
            }
            """);

    /// <summary>A loop with constant bounds repeats an action rather than iterating cases.</summary>
    [Fact]
    public Task StaysSilentInAFixedCountLoop() =>
        Verify.Silent(
            """
            using Xunit;

            public class ItemTests
            {
                private const int Attempts = 5;

                [Fact]
                public void Repeated(Item item)
                {
                    for (var i = 0; i < 3; i++)
                    {
                        item.Age.Should().BePositive();
                    }

                    for (var attempt = 1; attempt <= Attempts; ++attempt)
                    {
                        Assert.True(item.Age > 0);
                    }
                }
            }
            """);

    /// <summary>
    /// A bound read at run time iterates a collection, and a fixed-count loop inside one still
    /// repeats with it.
    /// </summary>
    [Fact]
    public Task FiresInAForLoopWithoutConstantBounds() =>
        Verify.Fires(
            """
            using Xunit;

            public class ItemTests
            {
                [Fact]
                public void BoundByTheCollection(List<Item> items)
                {
                    {|#0:for|} (var i = 0; i < items.Count; i++)
                    {
                        {|#1:items[i].Age.Should().BePositive()|};
                    }
                }

                [Fact]
                public void FixedCountInsideACollectionLoop(List<Item> items)
                {
                    {|#2:foreach|} (var item in items)
                    {
                        for (var i = 0; i < 3; i++)
                        {
                            {|#3:item.Age.Should().BePositive()|};
                        }
                    }
                }
            }
            """,
            Loop(0, 1),
            Loop(2, 3));

    /// <summary>
    /// Constant bounds do not make a loop a repeat when its body reads the counter: indexing
    /// expected and actual values by it walks cases.
    /// </summary>
    [Fact]
    public Task FiresInAFixedCountLoopWhoseBodyReadsTheCounter() =>
        Verify.Fires(
            """
            using Xunit;

            public class ItemTests
            {
                private const int CaseCount = 3;

                [Fact]
                public void Pairwise(List<Item> actual, int[] expected)
                {
                    {|#0:for|} (var i = 0; i < 3; i++)
                    {
                        {|#1:actual[i].Age.Should().Be(expected[i])|};
                    }

                    {|#2:for|} (var i = 0; i < CaseCount; i++)
                    {
                        {|#3:Assert.Equal(expected[i], actual[i].Age)|};
                    }
                }
            }
            """,
            Loop(0, 1),
            Loop(2, 3));

    /// <summary>An assertion that reads the clock guards a poll's deadline; it checks no case.</summary>
    [Fact]
    public Task StaysSilentOnAPollsDeadlineGuard() =>
        Verify.Silent(
            """
            using Xunit;

            public class PollTests
            {
                [Fact]
                public void UntilDone(Func<bool> done, DateTime deadline, TimeSpan timeout)
                {
                    var stopwatch = System.Diagnostics.Stopwatch.StartNew();

                    while (!done())
                    {
                        DateTime.UtcNow.Should().BeBefore(deadline);
                        stopwatch.Elapsed.Should().BeLessThan(timeout);
                        Assert.True(DateTimeOffset.Now < deadline, "the poll timed out");
                    }

                    do
                    {
                        Assert.True(DateTime.UtcNow < deadline);
                    }
                    while (!done());
                }
            }
            """);

    /// <summary>
    /// A poll that also checks what it read is still reported, for that assertion alone. A time
    /// checked in a loop over cases is a case, even against the clock, and a clock read in an
    /// assert's message does not make what it checks a guard.
    /// </summary>
    [Fact]
    public Task FiresOnAPollsOtherAssertionsAndOnTimesThatAreCases() =>
        Verify.Fires(
            """
            using Xunit;

            public class PollTests
            {
                [Fact]
                public void UntilEmpty(Queue<Item> items, DateTime deadline)
                {
                    {|#0:while|} (items.Count > 0)
                    {
                        DateTime.UtcNow.Should().BeBefore(deadline);
                        {|#1:items.Dequeue().Age.Should().BePositive()|};
                    }
                }

                [Fact]
                public void Stamps(List<DateTime> stamps, DateTime deadline)
                {
                    {|#2:foreach|} (var stamp in stamps)
                    {
                        {|#3:stamp.Should().BeBefore(deadline)|};
                    }
                }

                [Fact]
                public void Expiries(List<DateTime> expiries)
                {
                    {|#4:foreach|} (var expiry in expiries)
                    {
                        {|#5:Assert.True(expiry > DateTime.UtcNow)|};
                        {|#6:(DateTime.UtcNow - expiry).Should().BeNegative()|};
                    }
                }

                [Fact]
                public void UntilEmptyWithStampedMessage(Queue<Item> items)
                {
                    {|#7:while|} (items.Count > 0)
                    {
                        {|#8:Assert.True(items.Dequeue().Age > 0, $"at {DateTime.Now}")|};
                    }
                }

                [Fact]
                public void UntilAllPositive(List<Item> items, DateTime deadline)
                {
                    {|#9:while|} (items.Count > 0)
                    {
                        Assert.All(items, item =>
                        {
                            Assert.True(DateTime.UtcNow < deadline);
                            {|#10:Assert.True(item.Age > 0)|};
                        });
                    }
                }
            }
            """,
            Loop(0, 1),
            Loop(2, 3),
            Loop(4, 5, 6),
            Loop(7, 8),
            Loop(9, 10));

    /// <summary>
    /// A table written in the loop header is a case table however short: the first failing row
    /// still hides the rest, so it reports like any other collection.
    /// </summary>
    [Fact]
    public Task FiresOnAnInlineTableOfAnySize() =>
        Verify.Fires(
            """
            using Xunit;

            public class ItemTests
            {
                [Fact]
                public void Tables(int[] more)
                {
                    {|#0:foreach|} (var age in new[] { 1, 2, 3 })
                    {
                        {|#1:age.Should().BePositive()|};
                    }

                    {|#2:foreach|} (var item in new Item[] { new() { Age = 1 }, new() { Age = 2 } })
                    {
                        {|#3:Assert.True(item.Age > 0)|};
                    }

                    {|#4:foreach|} (var name in (string[])["a", "b"])
                    {
                        {|#5:name.Should().NotBeEmpty()|};
                    }

                    {|#6:foreach|} (var age in (int[])[1, .. more])
                    {
                        {|#7:age.Should().BePositive()|};
                    }

                    var ages = new[] { 1, 2 };
                    {|#8:foreach|} (var age in ages)
                    {
                        {|#9:age.Should().BePositive()|};
                    }
                }
            }
            """,
            Loop(0, 1),
            Loop(2, 3),
            Loop(4, 5),
            Loop(6, 7),
            Loop(8, 9));

    /// <summary>
    /// Scoped to test methods. A helper with a loop is not reported where it is declared, which
    /// is the line measurement may move.
    /// </summary>
    [Fact]
    public Task StaysSilentOutsideATestMethod() =>
        Verify.Silent(
            """
            public class ItemAssertions
            {
                public static void AllPositive(List<Item> items)
                {
                    foreach (var item in items)
                    {
                        item.Age.Should().BePositive();
                    }
                }
            }
            """);
}
