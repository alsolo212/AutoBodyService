using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AutoBodyService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ScheduledRepairPause : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ForecastAfterSchedulingUtc",
                table: "RepairPauses",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ForecastBeforeSchedulingUtc",
                table: "RepairPauses",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsScheduled",
                table: "RepairPauses",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ForecastAfterSchedulingUtc",
                table: "RepairPauses");

            migrationBuilder.DropColumn(
                name: "ForecastBeforeSchedulingUtc",
                table: "RepairPauses");

            migrationBuilder.DropColumn(
                name: "IsScheduled",
                table: "RepairPauses");
        }
    }
}
