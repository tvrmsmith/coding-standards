using Microsoft.CodeAnalysis;

namespace Tvrmsmith.Analyzers;

/// <summary>
/// The diagnostic descriptors for the custom rules from the enforcement mapping.
/// </summary>
/// <remarks>
/// All of them default to <see cref="DiagnosticSeverity.Warning"/> and none is ever an
/// error. Adoption is machine-local against code other people wrote and are not being asked to
/// change; an error would break their builds on their machines.
/// <see cref="CommentBlockLength"/> stays a warning for a second reason too: length is a weak
/// proxy for what the comments guideline actually judges, so a report asks for a re-read rather
/// than declaring a defect.
/// </remarks>
internal static class Descriptors
{
    private const string Category = "Tvrmsmith.Assertions";

    private const string CommentCategory = "Tvrmsmith.Comments";

    private const string TestsCategory = "Tvrmsmith.Tests";

    private const string SkillReferences =
        "https://github.com/tvrmsmith/coding-standards/blob/main/plugins/coding-standards/skills/test-best-practices/references/";

    private const string CommentBlockLengthDocs =
        "https://github.com/tvrmsmith/coding-standards/blob/main/packages/eslint-plugin-tvrmsmith/docs/rules/comment-block-length.md";

    private const string NoCommentsDocs =
        "https://github.com/tvrmsmith/coding-standards/blob/main/packages/eslint-plugin-tvrmsmith/docs/rules/no-comments.md";

    private const string TestBestPracticesSkill =
        "https://github.com/tvrmsmith/coding-standards/blob/main/plugins/coding-standards/skills/test-best-practices/SKILL.md";

    private const string MigrationCategory = "Tvrmsmith.Migrations";

    private const string NoRawSqlInMigrationsDocs =
        "https://github.com/tvrmsmith/coding-standards/blob/main/dotnet/README.md#tvrm0010-no-raw-sql-in-migrations";

    private const string DesignCategory = "Tvrmsmith.Design";

    private const string NoSubtypeBranchingDocs =
        "https://github.com/tvrmsmith/coding-standards/blob/main/dotnet/README.md#tvrm0011-no-subtype-branching";

    private const string NoDomainStaticHelperDocs =
        "https://github.com/tvrmsmith/coding-standards/blob/main/plugins/coding-standards/skills/coding-standards/SKILL.md#logic-lives-with-its-data";

    private const string PreferLinqDocs =
        "https://github.com/tvrmsmith/coding-standards/blob/main/dotnet/README.md#tvrm0014-to-tvrm0018-prefer-linq";

    private const string PreferLinqDescription =
        "A loop whose only job is to build a collection, a total or an answer from another collection "
        + "says how rather than what, and invites the next edit to mix a lookup, an early exit or a "
        + "side effect into the same body. A LINQ call says what in one expression, with any per-element "
        + "mapping in a lambda or a named method. Reported only when the body lifts into a lambda "
        + "unchanged; a body that awaits, or does anything else, is not reported.";

    /// <summary>TVRM0001 — <c>combine-assertions-on-same-object</c>.</summary>
    public static readonly DiagnosticDescriptor CombineAssertionsOnSameObject = new(
        id: DiagnosticIds.CombineAssertionsOnSameObject,
        title: "Combine assertions on the same object",
        messageFormat: "Combine these {0} assertions on '{1}' into a single BeEquivalentTo with an anonymous object",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description:
            "Back-to-back assertions against one object report only the first failure and read as a "
            + "list of properties rather than an expectation. A single BeEquivalentTo against an "
            + "anonymous object checks them together and names them all when it fails.",
        helpLinkUri: SkillReferences
            + "dotnet-awesome-assertions.md#combining-assertions-beequivalentto-with-anonymous-objects");

    /// <summary>TVRM0002 — <c>no-suppression-before-assertion</c>.</summary>
    public static readonly DiagnosticDescriptor NoSuppressionBeforeAssertion = new(
        id: DiagnosticIds.NoSuppressionBeforeAssertion,
        title: "Do not suppress null before an assertion",
        messageFormat: "'{0}' suppresses null on the value under test before .Should(); assert on the value itself instead",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description:
            "'!' turns the null the assertion exists to catch into a NullReferenceException with no "
            + "expectation in the message, and '?.' skips the assertion chain entirely, passing the "
            + "test. Only the receiver chain feeding .Should() is flagged: a suppression in a setup "
            + "precondition, such as Client.BaseAddress! inside an expected value, is legitimate.",
        helpLinkUri: SkillReferences + "dotnet-awesome-assertions.md#null-safety-in-assertions-custom-rule");

