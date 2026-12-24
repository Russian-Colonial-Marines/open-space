// Arcane-Start
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Content.Server.Database.Migrations.Postgres;

[DbContext(typeof(PostgresServerDbContext))]
[Migration("20261222000000_ArcaneWingGradient")]
public sealed class ArcaneWingGradient : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "wing_gradient_data", table: "profile", type: "text", nullable: true);
        // Preview builds embedded the two wing fields in hair JSON. The wing reader ignores unrelated keys.
        // Copy before an older server can replace the hair document. Malformed JSON cannot abort migration.
        migrationBuilder.Sql("""
            UPDATE profile SET wing_gradient_data = hair_gradient_data
            WHERE hair_gradient_data LIKE '%"WingTipColor"%';
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "wing_gradient_data", table: "profile");
    }
}
// Arcane-End
