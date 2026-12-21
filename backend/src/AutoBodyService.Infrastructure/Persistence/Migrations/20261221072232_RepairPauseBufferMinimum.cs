using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AutoBodyService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RepairPauseBufferMinimum : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_RepairCapacity_PauseBuffer",
                table: "RepairCapacity");

            migrationBuilder.AlterColumn<int>(
                name: "PauseBufferDays",
                table: "RepairCapacity",
                type: "integer",
                nullable: false,
                defaultValue: 2,
                oldClrType: typeof(int),
                oldType: "integer",
                oldDefaultValue: 0);

            migrationBuilder.Sql("UPDATE \"RepairCapacity\" SET \"PauseBufferDays\" = 1 WHERE \"PauseBufferDays\" = 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_RepairCapacity_PauseBuffer",
                table: "RepairCapacity",
                sql: "\"PauseBufferDays\" BETWEEN 1 AND 15");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_RepairCapacity_PauseBuffer",
                table: "RepairCapacity");

            migrationBuilder.AlterColumn<int>(
                name: "PauseBufferDays",
                table: "RepairCapacity",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer",
                oldDefaultValue: 2);

            migrationBuilder.AddCheckConstraint(
                name: "CK_RepairCapacity_PauseBuffer",
                table: "RepairCapacity",
                sql: "\"PauseBufferDays\" BETWEEN 0 AND 15");
        }
    }
}