    /// <summary>TVRM0003 — <c>no-assertion-escape-cast</c>.</summary>
    public static readonly DiagnosticDescriptor NoAssertionEscapeCast = new(
        id: DiagnosticIds.NoAssertionEscapeCast,
        title: "Do not cast to object to escape a custom assertions type",
        messageFormat: "Casting '{0}' to object only reaches the general assertions overload; assert on the inner value instead",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description:
            "When a framework ships its own Should() extension returning a bespoke assertions type "
            + "that lacks BeEquivalentTo, casting to object to reach ObjectAssertions throws away the "
            + "type the framework deliberately gave you and produces failure messages about an "
            + "object. Assert on the inner DTO, and check transport-level concerns separately.",
        helpLinkUri: SkillReferences + "dotnet-atlas.md#never-object-cast-to-escape-the-custom-type-custom-rule");

    /// <summary>TVRM0004 — <c>no-assertion-without-matcher</c>.</summary>
    public static readonly DiagnosticDescriptor NoAssertionWithoutMatcher = new(
        id: DiagnosticIds.NoAssertionWithoutMatcher,
        title: "Assertion has no matcher",
        messageFormat: "'{0}.Should()' checks nothing without a matcher after it",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description:
            "Should() on its own builds an assertions object and discards it. Nothing is compared, "
            + "the test passes, and the suite reports coverage of a case it never checked. An "
            + "assertion that never runs is worse than a missing one, because a missing one is "
            + "visible.",
        helpLinkUri: SkillReferences + "dotnet-awesome-assertions.md#assertions-must-actually-execute-custom-rule");

    /// <summary>TVRM0005 — <c>no-dropped-async-assertion</c>.</summary>
    public static readonly DiagnosticDescriptor NoDroppedAsyncAssertion = new(
        id: DiagnosticIds.NoDroppedAsyncAssertion,
        title: "Async assertion is never awaited",
        messageFormat: "'{0}' returns a Task nobody awaits, so the assertion may not run before the test ends",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description:
            "An async matcher returns a Task that carries the result. Dropping it ends the test "
            + "before the assertion resolves, and a failure surfaces as an unobserved exception or "
            + "not at all. The compiler's CS4014 catches this inside an async method; this rule "
            + "covers the synchronous test body it cannot see.",
        helpLinkUri: SkillReferences + "dotnet-awesome-assertions.md#assertions-must-actually-execute-custom-rule");

    /// <summary>TVRM0007 <c>no-anonymous-object-comparison</c>.</summary>
    public static readonly DiagnosticDescriptor NoAnonymousObjectComparison = new(
        id: DiagnosticIds.NoAnonymousObjectComparison,
        title: "Do not compare two anonymous objects",
        messageFormat: "Assert these {0} values with one Should() each inside an AssertionScope, not as one anonymous object",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description:
            "Bundling unrelated values into an anonymous object so one call can assert them all "
            + "costs the failure message. It reports a structural diff of a throwaway type rather "
            + "than which fact broke, and the expected side needs casts to match member types. One "
            + "Should() per value inside an AssertionScope still reports every failure at once. A "
            + "real object compared with an anonymous expectation is not this shape.",
        helpLinkUri: SkillReferences + "dotnet-awesome-assertions.md#never-bundle-values-into-an-anonymous-subject-custom-rule");

    /// <summary>
    /// TVRM0007 <c>no-anonymous-object-comparison</c>, when every value in the bundle is a member of
    /// one object, read one level deep. Same rule, different fix, so it shares the id and carries
    /// its own advice.
    /// </summary>
    public static readonly DiagnosticDescriptor NoAnonymousObjectComparisonOfOneObject = new(
        id: DiagnosticIds.NoAnonymousObjectComparison,
        title: "Do not compare two anonymous objects",
        messageFormat: "Every value here is read from '{0}', so assert '{0}' itself with one BeEquivalentTo against an anonymous expectation written with the member names of '{0}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description:
            "Copying members of one object into an anonymous object before comparing adds a "
            + "throwaway type and nothing else. The object is already the subject, so compare it in a "
            + "single BeEquivalentTo with an anonymous expectation that uses the object's own member "
            + "names. BeEquivalentTo checks only the members the expectation names.",
        helpLinkUri: SkillReferences + "dotnet-awesome-assertions.md#never-bundle-values-into-an-anonymous-subject-custom-rule");

