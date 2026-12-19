using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AutoBodyService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InspectionFact : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "InspectedBookingStartUtc",
                table: "Appointments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "InspectionPerformed",
                table: "Appointments",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateOnly>(
                name: "InspectionPerformedOn",
                table: "Appointments",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "InspectionRecordedAtUtc",
                table: "Appointments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InspectionRecordedById",
                table: "Appointments",
                type: "character varying(450)",
                maxLength: 450,
                nullable: true);

            // A normal transition to Scheduled required explicit confirmation of the inspection.
            // A later changed booking represents a different visit, so do not attach that fact to it.
            migrationBuilder.Sql("""
                UPDATE "Appointments" AS a
                SET "InspectionPerformed" = TRUE, "InspectedBookingStartUtc" = a."InspectionStartUtc"
                WHERE EXISTS (
                    SELECT 1 FROM "AppointmentStatusEvents" AS e
                    WHERE e."AppointmentId" = a."Id" AND e."FromStatus" = 0 AND e."ToStatus" = 1 AND NOT e."IsCorrection"
                      AND NOT EXISTS (SELECT 1 FROM "AppointmentStatusEvents" AS later
                          WHERE later."AppointmentId" = a."Id" AND later."NewInspectionStartUtc" IS NOT NULL
                            AND later."NewInspectionStartUtc" <> later."PreviousInspectionStartUtc" AND later."ChangedAtUtc" >= e."ChangedAtUtc")
                ) OR EXISTS (
                    SELECT 1 FROM "AdminAuditEvents" AS audit
                    WHERE a."Status" = 0 AND audit."ObjectType" = 'Appointment' AND audit."ObjectId" = a."Id"::text
                      AND audit."Action" = 'RepairPlanChanged'
                      AND EXISTS (SELECT 1 FROM "RepairPlan" AS p WHERE p."AppointmentId" = a."Id")
                      AND NOT EXISTS (SELECT 1 FROM "AppointmentStatusEvents" AS prior
                          WHERE prior."AppointmentId" = a."Id" AND prior."FromStatus" IS NOT NULL
                            AND prior."ChangedAtUtc" <= audit."OccurredAtUtc")
                      AND NOT EXISTS (SELECT 1 FROM "AppointmentStatusEvents" AS later
                          WHERE later."AppointmentId" = a."Id" AND later."NewInspectionStartUtc" IS NOT NULL
                            AND later."NewInspectionStartUtc" <> later."PreviousInspectionStartUtc" AND later."ChangedAtUtc" >= audit."OccurredAtUtc")
                );
                """);
            migrationBuilder.DropCheckConstraint(name: "CK_ManualContactEvent_Reason", table: "ManualContactEvents");
            migrationBuilder.AddCheckConstraint(name: "CK_ManualContactEvent_Reason", table: "ManualContactEvents", sql: "\"Reason\" BETWEEN 0 AND 5");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM "Appointments" WHERE "InspectionPerformed") THEN
                        RAISE EXCEPTION 'Cannot remove inspection facts while recorded inspections exist';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropCheckConstraint(name: "CK_ManualContactEvent_Reason", table: "ManualContactEvents");
            migrationBuilder.AddCheckConstraint(name: "CK_ManualContactEvent_Reason", table: "ManualContactEvents", sql: "\"Reason\" BETWEEN 0 AND 4");
            migrationBuilder.DropColumn(
                name: "InspectedBookingStartUtc",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "InspectionPerformed",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "InspectionPerformedOn",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "InspectionRecordedAtUtc",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "InspectionRecordedById",
                table: "Appointments");
        }
    }
}
