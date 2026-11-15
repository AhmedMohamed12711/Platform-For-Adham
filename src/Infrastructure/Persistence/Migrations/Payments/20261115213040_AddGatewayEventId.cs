using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Persistence.Migrations.Payments
{
    /// <inheritdoc />
    public partial class AddGatewayEventId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "GatewayEventId",
                table: "Payments",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Payments_GatewayEventId",
                table: "Payments",
                column: "GatewayEventId",
                unique: true,
                filter: "[GatewayEventId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Payments_GatewayEventId",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "GatewayEventId",
                table: "Payments");
        }
    }
}