    /// <summary>
    /// TVRM0007 <c>no-anonymous-object-comparison</c>, when the bundle holds one value that is not
    /// a member of an object read one level deep. Same rule, different fix, so it shares the id and
    /// carries its own advice.
    /// </summary>
    public static readonly DiagnosticDescriptor NoAnonymousObjectComparisonOfOneValue = new(
        id: DiagnosticIds.NoAnonymousObjectComparison,
        title: "Do not compare two anonymous objects",
        messageFormat: "Assert '{0}' directly with one Should(), not wrapped in an anonymous object",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description:
            "Wrapping one value in an anonymous object before comparing adds a throwaway type and "
            + "nothing else. One Should() on the value itself reports the failure directly, and one "
            + "assertion needs no AssertionScope.",
        helpLinkUri: SkillReferences + "dotnet-awesome-assertions.md#never-bundle-values-into-an-anonymous-subject-custom-rule");

    /// <summary>TVRM0006 — <c>comment-block-length</c>.</summary>
    public static readonly DiagnosticDescriptor CommentBlockLength = new(
        id: DiagnosticIds.CommentBlockLength,
        title: "Comment block is over the length budget",
        messageFormat:
            "{0}-line comment block, over the {1}-line budget. Is it justifying the code below it? "
            + "Then fix the code. Is it documenting a contract or an invariant? Then make it a doc "
            // Multi-sentence, so RS1032 requires the trailing period the single-sentence
            // messages above must not have.
            + "comment, which is exempt.",
        category: CommentCategory,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description:
            "The comments guideline says a paragraph justifying a workaround means the code is "
            + "wrong. Intent is not readable by a compiler, so length stands in as the one "
            + "mechanical proxy, and it is a weak one: read the report as a prompt to re-read the "
            + "code, not a verdict on it. Documentation comments are exempt at any length, because "
            + "the same guideline requires documenting public API contracts, invariants, units and "
            + "side effects.",
        helpLinkUri: CommentBlockLengthDocs);

    /// <summary>TVRM0008 <c>no-comments</c>.</summary>
    /// <remarks>
    /// The message is written for the coding agent that reads it, so it names the alternatives
    /// rather than only the violation, word for word the same in all three languages.
    /// </remarks>
    public static readonly DiagnosticDescriptor NoComments = new(
        id: DiagnosticIds.NoComments,
        title: "Code comments are not allowed",
        messageFormat:
            "Remove this comment. Code should document itself: carry the meaning in a name, a type "
            + "or an extracted function. A comment is often there to justify a workaround, and the "
            + "fix for a workaround is the code. If another agent needs to know this, write a test "
            + "that documents the behavior instead. Doc comments, suppressions, tool directives and "
            + "generated files are exempt.",
        category: CommentCategory,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description:
            "Code should be self-documenting. A comment narrating the code duplicates it and rots "
            + "beside it, and one justifying a workaround is a sign the code is wrong. Knowledge "
            + "another agent needs is written as a test, which fails when it stops being true. XML "
            + "doc comments on declarations, ReSharper, Rider and Sonar suppression comments, and "
            + "generated code are exempt.",
        helpLinkUri: NoCommentsDocs);

