using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AutoBodyService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RepairForecastAndPauseHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ForecastFinishUtc",
                table: "RepairPlan",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RemainingWorkDays",
                table: "RepairPauses",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "RepairForecastChanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AppointmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    PauseId = table.Column<Guid>(type: "uuid", nullable: true),
                    PreviousFinishUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    NewFinishUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PreviousReturn = table.Column<DateOnly>(type: "date", nullable: true),
                    NewReturn = table.Column<DateOnly>(type: "date", nullable: true),
                    ActorId = table.Column<string>(type: "text", nullable: false),
                    ChangedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RepairForecastChanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RepairForecastChanges_Appointments_AppointmentId",
                        column: x => x.AppointmentId,
                        principalTable: "Appointments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RepairForecastChanges_AspNetUsers_ActorId",
                        column: x => x.ActorId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RepairForecastChanges_RepairPauses_PauseId",
                        column: x => x.PauseId,
                        principalTable: "RepairPauses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RepairForecastChanges_ActorId",
                table: "RepairForecastChanges",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_RepairForecastChanges_AppointmentId_ChangedAtUtc",
                table: "RepairForecastChanges",
                columns: new[] { "AppointmentId", "ChangedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_RepairForecastChanges_PauseId",
                table: "RepairForecastChanges",
                column: "PauseId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RepairForecastChanges");

            migrationBuilder.DropColumn(
                name: "ForecastFinishUtc",
                table: "RepairPlan");

            migrationBuilder.DropColumn(
                name: "RemainingWorkDays",
                table: "RepairPauses");
        }
    }
}
