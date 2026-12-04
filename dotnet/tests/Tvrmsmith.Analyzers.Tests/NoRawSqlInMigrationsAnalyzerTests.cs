using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Tvrmsmith.Analyzers.Tests;

/// <summary>TVRM0010 <c>no-raw-sql-in-migrations</c>.</summary>
/// <remarks>
/// Every snippet compiles against the real <c>Microsoft.EntityFrameworkCore.Relational</c>, because
/// the rule is keyed on EF's own symbols and a stub could bind a shape EF never has. Each reported
/// span is marked <c>[|...|]</c> in the source.
/// </remarks>
public class NoRawSqlInMigrationsAnalyzerTests
{
    private const string Usings = """
        #nullable enable
        using System;
        using Microsoft.EntityFrameworkCore.Migrations;
        using Microsoft.EntityFrameworkCore.Migrations.Operations;
        using Microsoft.EntityFrameworkCore.Migrations.Operations.Builders;

        """;

    private static readonly string EntityFrameworkCoreVersion = Assembly.GetExecutingAssembly()
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "EntityFrameworkCoreVersion")
        .Value!;

    private static readonly string XunitVersion = Assembly.GetExecutingAssembly()
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "XunitVersion")
        .Value!;

    private static Task Run(string source) => RunFiles(("Migration.cs", Usings + source));

    private static Task RunFiles(params (string Name, string Source)[] files)
    {
        var test = new Test(withEntityFrameworkCore: true);
        foreach (var file in files)
        {
            test.TestState.Sources.Add((file.Name, file.Source));
        }

        return test.RunAsync(CancellationToken.None);
    }

    [Fact]
    public Task FiresOnSqlInAMigration() =>
        Run("""
            public class AddAuditTrigger : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    [|migrationBuilder.Sql("CREATE TRIGGER audit AFTER INSERT ON Orders BEGIN SELECT 1; END")|];
                }
            }
            """);

    [Theory]
    [InlineData("CREATE TRIGGER audit AFTER INSERT ON Orders FOR EACH ROW EXECUTE FUNCTION audit_row()")]
    [InlineData("CREATE OR REPLACE FUNCTION audit_row() RETURNS trigger AS 'BEGIN RETURN NEW; END' LANGUAGE plpgsql")]
    [InlineData("CREATE VIEW OpenOrders AS SELECT * FROM Orders WHERE Closed IS NULL")]
    [InlineData("GRANT SELECT ON Orders TO reporting")]
    [InlineData("UPDATE Orders SET Total = 0 WHERE Total IS NULL")]
    [InlineData("INSERT INTO Statuses (Name) VALUES ('Open')")]
    [InlineData("CREATE INDEX IX_Orders_Lower ON Orders (lower(Email))")]
    [InlineData("CREATE INDEX IX_Orders_Open ON Orders (Created) WHERE Closed IS NULL")]
    public Task FiresOnSqlOfEveryKind(string sql) =>
        Run($$"""
            public class Change : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    [|migrationBuilder.Sql("{{sql}}")|];
                }
            }
            """);

    [Fact]
    public Task FiresOnSqlWithNamedArgumentsAndARawStringSpanningLines() =>
        Run(""""
            public class Backfill : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    [|migrationBuilder.Sql(
                        suppressTransaction: true,
                        sql: """
                            UPDATE Orders SET Total = 0 WHERE Total IS NULL
                            """)|];
                }
            }
            """");

    [Fact]
    public Task FiresOnSqlReachedThroughAConditionalAccess() =>
        Run("""
            public class Policies : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    MigrationBuilder? builder = migrationBuilder;
                    builder?[|.Sql("CREATE POLICY tenant ON Orders USING (TenantId = 1)")|];
                }
            }
            """);

    [Fact]
    public Task FiresOnSqlAsAMethodGroup() =>
        Run("""
            public class Deferred : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    Func<string, bool, OperationBuilder<SqlOperation>> run = [|migrationBuilder.Sql|];
                    run("DROP TABLE Legacy", false);
                }
            }
            """);

    [Fact]
    public Task FiresInsideAHelperThatWrapsSqlAndNotAtItsCallers() =>
        Run("""
            public static class TriggerExtensions
            {
                public static void CreateAuditTrigger(this MigrationBuilder migrationBuilder, string table) =>
                    [|migrationBuilder.Sql($"CREATE TRIGGER audit_{table} AFTER INSERT ON {table} BEGIN SELECT 1; END")|];
            }

            public class AddAuditTriggers : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    migrationBuilder.CreateAuditTrigger("Orders");
                    migrationBuilder.CreateAuditTrigger("Invoices");
                }
            }
            """);

    [Fact]
    public Task FiresOnASqlOperationBuiltByHand() =>
        Run("""
            public class ByHand : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    migrationBuilder.Operations.Add([|new SqlOperation { Sql = "DELETE FROM Orders" }|]);
                }
            }
            """);

    [Fact]
    public Task FiresOnATargetTypedSqlOperation() =>
        Run("""
            public class TargetTyped : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    SqlOperation operation = [|new() { Sql = "DELETE FROM Orders" }|];
                    migrationBuilder.Operations.Add(operation);
                }
            }
            """);

    [Fact]
    public Task FiresOnATypeDerivedFromSqlOperation() =>
        Run("""
            public class TriggerOperation : SqlOperation
            {
            }

            public class Derived : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    migrationBuilder.Operations.Add([|new TriggerOperation { Sql = "CREATE TRIGGER t AFTER INSERT ON Orders BEGIN SELECT 1; END" }|]);
                }
            }
            """);

    [Fact]
    public Task FiresOnASqlOperationConstructedLateBoundThroughDynamic() =>
        Run("""
            public class TriggerOperation : SqlOperation
            {
                public TriggerOperation(string sql) => Sql = sql;
            }

            public class LateBoundConstruction : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    object statement = "CREATE TRIGGER t AFTER INSERT ON Orders BEGIN SELECT 1; END";
                    migrationBuilder.Operations.Add([|new TriggerOperation((dynamic)statement)|]);
                }
            }
            """);

    [Fact]
    public Task FiresOnAnOverrideOfSqlAndOnTheBaseCallInsideIt() =>
        Run("""
            public class LoggingMigrationBuilder : MigrationBuilder
            {
                public LoggingMigrationBuilder(string? activeProvider)
                    : base(activeProvider)
                {
                }

                public override OperationBuilder<SqlOperation> Sql(string sql, bool suppressTransaction = false) =>
                    [|base.Sql(sql, suppressTransaction)|];
            }

            public static class Runner
            {
                public static void Run(LoggingMigrationBuilder builder) =>
                    [|builder.Sql("DROP TABLE Legacy")|];
            }
            """);

    [Fact]
    public Task FiresOnSqlCalledLateBoundThroughDynamic() =>
        Run("""
            public class LateBound : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    dynamic builder = migrationBuilder;
                    [|builder.Sql("DROP TABLE Legacy")|];
                    object statement = "DROP TABLE Archive";
                    [|migrationBuilder.Sql((dynamic)statement)|];
                }
            }
            """);

    [Fact]
    public Task FiresOnASqlOperationBuiltThroughAConstrainedTypeParameter() =>
        Run("""
            public static class Operations
            {
                public static T Create<T>(string sql)
                    where T : SqlOperation, new()
                {
                    var operation = [|new T()|];
                    operation.Sql = sql;
                    return operation;
                }
            }
            """);

    [Fact]
    public Task SilentOnALateBoundSqlCallOnALookalike() =>
        Run("""
            public sealed class Database
            {
                public void Sql(string sql) { }
            }

            public static class Seeder
            {
                public static void Seed(Database database, object statement) => database.Sql((dynamic)statement);

                public static T Create<T>()
                    where T : new() => new T();
            }
            """);

    [Fact]
    public Task FiresInAFileMarkedAutoGenerated() =>
        RunFiles((
            "20260101000000_AddAuditTrigger.cs",
            "// <auto-generated />\n" + Usings + """
            public class AddAuditTrigger : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    [|migrationBuilder.Sql("CREATE TRIGGER audit AFTER INSERT ON Orders BEGIN SELECT 1; END")|];
                }
            }
            """));

    [Fact]
    public Task SilentOnTypedOperationsAndTheSqlFragmentsTheModelOwns() =>
        Run("""
            public class AddOrders : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    migrationBuilder.CreateTable(
                        name: "Orders",
                        columns: table => new
                        {
                            Id = table.Column<int>(nullable: false),
                            Created = table.Column<DateTime>(nullable: false, defaultValueSql: "CURRENT_TIMESTAMP"),
                        },
                        constraints: table => table.PrimaryKey("PK_Orders", x => x.Id));
                    migrationBuilder.CreateIndex(name: "IX_Orders_Created", table: "Orders", column: "Created", filter: "Created IS NOT NULL");
                    migrationBuilder.AddCheckConstraint(name: "CK_Orders_Id", table: "Orders", sql: "Id > 0");
                }
            }
            """);

    [Fact]
    public Task SilentOnReadingTheSqlOfAnOperationItDidNotBuild() =>
        Run("""
            public static class Inspector
            {
                public static string Describe(SqlOperation operation) => operation.Sql;
            }
            """);

    [Fact]
    public Task SilentOnALookalikeSqlMethodOutsideEntityFrameworkCore() =>
        Run("""
            public sealed class Database
            {
                public void Sql(string sql) { }
            }

            public static class Seeder
            {
                public static void Seed(Database database) => database.Sql("DELETE FROM Orders");
            }
            """);

    [Fact]
    public Task SilentWhenTheCompilationDoesNotReferenceEntityFrameworkCore()
    {
        var test = new Test(withEntityFrameworkCore: false)
        {
            TestCode = """
                namespace Data
                {
                    public sealed class MigrationBuilder
                    {
                        public void Sql(string sql) { }
                    }

                    public sealed class SqlOperation
                    {
                    }

                    public static class Seeder
                    {
                        public static SqlOperation Seed(MigrationBuilder builder)
                        {
                            builder.Sql("DELETE FROM Orders");
                            return new SqlOperation();
                        }
                    }
                }
                """,
        };
        return test.RunAsync(CancellationToken.None);
    }

    [Theory]
    [InlineData("Orders.Data.Tests", false)]
    [InlineData("Orders.Data", true)]
    public Task SilentInATestProject(string assemblyName, bool referencesXunit)
    {
        var test = new Test(withEntityFrameworkCore: true, assemblyName)
        {
            TestCode = Usings + """
                public static class MigrationStubs
                {
                    public static void Verify(MigrationBuilder migrationBuilder) =>
                        migrationBuilder.Sql("CREATE INDEX IX_Orders_Created ON Orders (Created)");
                }
                """,
        };
        if (referencesXunit)
        {
            test.ReferenceAssemblies = test.ReferenceAssemblies.AddPackages([new PackageIdentity("xunit", XunitVersion)]);
        }

        return test.RunAsync(CancellationToken.None);
    }

    /// <summary>
    /// The harness names its compilation <c>TestProject</c>, which test-project recognition
    /// accepts, so every test names it <paramref name="assemblyName"/> instead.
    /// </summary>
    private sealed class Test : CSharpAnalyzerTest<NoRawSqlInMigrationsAnalyzer, DefaultVerifier>
    {
        public Test(bool withEntityFrameworkCore, string assemblyName = "Orders.Data")
        {
            ReferenceAssemblies = withEntityFrameworkCore
                ? ReferenceAssemblies.Net.Net80.AddPackages(
                    [new PackageIdentity("Microsoft.EntityFrameworkCore.Relational", EntityFrameworkCoreVersion)])
                : ReferenceAssemblies.Net.Net80;
            SolutionTransforms.Add((solution, projectId) => solution.WithProjectAssemblyName(projectId, assemblyName));
        }
    }
}
