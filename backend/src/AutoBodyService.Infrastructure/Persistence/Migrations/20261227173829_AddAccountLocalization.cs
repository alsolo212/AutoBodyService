using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AutoBodyService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAccountLocalization : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DescriptionRu",
                table: "PriceListItems",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NameRu",
                table: "PriceListItems",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MessageRu",
                table: "Notifications",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TitleRu",
                table: "Notifications",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Language",
                table: "AspNetUsers",
                type: "character varying(2)",
                maxLength: 2,
                nullable: false,
                defaultValue: "uk");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Users_Language",
                table: "AspNetUsers",
                sql: "\"Language\" IN ('uk', 'ru')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Users_Language",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "DescriptionRu",
                table: "PriceListItems");

            migrationBuilder.DropColumn(
                name: "NameRu",
                table: "PriceListItems");

            migrationBuilder.DropColumn(
                name: "MessageRu",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "TitleRu",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "Language",
                table: "AspNetUsers");
        }
    }
}
