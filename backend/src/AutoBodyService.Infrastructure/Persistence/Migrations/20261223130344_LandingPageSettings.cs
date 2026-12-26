using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace AutoBodyService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LandingPageSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "LandingSections",
                columns: table => new
                {
                    Section = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Settings = table.Column<string>(type: "jsonb", nullable: false),
                    MediaId = table.Column<Guid>(type: "uuid", nullable: true),
                    MediaContentType = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    MediaBytes = table.Column<byte[]>(type: "bytea", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LandingSections", x => x.Section);
                    table.CheckConstraint("CK_LandingSections_Media", "(\"MediaId\" IS NULL AND \"MediaContentType\" IS NULL AND \"MediaBytes\" IS NULL)\nOR (\"MediaId\" IS NOT NULL AND \"MediaContentType\" IS NOT NULL AND \"MediaBytes\" IS NOT NULL\n    AND ( (\"Section\" = 'Brand' AND \"MediaContentType\" = 'image/png')\n       OR (\"Section\" IN ('Hero', 'About', 'Contacts') AND \"MediaContentType\" = 'image/webp') )\n    AND octet_length(\"MediaBytes\") BETWEEN 1 AND 5242880)");
                });

            migrationBuilder.InsertData(
                table: "LandingSections",
                columns: new[] { "Section", "MediaBytes", "MediaContentType", "MediaId", "Settings", "Version" },
                values: new object[,]
                {
                    { "About", null, null, null, "{\"eyebrow\":\"\\u041D\\u0410\\u0428 \\u041F\\u0406\\u0414\\u0425\\u0406\\u0414\",\"title\":\"\\u0420\\u0435\\u043C\\u043E\\u043D\\u0442 \\u043F\\u043E\\u0447\\u0438\\u043D\\u0430\\u0454\\u0442\\u044C\\u0441\\u044F \\u0437 \\u0440\\u043E\\u0437\\u043C\\u043E\\u0432\\u0438.\",\"description\":\"\\u041A\\u043E\\u0436\\u0435\\u043D \\u0430\\u0432\\u0442\\u043E\\u043C\\u043E\\u0431\\u0456\\u043B\\u044C \\u0456 \\u043A\\u043E\\u0436\\u043D\\u0435 \\u043F\\u043E\\u0448\\u043A\\u043E\\u0434\\u0436\\u0435\\u043D\\u043D\\u044F \\u2014 \\u0440\\u0456\\u0437\\u043D\\u0456. \\u0422\\u043E\\u043C\\u0443 \\u0441\\u043F\\u0435\\u0440\\u0448\\u0443 \\u0443\\u0432\\u0430\\u0436\\u043D\\u043E \\u0440\\u043E\\u0437\\u0433\\u043B\\u044F\\u0434\\u0430\\u0454\\u043C\\u043E \\u0434\\u0435\\u0442\\u0430\\u043B\\u0456 \\u0442\\u0430 \\u0443\\u0437\\u0433\\u043E\\u0434\\u0436\\u0443\\u0454\\u043C\\u043E \\u043F\\u043E\\u0434\\u0430\\u043B\\u044C\\u0448\\u0456 \\u0434\\u0456\\u0457.\",\"advantages\":[{\"title\":\"\\u041F\\u0435\\u0440\\u0432\\u0438\\u043D\\u043D\\u0438\\u0439 \\u043E\\u0433\\u043B\\u044F\\u0434\",\"description\":\"\\u0417\\u043D\\u0430\\u0439\\u043E\\u043C\\u0438\\u043C\\u043E\\u0441\\u044F \\u0437 \\u0430\\u0432\\u0442\\u043E\\u043C\\u043E\\u0431\\u0456\\u043B\\u0435\\u043C \\u0442\\u0430 \\u043E\\u043F\\u0438\\u0441\\u043E\\u043C \\u043F\\u0440\\u043E\\u0431\\u043B\\u0435\\u043C\\u0438.\"},{\"title\":\"\\u0423\\u0437\\u0433\\u043E\\u0434\\u0436\\u0435\\u043D\\u043D\\u044F\",\"description\":\"\\u041E\\u0431\\u0433\\u043E\\u0432\\u043E\\u0440\\u044E\\u0454\\u043C\\u043E \\u0432\\u0430\\u0440\\u0442\\u0456\\u0441\\u0442\\u044C \\u0456 \\u0442\\u0435\\u0440\\u043C\\u0456\\u043D\\u0438 \\u043F\\u0456\\u0441\\u043B\\u044F \\u043E\\u0433\\u043B\\u044F\\u0434\\u0443.\"},{\"title\":\"\\u041F\\u0440\\u043E\\u0437\\u043E\\u0440\\u0438\\u0439 \\u043F\\u0440\\u043E\\u0446\\u0435\\u0441\",\"description\":\"\\u0406\\u043D\\u0444\\u043E\\u0440\\u043C\\u0430\\u0446\\u0456\\u044F \\u043F\\u0440\\u043E \\u0435\\u0442\\u0430\\u043F\\u0438 \\u0440\\u0435\\u043C\\u043E\\u043D\\u0442\\u0443 \\u2014 \\u0443 \\u0432\\u0430\\u0448\\u043E\\u043C\\u0443 \\u043A\\u0430\\u0431\\u0456\\u043D\\u0435\\u0442\\u0456.\"}],\"photo\":{\"positionX\":50,\"positionY\":50}}", 1 },
                    { "Brand", null, null, null, "{\"nameWords\":[\"AutoBody\",\"Service\"],\"tagline\":\"\\u0421\\u0415\\u0420\\u0412\\u0406\\u0421 \\u041A\\u0423\\u0417\\u041E\\u0412\\u041D\\u041E\\u0413\\u041E \\u0420\\u0415\\u041C\\u041E\\u041D\\u0422\\u0423\",\"style\":\"darkGreen\",\"favicon\":\"car\"}", 1 },
                    { "Contacts", null, null, null, "{\"photo\":{\"positionX\":50,\"positionY\":50}}", 1 },
                    { "Footer", null, null, null, "{\"description\":\"\\u041A\\u0443\\u0437\\u043E\\u0432\\u043D\\u0438\\u0439 \\u0440\\u0435\\u043C\\u043E\\u043D\\u0442. \\u0423\\u0432\\u0430\\u0433\\u0430 \\u0434\\u043E \\u043A\\u043E\\u0436\\u043D\\u043E\\u0457 \\u0434\\u0435\\u0442\\u0430\\u043B\\u0456.\"}", 1 },
                    { "Hero", null, null, null, "{\"eyebrow\":\"\\u041A\\u0423\\u0417\\u041E\\u0412\\u041D\\u0418\\u0419 \\u0420\\u0415\\u041C\\u041E\\u041D\\u0422\",\"title\":\"\\u0423\\u0432\\u0430\\u0433\\u0430 \\u0434\\u043E \\u0434\\u0435\\u0442\\u0430\\u043B\\u0435\\u0439.\",\"highlight\":\"\\u0422\\u0443\\u0440\\u0431\\u043E\\u0442\\u0430 \\u043F\\u0440\\u043E \\u0430\\u0432\\u0442\\u043E.\",\"description\":\"\\u0412\\u0456\\u0434 \\u043F\\u0435\\u0440\\u0448\\u043E\\u0433\\u043E \\u043E\\u0433\\u043B\\u044F\\u0434\\u0443 \\u0434\\u043E \\u043F\\u043E\\u0432\\u0435\\u0440\\u043D\\u0435\\u043D\\u043D\\u044F \\u0430\\u0432\\u0442\\u043E\\u043C\\u043E\\u0431\\u0456\\u043B\\u044F \\u2014 \\u0437\\u0440\\u043E\\u0437\\u0443\\u043C\\u0456\\u043B\\u0438\\u0439 \\u043F\\u0440\\u043E\\u0446\\u0435\\u0441 \\u0456 \\u0432\\u0441\\u044F \\u0456\\u043D\\u0444\\u043E\\u0440\\u043C\\u0430\\u0446\\u0456\\u044F \\u043F\\u0440\\u043E \\u0440\\u0435\\u043C\\u043E\\u043D\\u0442 \\u0432 \\u043E\\u0434\\u043D\\u043E\\u043C\\u0443 \\u043C\\u0456\\u0441\\u0446\\u0456.\",\"photo\":{\"positionX\":50,\"positionY\":50}}", 1 }
                });

            migrationBuilder.CreateIndex(
                name: "IX_LandingSections_MediaId",
                table: "LandingSections",
                column: "MediaId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LandingSections");
        }
    }
}
