using Microsoft.EntityFrameworkCore.Migrations;

namespace Consumer.Migrations;

// TVRM0010 no-raw-sql-in-migrations.
public class AddCreatedIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("CREATE INDEX IX_Orders_Created ON Orders (Created)");
}
