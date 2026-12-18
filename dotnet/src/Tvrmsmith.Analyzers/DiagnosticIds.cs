namespace Tvrmsmith.Analyzers;

/// <summary>
/// The diagnostic IDs owned by this package, kept in one place so the analyzers, the
/// release-tracking files and the curated severity config cannot drift apart.
/// </summary>
public static class DiagnosticIds
{
    /// <summary>
    /// <c>combine-assertions-on-same-object</c> — separate assertions against one object should
    /// be a single expressive assertion. The only v1 guideline with no off-the-shelf coverage
    /// in either C# or TypeScript.
    /// </summary>
    public const string CombineAssertionsOnSameObject = "TVRM0001";

    /// <summary>
    /// <c>no-suppression-before-assertion</c> — no <c>!</c> or <c>?.</c> immediately before
    /// <c>.Should()</c>; the suppression hides the failure the assertion exists to catch.
    /// </summary>
    public const string NoSuppressionBeforeAssertion = "TVRM0002";

    /// <summary>
    /// <c>no-assertion-escape-cast</c> — no casting to <c>object</c> to escape a custom
    /// assertions type, e.g. <c>((object)x).Should()</c>.
    /// </summary>
    public const string NoAssertionEscapeCast = "TVRM0003";

    /// <summary>
    /// <c>no-assertion-without-matcher</c> — <c>x.Should();</c> as a whole statement. It builds
    /// an assertions object, checks nothing, and leaves the suite green.
    /// </summary>
    public const string NoAssertionWithoutMatcher = "TVRM0004";

    /// <summary>
    /// <c>no-dropped-async-assertion</c> — an assertion whose Task nobody awaits, in a context
    /// where the compiler's CS4014 cannot see it.
    /// </summary>
    public const string NoDroppedAsyncAssertion = "TVRM0005";

    /// <summary>
    /// <c>comment-block-length</c> — a run of non-documentation comments longer than the budget.
    /// </summary>
    public const string CommentBlockLength = "TVRM0006";

    /// <summary>
    /// <c>no-anonymous-object-comparison</c>. An assertion comparing one anonymous object with
    /// another, which bundles unrelated values into a throwaway shape so one call asserts them all.
    /// </summary>
    public const string NoAnonymousObjectComparison = "TVRM0007";

    /// <summary>
    /// <c>no-comments</c>. Any comment other than an XML doc comment on a declaration, a
    /// suppression or directive a tool reads, or one in generated code.
    /// </summary>
    public const string NoComments = "TVRM0008";

    /// <summary>
    /// <c>no-reflection-member-write</c>. Any reflection-based write to a property or field in a
    /// test project.
    /// </summary>
    public const string NoReflectionMemberWrite = "TVRM0009";

    /// <summary>
    /// <c>no-raw-sql-in-migrations</c>. Raw SQL handed to an EF Core migration: a call to
    /// <c>MigrationBuilder.Sql</c>, a reference to it, or a <c>SqlOperation</c> built by hand.
    /// </summary>
    public const string NoRawSqlInMigrations = "TVRM0010";

    /// <summary>
    /// <c>no-subtype-branching</c>. A test of which subtype a value is, against a class hierarchy
    /// declared in the compiling assembly, where the varying behavior belongs on the base.
    /// </summary>
    public const string NoSubtypeBranching = "TVRM0011";

    /// <summary>
    /// <c>no-assertion-in-loop</c>. A loop in a test method that asserts once per iteration,
    /// outside an <c>AssertionScope</c> around the loop. Reported once per loop.
    /// </summary>
    public const string NoAssertionInLoop = "TVRM0012";

    /// <summary>
    /// <c>no-domain-static-helper</c>. A public static method that is not an extension method, on a
    /// static helper type in a domain project.
    /// </summary>
    public const string NoDomainStaticHelper = "TVRM0013";

    /// <summary>
    /// <c>prefer-linq-projection</c>. A <c>foreach</c> in production code that only adds to a local
    /// list or set it started empty, which <c>Select</c>, <c>Where</c> or <c>SelectMany</c> and
    /// <c>ToList</c> or <c>ToHashSet</c> build as one expression.
    /// </summary>
    public const string PreferLinqProjection = "TVRM0014";

    /// <summary>
    /// <c>prefer-linq-sum</c>. A <c>foreach</c> in production code that only adds to a local number
    /// it started at zero, which is <c>Sum</c>.
    /// </summary>
    public const string PreferLinqSum = "TVRM0015";

    /// <summary>
    /// <c>prefer-linq-count</c>. A <c>foreach</c> in production code that only increments a local
    /// counter it started at zero, which is <c>Count</c>.
    /// </summary>
    public const string PreferLinqCount = "TVRM0016";

    /// <summary>
    /// <c>prefer-linq-any-all</c>. A <c>foreach</c> in production code that returns one boolean from
    /// inside an <c>if</c> and the other right after the loop, which is <c>Any</c> or <c>All</c>.
    /// </summary>
    public const string PreferLinqAnyAll = "TVRM0017";

    /// <summary>
    /// <c>prefer-linq-to-dictionary</c>. A <c>foreach</c> in production code that only calls
    /// <c>Add(key, value)</c> on a local dictionary it started empty, which is <c>ToDictionary</c>.
    /// </summary>
    public const string PreferLinqToDictionary = "TVRM0018";
}
