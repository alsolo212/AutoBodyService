using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AutoBodyService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RepairRescheduleHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RepairRescheduleEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AppointmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorId = table.Column<string>(type: "text", nullable: false),
                    PreviousStartUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PreviousFinishUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PreviousCalendarDatesOnly = table.Column<bool>(type: "boolean", nullable: false),
                    NewStartUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    NewFinishUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    NewCalendarDatesOnly = table.Column<bool>(type: "boolean", nullable: false),
                    ChangedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RepairRescheduleEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RepairRescheduleEvents_Appointments_AppointmentId",
                        column: x => x.AppointmentId,
                        principalTable: "Appointments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RepairRescheduleEvents_AspNetUsers_ActorId",
                        column: x => x.ActorId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RepairRescheduleEvents_ActorId",
                table: "RepairRescheduleEvents",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_RepairRescheduleEvents_AppointmentId_ChangedAtUtc",
                table: "RepairRescheduleEvents",
                columns: new[] { "AppointmentId", "ChangedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RepairRescheduleEvents");
        }
    }
}
