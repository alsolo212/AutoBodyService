using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AutoBodyService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RepairActualDates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "ActualRepairFinishedOn",
                table: "Appointments",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ActualRepairStartedOn",
                table: "Appointments",
                type: "date",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM "Appointments" WHERE "ActualRepairStartedOn" IS NOT NULL OR "ActualRepairFinishedOn" IS NOT NULL) THEN
                        RAISE EXCEPTION 'Cannot revert: actual repair dates exist.';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropColumn(
                name: "ActualRepairFinishedOn",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "ActualRepairStartedOn",
                table: "Appointments");
        }
    }
}
