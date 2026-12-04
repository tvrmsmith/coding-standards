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

    /// <summary>
    /// Runs <paramref name="sql"/> through <c>migrationBuilder.Sql</c> as a verbatim string. Markup
    /// is off when nothing is reported, so a <c>$$</c> body is SQL and not a caret marker.
    /// </summary>
    private static Task RunSql(string sql, bool reported)
    {
        var call = "migrationBuilder.Sql(@\"" + sql.Replace("\"", "\"\"") + "\")";
        var test = new Test(withEntityFrameworkCore: true);
        test.TestState.Sources.Add(("Migration.cs", Usings + $$"""
            public class Statements : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    {{(reported ? "[|" + call + "|]" : call)}};
                }
            }
            """));
        if (!reported)
        {
            test.TestState.MarkupHandling = MarkupMode.None;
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
                    [|migrationBuilder.Sql("CREATE INDEX IX_Orders_Created ON Orders (Created)")|];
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
                            ALTER TABLE Orders
                                ALTER COLUMN Total SET NOT NULL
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
                    migrationBuilder.Operations.Add([|new SqlOperation { Sql = "CREATE EXTENSION citext" }|]);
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
                    SqlOperation operation = [|new() { Sql = "CREATE EXTENSION citext" }|];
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
                public TriggerOperation(string sql) => [|Sql|] = sql;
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
                    [|operation.Sql|] = sql;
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
            "20260101000000_AddCreatedIndex.cs",
            "// <auto-generated />\n" + Usings + """
            public class AddCreatedIndex : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    [|migrationBuilder.Sql("CREATE INDEX IX_Orders_Created ON Orders (Created)")|];
                }
            }
            """));

    [Theory]
    [InlineData("CREATE INDEX IX_Orders_Created ON Orders (Created)")]
    [InlineData("create unique index concurrently if not exists \"IX_Orders_Number\" on \"Orders\" (\"Number\" DESC NULLS LAST) INCLUDE (\"Total\")")]
    [InlineData("CREATE INDEX IX_Orders_Tags ON Orders USING gin (Tags jsonb_path_ops)")]
    [InlineData("DROP INDEX IX_Orders_Created")]
    [InlineData("ALTER TABLE Orders ADD CONSTRAINT CK_Orders_Total CHECK (Total >= 0)")]
    [InlineData("ALTER TABLE Orders DROP CONSTRAINT CK_Orders_Total")]
    [InlineData("CREATE EXTENSION IF NOT EXISTS citext")]
    [InlineData("ALTER TABLE Orders ALTER COLUMN Total TYPE numeric(12, 2)")]
    [InlineData("ALTER TABLE Orders ALTER COLUMN Created SET DEFAULT now()")]
    [InlineData("ALTER TABLE Orders ALTER COLUMN Total DROP NOT NULL")]
    public Task FiresOnAStatementTheModelCouldExpress(string sql) => RunSql(sql, reported: true);

    [Theory]
    [InlineData("CREATE FUNCTION audit() RETURNS trigger AS $$ BEGIN INSERT INTO Audit VALUES (1); CREATE INDEX x ON y (z); RETURN NEW; END $$ LANGUAGE plpgsql")]
    [InlineData("CREATE OR REPLACE FUNCTION total(o Orders) RETURNS numeric AS $body$ SELECT o.Total; $body$ LANGUAGE sql")]
    [InlineData("DROP FUNCTION audit()")]
    [InlineData("CREATE TRIGGER audit AFTER INSERT ON Orders FOR EACH ROW EXECUTE FUNCTION audit()")]
    [InlineData("create or replace trigger audit after update on Orders for each row execute function audit()")]
    [InlineData("DROP TRIGGER audit ON Orders")]
    [InlineData("GRANT SELECT ON Orders TO reporting")]
    [InlineData("REVOKE SELECT ON Orders FROM reporting")]
    [InlineData("CREATE VIEW OpenOrders AS SELECT * FROM Orders WHERE Closed IS NULL")]
    [InlineData("CREATE OR REPLACE VIEW OpenOrders AS SELECT Id FROM Orders")]
    [InlineData("CREATE MATERIALIZED VIEW Totals AS SELECT sum(Total) FROM Orders")]
    [InlineData("DROP VIEW OpenOrders")]
    [InlineData("INSERT INTO Statuses (Name) VALUES ('Open; pending')")]
    [InlineData("UPDATE Orders SET Total = 0 WHERE Total IS NULL")]
    [InlineData("DELETE FROM Orders WHERE Id < 0")]
    [InlineData("CREATE INDEX IX_Orders_Email ON Orders (lower(Email))")]
    [InlineData("CREATE INDEX IX_Orders_Customer ON Orders ((Data ->> 'customer'))")]
    [InlineData("CREATE UNIQUE INDEX IX_Orders_Open ON Orders (Number) WHERE Closed IS NULL")]
    [InlineData("-- backfill; then grant\n/* CREATE INDEX x ON y (z); */ UPDATE Orders SET Total = 0; GRANT SELECT ON Orders TO reporting;")]
    [InlineData("/* outer /* inner */ CREATE INDEX x ON y (z); */ UPDATE Orders SET Total$Net = 0")]
    [InlineData("CREATE VIEW OpenOrders AS SELECT Id FROM Orders\nGO\nGRANT SELECT ON OpenOrders TO reporting")]
    [InlineData("GRANT SELECT, CREATE, ALTER ON SCHEMA sales TO reporting\nREVOKE EXECUTE ON FUNCTION audit() FROM reporting")]
    [InlineData("CREATE TRIGGER audit AFTER INSERT OR UPDATE ON Orders FOR EACH ROW EXECUTE PROCEDURE audit()\nGRANT SELECT ON Orders TO reporting")]
    [InlineData("UPDATE Orders SET Comment = NULL WHERE Comment = ''")]
    [InlineData("INSERT INTO Notes (Comment) VALUES ('Placed')")]
    [InlineData("CREATE VIEW OrderNotes AS SELECT Comment, Id FROM Orders")]
    public Task SilentOnStatementsWithNoModelApi(string sql) => RunSql(sql, reported: false);

    [Theory]
    [InlineData("UPDATE Orders SET Total = 0; CREATE INDEX IX_Orders_Total ON Orders (Total)")]
    [InlineData("UPDATE Orders SET Total = 0\nCREATE INDEX IX_Orders_Total ON Orders (Total)")]
    [InlineData("GRANT SELECT ON Orders TO reporting\nALTER TABLE Orders ADD CONSTRAINT CK_Orders_Total CHECK (Total >= 0)")]
    [InlineData("CREATE VIEW OpenOrders AS SELECT Id FROM Orders\nGO\nCREATE INDEX IX_Orders_Total ON Orders (Total)")]
    [InlineData("UPDATE Orders SET Total = 0\nCOMMENT ON TABLE Orders IS 'Placed orders'")]
    [InlineData("UPDATE Orders SET Total = 0\nEXEC sp_executesql N'CREATE INDEX IX_Orders_Total ON Orders (Total)'")]
    [InlineData("CREATE POLICY tenant ON Orders USING (TenantId = current_setting('app.tenant')::int)")]
    [InlineData("CREATE TRIGGER audit AFTER INSERT ON Orders BEGIN SELECT 1; END")]
    [InlineData("UPDATE Orders SET Note = 'unterminated")]
    [InlineData("-- nothing runs")]
    [InlineData("UPDATE Orders SET Note = E'a\\'b'; CREATE INDEX IX_Orders_Total ON Orders (Total); UPDATE Orders SET Note = E'c\\'d'")]
    [InlineData("UPDATE Orders SET Note = 'a\\'b'; CREATE INDEX IX_Orders_Total ON Orders (Total); UPDATE Orders SET Note = 'c\\'d'")]
    [InlineData("UPDATE Orders SET Total$x$ = 0; CREATE INDEX IX_Orders_Total ON Orders (Total); UPDATE Orders SET Total$x$ = 0")]
    [InlineData("UPDATE Orders SET Total = 0 /* /* */ ' */; CREATE INDEX IX_Orders_Total ON Orders (Total); UPDATE Orders SET Note = 'x' -- it's")]
    [InlineData("UPDATE Orders SET Data['a]'] = '1'; CREATE INDEX IX_Orders_Total ON Orders (Total); UPDATE Orders SET Note = 'x' -- it's")]
    [InlineData("")]
    public Task FiresWhenTheStatementsCannotBePlaced(string sql) => RunSql(sql, reported: true);

    [Fact]
    public Task ClassifiesSqlBuiltFromConstants() =>
        Run("""
            public class Backfill : Migration
            {
                private const string Table = "Orders";

                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    migrationBuilder.Sql("UPDATE " + Table + " SET Total = 0", suppressTransaction: true);
                    [|migrationBuilder.Sql($"CREATE INDEX IX_{Table}_Total ON {Table} (Total)")|];
                }
            }
            """);

    [Fact]
    public Task ClassifiesTheSqlASqlOperationInitializerSets() =>
        Run("""
            public class TriggerOperation : SqlOperation
            {
            }

            public class ByHand : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    migrationBuilder.Operations.Add(new SqlOperation { Sql = "GRANT SELECT ON Orders TO reporting" });
                    SqlOperation targetTyped = new() { Sql = "UPDATE Orders SET Total = 0" };
                    migrationBuilder.Operations.Add(targetTyped);
                    migrationBuilder.Operations.Add([|new SqlOperation()|]);
                    migrationBuilder.Operations.Add([|new TriggerOperation { Sql = "GRANT SELECT ON Orders TO reporting" }|]);
                }
            }
            """);

    [Fact]
    public Task FiresOnSqlSetOnAnOperationThatAlreadyExists() =>
        Run("""
            public class Reassigned : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    var operation = new SqlOperation { Sql = "UPDATE Orders SET Total = 0" };
                    [|operation.Sql|] = "CREATE INDEX IX_Orders_Total ON Orders (Total)";
                    operation.Sql = "GRANT SELECT ON Orders TO reporting";
                    [|operation.Sql|] += "; CREATE INDEX IX_Orders_Total ON Orders (Total)";
                    ([|operation.Sql|], _) = ("CREATE INDEX IX_Orders_Total ON Orders (Total)", 0);
                    migrationBuilder.Operations.Add(operation);
                }
            }
            """);

    [Fact]
    public Task FiresOnTextItCannotRead() =>
        Run("""
            public class FromVariable : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    var sql = "UPDATE Orders SET Total = 0";
                    [|migrationBuilder.Sql(sql)|];
                    dynamic builder = migrationBuilder;
                    [|builder.Sql("UPDATE Orders SET Total = 0")|];
                }
            }
            """);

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
