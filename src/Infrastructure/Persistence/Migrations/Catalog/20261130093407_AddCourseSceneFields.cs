using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Persistence.Migrations.Catalog
{
    /// <inheritdoc />
    public partial class AddCourseSceneFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SceneFileName",
                table: "Courses",
                type: "nvarchar(260)",
                maxLength: 260,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SceneFileSizeBytes",
                table: "Courses",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SceneFileStorageKey",
                table: "Courses",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SceneImageUrl",
                table: "Courses",
                type: "nvarchar(2000)",
                maxLength: 2000,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SceneFileName",
                table: "Courses");

            migrationBuilder.DropColumn(
                name: "SceneFileSizeBytes",
                table: "Courses");

            migrationBuilder.DropColumn(
                name: "SceneFileStorageKey",
                table: "Courses");

            migrationBuilder.DropColumn(
                name: "SceneImageUrl",
                table: "Courses");
        }
    }
}
