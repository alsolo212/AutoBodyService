using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AutoBodyService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AttentionCapacity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AdditionalOrders",
                table: "RepairCapacity",
                type: "integer",
                nullable: false,
                defaultValue: 3);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "WorkplaceOccupiedAtUtc",
                table: "Appointments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "RepairOfferDismissals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AppointmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    PauseId = table.Column<Guid>(type: "uuid", nullable: true),
                    AgreedStart = table.Column<DateOnly>(type: "date", nullable: false),
                    AgreedFinish = table.Column<DateOnly>(type: "date", nullable: false),
                    ProposedStart = table.Column<DateOnly>(type: "date", nullable: false),
                    ProposedFinish = table.Column<DateOnly>(type: "date", nullable: false),
                    PauseReturn = table.Column<DateOnly>(type: "date", nullable: true),
                    PauseBufferDays = table.Column<int>(type: "integer", nullable: true),
                    ActorId = table.Column<string>(type: "text", nullable: false),
                    RecordedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RepairOfferDismissals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RepairOfferDismissals_Appointments_AppointmentId",
                        column: x => x.AppointmentId,
                        principalTable: "Appointments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RepairOfferDismissals_AspNetUsers_ActorId",
                        column: x => x.ActorId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RepairOfferDismissals_RepairPauses_PauseId",
                        column: x => x.PauseId,
                        principalTable: "RepairPauses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.UpdateData(
                table: "RepairCapacity",
                keyColumn: "Id",
                keyValue: 1,
                column: "AdditionalOrders",
                value: 3);

            migrationBuilder.AddCheckConstraint(
                name: "CK_RepairCapacity_AdditionalOrders",
                table: "RepairCapacity",
                sql: "\"AdditionalOrders\" BETWEEN 0 AND 10");

            migrationBuilder.CreateIndex(
                name: "IX_RepairOfferDismissals_ActorId",
                table: "RepairOfferDismissals",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_RepairOfferDismissals_AppointmentId_PauseId",
                table: "RepairOfferDismissals",
                columns: new[] { "AppointmentId", "PauseId" });

            migrationBuilder.CreateIndex(
                name: "IX_RepairOfferDismissals_PauseId",
                table: "RepairOfferDismissals",
                column: "PauseId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM "RepairOfferDismissals") OR
                       EXISTS (SELECT 1 FROM "Appointments" WHERE "WorkplaceOccupiedAtUtc" IS NOT NULL) OR
                       EXISTS (SELECT 1 FROM "RepairCapacity" WHERE "AdditionalOrders" <> 3) THEN
                        RAISE EXCEPTION 'Cannot revert: attention or workplace capacity data exists.';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropTable(
                name: "RepairOfferDismissals");

            migrationBuilder.DropCheckConstraint(
                name: "CK_RepairCapacity_AdditionalOrders",
                table: "RepairCapacity");

            migrationBuilder.DropColumn(
                name: "AdditionalOrders",
                table: "RepairCapacity");

            migrationBuilder.DropColumn(
                name: "WorkplaceOccupiedAtUtc",
                table: "Appointments");
        }
    }
}
