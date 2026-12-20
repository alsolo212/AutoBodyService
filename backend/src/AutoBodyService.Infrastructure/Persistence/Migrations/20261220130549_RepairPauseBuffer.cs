using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AutoBodyService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RepairPauseBuffer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PauseBufferDays",
                table: "RepairCapacity",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.UpdateData(
                table: "RepairCapacity",
                keyColumn: "Id",
                keyValue: 1,
                column: "PauseBufferDays",
                value: 2);

            migrationBuilder.AddCheckConstraint(
                name: "CK_RepairCapacity_PauseBuffer",
                table: "RepairCapacity",
                sql: "\"PauseBufferDays\" BETWEEN 0 AND 15");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_RepairCapacity_PauseBuffer",
                table: "RepairCapacity");

            migrationBuilder.DropColumn(
                name: "PauseBufferDays",
                table: "RepairCapacity");
        }
    }
}
