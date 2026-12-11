using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AutoBodyService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AppointmentRegistrationNumber : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RegistrationNumber",
                table: "Appointments",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM "Appointments" WHERE "RegistrationNumber" IS NOT NULL) THEN
                        RAISE EXCEPTION 'Cannot revert: vehicle registration numbers exist.';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropColumn(
                name: "RegistrationNumber",
                table: "Appointments");
        }
    }
}
