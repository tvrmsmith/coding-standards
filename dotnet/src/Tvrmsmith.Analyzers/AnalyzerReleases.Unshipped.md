; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
TVRM0001 | Tvrmsmith.Assertions | Warning | CombineAssertionsOnSameObjectAnalyzer, [Documentation](https://github.com/tvrmsmith/coding-standards/blob/main/plugins/coding-standards/skills/test-best-practices/references/dotnet-awesome-assertions.md#combining-assertions-beequivalentto-with-anonymous-objects)
TVRM0002 | Tvrmsmith.Assertions | Warning | NoSuppressionBeforeAssertionAnalyzer, [Documentation](https://github.com/tvrmsmith/coding-standards/blob/main/plugins/coding-standards/skills/test-best-practices/references/dotnet-awesome-assertions.md#null-safety-in-assertions-custom-rule)
TVRM0003 | Tvrmsmith.Assertions | Warning | NoAssertionEscapeCastAnalyzer, [Documentation](https://github.com/tvrmsmith/coding-standards/blob/main/plugins/coding-standards/skills/test-best-practices/references/dotnet-atlas.md#never-object-cast-to-escape-the-custom-type-custom-rule)
TVRM0004 | Tvrmsmith.Assertions | Warning | NoAssertionWithoutMatcherAnalyzer, [Documentation](https://github.com/tvrmsmith/coding-standards/blob/main/plugins/coding-standards/skills/test-best-practices/references/dotnet-awesome-assertions.md#assertions-must-actually-execute-custom-rule)
TVRM0005 | Tvrmsmith.Assertions | Warning | NoDroppedAsyncAssertionAnalyzer, [Documentation](https://github.com/tvrmsmith/coding-standards/blob/main/plugins/coding-standards/skills/test-best-practices/references/dotnet-awesome-assertions.md#assertions-must-actually-execute-custom-rule)
TVRM0006 | Tvrmsmith.Comments | Warning | CommentBlockLengthAnalyzer, [Documentation](https://github.com/tvrmsmith/coding-standards/blob/main/packages/eslint-plugin-tvrmsmith/docs/rules/comment-block-length.md)
TVRM0007 | Tvrmsmith.Assertions | Warning | NoAnonymousObjectComparisonAnalyzer, [Documentation](https://github.com/tvrmsmith/coding-standards/blob/main/plugins/coding-standards/skills/test-best-practices/references/dotnet-awesome-assertions.md#never-bundle-values-into-an-anonymous-subject-custom-rule)
TVRM0008 | Tvrmsmith.Comments | Warning | NoCommentsAnalyzer, [Documentation](https://github.com/tvrmsmith/coding-standards/blob/main/packages/eslint-plugin-tvrmsmith/docs/rules/no-comments.md)
TVRM0009 | Tvrmsmith.Tests | Warning | NoReflectionMemberWriteAnalyzer, [Documentation](https://github.com/tvrmsmith/coding-standards/blob/main/plugins/coding-standards/skills/test-best-practices/SKILL.md#never-write-members-through-reflection-custom-rule)
TVRM0010 | Tvrmsmith.Migrations | Warning | NoRawSqlInMigrationsAnalyzer, [Documentation](https://github.com/tvrmsmith/coding-standards/blob/main/dotnet/README.md#tvrm0010-no-raw-sql-in-migrations)
TVRM0011 | Tvrmsmith.Design | Warning | NoSubtypeBranchingAnalyzer, [Documentation](https://github.com/tvrmsmith/coding-standards/blob/main/dotnet/README.md#tvrm0011-no-subtype-branching)
TVRM0012 | Tvrmsmith.Assertions | Warning | NoAssertionInLoopAnalyzer, [Documentation](https://github.com/tvrmsmith/coding-standards/blob/main/plugins/coding-standards/skills/test-best-practices/references/dotnet-awesome-assertions.md#never-assert-inside-a-loop-custom-rule)
TVRM0013 | Tvrmsmith.Design | Warning | NoDomainStaticHelperAnalyzer, [Documentation](https://github.com/tvrmsmith/coding-standards/blob/main/plugins/coding-standards/skills/coding-standards/SKILL.md#logic-lives-with-its-data)
TVRM0014 | Tvrmsmith.Design | Warning | PreferLinqAnalyzer, [Documentation](https://github.com/tvrmsmith/coding-standards/blob/main/dotnet/README.md#tvrm0014-to-tvrm0018-prefer-linq)
TVRM0015 | Tvrmsmith.Design | Warning | PreferLinqAnalyzer, [Documentation](https://github.com/tvrmsmith/coding-standards/blob/main/dotnet/README.md#tvrm0014-to-tvrm0018-prefer-linq)
TVRM0016 | Tvrmsmith.Design | Warning | PreferLinqAnalyzer, [Documentation](https://github.com/tvrmsmith/coding-standards/blob/main/dotnet/README.md#tvrm0014-to-tvrm0018-prefer-linq)
TVRM0017 | Tvrmsmith.Design | Warning | PreferLinqAnalyzer, [Documentation](https://github.com/tvrmsmith/coding-standards/blob/main/dotnet/README.md#tvrm0014-to-tvrm0018-prefer-linq)
TVRM0018 | Tvrmsmith.Design | Warning | PreferLinqAnalyzer, [Documentation](https://github.com/tvrmsmith/coding-standards/blob/main/dotnet/README.md#tvrm0014-to-tvrm0018-prefer-linq)