    /// <summary>TVRM0009 <c>no-reflection-member-write</c>.</summary>
    /// <remarks>
    /// Like <see cref="NoComments"/>, the message is written for the coding agent that reads it,
    /// so it names the fix and not only the violation. It is tagged
    /// <see cref="WellKnownDiagnosticTags.NotConfigurable"/>, so a waiver is its only exception
    /// and <see cref="ChangedFileScope"/> scopes it.
    /// </remarks>
    public static readonly DiagnosticDescriptor NoReflectionMemberWrite = new(
        id: DiagnosticIds.NoReflectionMemberWrite,
        title: "Do not write members through reflection in tests",
        messageFormat:
            "'{0}' writes a member through reflection, which skips the type's own construction "
            + "rules. Build the object through its real API or a test builder instead.",
        category: TestsCategory,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description:
            "A test that writes a property or field through reflection builds a state the type's "
            + "own API cannot produce, so the test proves nothing about the objects the code "
            + "really creates. Build the object through its constructor, factory or a test "
            + "builder. An exception goes through the lint-changed waiver, not a suppression.",
        helpLinkUri: TestBestPracticesSkill + "#never-write-members-through-reflection-custom-rule",
        customTags: WellKnownDiagnosticTags.NotConfigurable);

    /// <summary>TVRM0010 <c>no-raw-sql-in-migrations</c>.</summary>
    /// <remarks>
    /// The message is written for the coding agent that reads it. It names the model as the fix
    /// and the waiver as the only exception, and says outright that another spelling of the same
    /// SQL is reported too, because rewriting the call is the move an agent reaches for first.
    /// </remarks>
    public static readonly DiagnosticDescriptor NoRawSqlInMigrations = new(
        id: DiagnosticIds.NoRawSqlInMigrations,
        title: "Raw SQL in a migration needs a waiver",
        messageFormat:
            "Do not issue raw SQL from a migration. It escapes the EF Core model and the review a "
            + "model change gets. Make the change in the model and let the migration be generated "
            + "from it, or use a typed MigrationBuilder operation. If raw SQL is the only way, such "
            + "as a row-level security policy or a data backfill, it needs a waiver a human "
            + "approves. Calling Sql another way or building a SqlOperation by hand is reported too.",
        category: MigrationCategory,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description:
            "A migration should be generated from the model, so every schema change is one a "
            + "reviewer reads in the model. Raw SQL runs outside it: nothing in the model records a "
            + "trigger, a policy or a backfill a migration added by hand. Reports a call to "
            + "MigrationBuilder.Sql or an override of it, early or late bound, a reference to it as a "
            + "method group, and the construction of a SqlOperation, a type derived from one or a "
            + "type parameter constrained to one, wherever it is "
            + "written, generated code included. Test projects and projects that do not reference EF "
            + "Core's relational migrations are not analyzed.",
        helpLinkUri: NoRawSqlInMigrationsDocs,
        customTags: WellKnownDiagnosticTags.NotConfigurable);

    /// <summary>TVRM0011 <c>no-subtype-branching</c>.</summary>
    public static readonly DiagnosticDescriptor NoSubtypeBranching = new(
        id: DiagnosticIds.NoSubtypeBranching,
        title: "Do not branch on which subtype a value is",
        messageFormat:
            "This tests whether a '{0}' is a '{1}'. Put the behavior that varies by subtype on '{0}' "
            + "as a virtual or abstract member, override it in '{1}', and call it instead of "
            + "branching on the subtype.",
        category: DesignCategory,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description:
            "Branching on which subtype a value is spreads one hierarchy's behavior across its "
            + "callers, and every new subtype has to find each branch. Inheritance belongs to a "
            + "closed set of persisted kinds, and there the behavior belongs on the base. Reported "
            + "when the tested type and the subtype are both declared in the compiling assembly "
            + "and the base is a class that is not a record, or the test sits inside the hierarchy "
            + "itself. Record unions tested by their callers, interfaces, object, value types and "
            + "generated code are out of scope.",
        helpLinkUri: NoSubtypeBranchingDocs,
        customTags: WellKnownDiagnosticTags.NotConfigurable);

    /// <summary>TVRM0012 <c>no-assertion-in-loop</c>.</summary>
    public static readonly DiagnosticDescriptor NoAssertionInLoop = new(
        id: DiagnosticIds.NoAssertionInLoop,
        title: "Do not assert inside a loop",
        messageFormat:
            "This loop asserts on every iteration, so the first failing case stops the test and "
            + "hides the rest. Use a parameterised test with one case per row, or collect the "
            + "results and assert once. An AssertionScope around the whole loop is exempt.",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description:
            "An assertion in a for, foreach, while or do loop, or in a delegate passed to ForEach, "
            + "throws on the first failing case and never evaluates the others. A parameterised test "
            + "reports every case on its own row, and one assertion over the collected results, such "
            + "as BeEquivalentTo or AllSatisfy, names every mismatch together. Each loop is reported "
            + "once, with its assertions as additional locations. An AssertionScope that encloses "
            + "the loop collects every failure, so it is exempt; one opened inside the loop body is "
            + "not. A for loop with constant bounds whose body never reads its counter, and an "
            + "assertion on the clock that guards a while or do poll's deadline, are exempt.",
        helpLinkUri: SkillReferences + "dotnet-awesome-assertions.md#never-assert-inside-a-loop-custom-rule",
        customTags: WellKnownDiagnosticTags.NotConfigurable);

