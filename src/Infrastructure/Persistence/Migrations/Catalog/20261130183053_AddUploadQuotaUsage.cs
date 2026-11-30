using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Persistence.Migrations.Catalog
{
    /// <inheritdoc />
    public partial class AddUploadQuotaUsage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "UploadQuotaUsages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DayUtc = table.Column<DateTime>(type: "date", nullable: false),
                    BytesUsed = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UploadQuotaUsages", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UploadQuotaUsages_UserId_DayUtc",
                table: "UploadQuotaUsages",
                columns: new[] { "UserId", "DayUtc" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UploadQuotaUsages");
        }
    }
}
