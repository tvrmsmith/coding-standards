using System.Threading.Tasks;
using Xunit;
using Verify = Tvrmsmith.Analyzers.Tests.AssertionAnalyzerTest<
    Tvrmsmith.Analyzers.NoAssertionInLoopAnalyzer>;

namespace Tvrmsmith.Analyzers.Tests;

/// <summary>TVRM0012 <c>no-assertion-in-loop</c>.</summary>
public class NoAssertionInLoopAnalyzerTests
{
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
                    foreach (var item in items)
                    {
                        {|#0:item.Age.Should().BePositive()|};
                    }
                }

                [Fact]
                public void For(List<Item> items)
                {
                    for (var i = 0; i < items.Count; i++)
                        {|#1:items[i].Age.Should().BePositive()|};
                }

                [Fact]
                public void While(Queue<Item> items)
                {
                    while (items.Count > 0)
                    {
                        {|#2:items.Dequeue().Age.Should().BePositive()|};
                    }
                }

                [Fact]
                public void Do(Queue<Item> items)
                {
                    do
                    {
                        {|#3:items.Dequeue().Age.Should().BePositive()|};
                    }
                    while (items.Count > 0);
                }
            }
            """,
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(0),
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(1),
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(2),
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(3));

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
                    await foreach (var item in items)
                    {
                        {|#0:item.Age.Should().BePositive()|};
                    }
                }

                [Fact]
                public void Deconstructed(Dictionary<string, int> ages)
                {
                    foreach (var (name, age) in ages)
                    {
                        {|#1:age.Should().BePositive(name)|};
                    }
                }
            }
            """,
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(0),
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(1));

    [Fact]
    public Task FiresInDelegatesPassedToForEach() =>
        Verify.Fires(
            """
            using Xunit;

            public class ItemTests
            {
                [Fact]
                public void ListForEach(List<Item> items) =>
                    items.ForEach(item => {|#0:item.Age.Should().BePositive()|});

                [Fact]
                public void ArrayForEach(Item[] items) =>
                    Array.ForEach(items, delegate (Item item) { {|#1:item.Age.Should().BePositive()|}; });

                [Fact]
                public void ParallelForEach(List<Item> items) =>
                    System.Threading.Tasks.Parallel.ForEach(items, item =>
                    {
                        {|#2:item.Age.Should().BePositive()|};
                    });

                [Fact]
                public Task ParallelForEachAsync(List<Item> items) =>
                    System.Threading.Tasks.Parallel.ForEachAsync(items, async (item, _) =>
                    {
                        {|#3:await item.Awaiting(i => Task.CompletedTask).Should().NotThrowAsync()|};
                    });
            }
            """,
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(0),
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(1),
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(2),
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(3));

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
                    foreach (var item in items)
                    {
                        Check(item);
                    }

                    static void Check(Item item) => {|#0:item.Age.Should().BePositive()|};
                }

                [Fact]
                public void PassedAsAMethodGroup(List<Item> items)
                {
                    items.ForEach(Check);

                    void Check(Item item)
                    {
                        {|#1:item.Age.Should().BePositive()|};
                    }
                }

                [Fact]
                public void ThroughAnotherLocalFunction(List<Item> items)
                {
                    for (var i = 0; i < items.Count; i++)
                    {
                        Outer(items[i]);
                    }

                    void Outer(Item item) => Inner(item);

                    void Inner(Item item) => {|#2:item.Name.Should().NotBeEmpty()|};
                }
            }
            """,
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(0),
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(1),
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(2));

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
    /// the later cases exactly as a bare assertion does.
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
                    foreach (var item in items)
                    {
                        using var scope = new AssertionScope();
                        {|#0:item.Age.Should().BePositive()|};
                        {|#1:item.Name.Should().NotBeEmpty()|};
                    }
                }

                [Fact]
                public void ScopeBetweenNestedLoops(List<List<Item>> groups)
                {
                    foreach (var group in groups)
                    {
                        using (new AssertionScope())
                        {
                            foreach (var item in group)
                            {
                                {|#2:item.Age.Should().BePositive()|};
                            }
                        }
                    }
                }
            }
            """,
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(0),
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(1),
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(2));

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
                    for (var i = 0; i < count; i++)
                        {|#0:i.Should().BeLessThan(count)|};
                }
            }

            public class NUnitTests
            {
                [NUnit.Framework.Test]
                public void Test(List<Item> items)
                {
                    foreach (var item in items)
                        {|#1:item.Age.Should().BePositive()|};
                }

                [NUnit.Framework.TestCase(1)]
                public void TestCase(int count)
                {
                    for (var i = 0; i < count; i++)
                        {|#2:i.Should().BeLessThan(count)|};
                }
            }

            [Microsoft.VisualStudio.TestTools.UnitTesting.TestClass]
            public class MSTestTests
            {
                [Microsoft.VisualStudio.TestTools.UnitTesting.TestMethod]
                public void TestMethod(List<Item> items)
                {
                    foreach (var item in items)
                        {|#3:item.Age.Should().BePositive()|};
                }
            }
            """,
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(0),
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(1),
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(2),
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(3));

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
                    foreach (var item in items)
                        {|#0:Xunit.Assert.True(item.Age > 0)|};
                }

                [NUnit.Framework.Test]
                public void NUnitAssert(List<Item> items)
                {
                    foreach (var item in items)
                    {
                        {|#1:NUnit.Framework.Assert.That(item.Age, NUnit.Framework.Is.Positive)|};
                        {|#2:Classic.IsNotEmpty(item.Name)|};
                    }
                }

                [Microsoft.VisualStudio.TestTools.UnitTesting.TestMethod]
                public void MSTestAssert(List<Item> items)
                {
                    foreach (var item in items)
                        {|#3:Microsoft.VisualStudio.TestTools.UnitTesting.Assert.IsTrue(item.Age > 0)|};
                }
            }
            """,
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(0),
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(1),
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(2),
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(3));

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
                        foreach (var item in items)
                            {|#0:True(item.Age > 0)|};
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
                        foreach (var item in items)
                        {
                            {|#1:That(item.Age, NUnit.Framework.Is.Positive)|};
                            {|#2:IsNotEmpty(item.Name)|};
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
                        foreach (var item in items)
                            {|#3:IsTrue(item.Age > 0)|};
                    }
                }
            }
            """,
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(0),
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(1),
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(2),
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(3));

    /// <summary>One chain, and an assertion nested in another's arguments, are one assertion.</summary>
    [Fact]
    public Task FiresOncePerAssertionStatement() =>
        Verify.Fires(
            """
            using Xunit;

            public class PageTests
            {
                [Fact]
                public void Pages(List<PagedResult> pages)
                {
                    foreach (var page in pages)
                    {
                        {|#0:page.Items.Should().ContainSingle().Which.Name.Should().NotBeEmpty()|};
                        {|#1:page.Items.Should().AllSatisfy(item => item.Age.Should().BePositive())|};
                    }
                }
            }
            """,
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(0),
            Expect.Diagnostic(Descriptors.NoAssertionInLoop).WithLocation(1));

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
