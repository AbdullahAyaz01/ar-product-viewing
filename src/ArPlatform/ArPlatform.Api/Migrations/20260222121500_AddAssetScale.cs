using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ArPlatform.Api.Migrations
{
    public partial class AddAssetScale : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "Scale",
                table: "Assets",
                type: "numeric",
                nullable: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Scale",
                table: "Assets");
        }
    }
}
