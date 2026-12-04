using Microsoft.EntityFrameworkCore.Migrations;

namespace Consumer.Migrations;

// TVRM0010 no-raw-sql-in-migrations.
public class AddAuditTrigger : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("CREATE TRIGGER audit AFTER INSERT ON Orders BEGIN SELECT 1; END");
}
