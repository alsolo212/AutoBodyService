using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AutoBodyService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InspectionRescheduling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InspectionRescheduleEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AppointmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorId = table.Column<string>(type: "text", nullable: false),
                    PreviousStartUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    NewStartUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ChangedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InspectionRescheduleEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InspectionRescheduleEvents_Appointments_AppointmentId",
                        column: x => x.AppointmentId,
                        principalTable: "Appointments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InspectionRescheduleEvents_AspNetUsers_ActorId",
                        column: x => x.ActorId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InspectionRescheduleEvents_ActorId",
                table: "InspectionRescheduleEvents",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_InspectionRescheduleEvents_AppointmentId_ChangedAtUtc",
                table: "InspectionRescheduleEvents",
                columns: new[] { "AppointmentId", "ChangedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM "InspectionRescheduleEvents") THEN
                        RAISE EXCEPTION 'Cannot remove inspection reschedule history while events exist';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropTable(
                name: "InspectionRescheduleEvents");
        }
    }
}