    /// <summary>TVRM0013 <c>no-domain-static-helper</c>.</summary>
    public static readonly DiagnosticDescriptor NoDomainStaticHelper = new(
        id: DiagnosticIds.NoDomainStaticHelper,
        title: "Public static helper in a domain project",
        messageFormat:
            "'{0}' is a public static helper in a domain project; put this behaviour on the type it "
            + "belongs to or on a value object",
        category: DesignCategory,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description:
            "Static imperative helpers pull behaviour away from the type it belongs to, so domain "
            + "invariants end up enforced by whoever remembers to call the helper. Constants, static "
            + "readonly fields and other static data, classes holding only extension methods, "
            + "and factories in an *Errors catalog that return an Error or Result type are exempt. A "
            + "helper on an enum belongs in an extension method.",
        helpLinkUri: NoDomainStaticHelperDocs,
        customTags: WellKnownDiagnosticTags.NotConfigurable);

    /// <summary>TVRM0014 <c>prefer-linq-projection</c>.</summary>
    public static readonly DiagnosticDescriptor PreferLinqProjection = new(
        id: DiagnosticIds.PreferLinqProjection,
        title: "Build a collection with a LINQ projection, not a loop that adds to it",
        messageFormat: "This loop only fills '{0}'; build it with {1}",
        category: DesignCategory,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: PreferLinqDescription,
        helpLinkUri: PreferLinqDocs,
        customTags: WellKnownDiagnosticTags.NotConfigurable);

    /// <summary>TVRM0015 <c>prefer-linq-sum</c>.</summary>
    public static readonly DiagnosticDescriptor PreferLinqSum = new(
        id: DiagnosticIds.PreferLinqSum,
        title: "Compute a total with Sum, not a loop that adds to it",
        messageFormat: "This loop only adds to '{0}'; compute it with {1}",
        category: DesignCategory,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: PreferLinqDescription,
        helpLinkUri: PreferLinqDocs,
        customTags: WellKnownDiagnosticTags.NotConfigurable);

    /// <summary>TVRM0016 <c>prefer-linq-count</c>.</summary>
    public static readonly DiagnosticDescriptor PreferLinqCount = new(
        id: DiagnosticIds.PreferLinqCount,
        title: "Count with Count, not a loop that increments a counter",
        messageFormat: "This loop only increments '{0}'; compute it with {1}",
        category: DesignCategory,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: PreferLinqDescription,
        helpLinkUri: PreferLinqDocs,
        customTags: WellKnownDiagnosticTags.NotConfigurable);

    /// <summary>TVRM0017 <c>prefer-linq-any-all</c>.</summary>
    public static readonly DiagnosticDescriptor PreferLinqAnyAll = new(
        id: DiagnosticIds.PreferLinqAnyAll,
        title: "Test elements with Any or All, not a loop that returns a boolean",
        messageFormat: "This loop only answers whether {0}; return {1} instead",
        category: DesignCategory,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: PreferLinqDescription,
        helpLinkUri: PreferLinqDocs,
        customTags: WellKnownDiagnosticTags.NotConfigurable);

    /// <summary>TVRM0018 <c>prefer-linq-to-dictionary</c>.</summary>
    public static readonly DiagnosticDescriptor PreferLinqToDictionary = new(
        id: DiagnosticIds.PreferLinqToDictionary,
        title: "Build a dictionary with ToDictionary, not a loop that adds to it",
        messageFormat: "This loop only fills '{0}'; build it with {1}",
        category: DesignCategory,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: PreferLinqDescription,
        helpLinkUri: PreferLinqDocs,
        customTags: WellKnownDiagnosticTags.NotConfigurable);
}
