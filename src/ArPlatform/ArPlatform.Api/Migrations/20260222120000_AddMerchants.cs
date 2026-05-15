using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ArPlatform.Api.Migrations
{
    public partial class AddMerchants : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Merchants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Username = table.Column<string>(type: "text", nullable: false),
                    PasswordHash = table.Column<string>(type: "text", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Merchants", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Merchants_Username",
                table: "Merchants",
                column: "Username",
                unique: true);

            migrationBuilder.AddColumn<Guid>(
                name: "MerchantId",
                table: "Products",
                type: "uuid",
                nullable: true);

            // Backfill: assign existing products to a default merchant
            var defaultMerchantId = Guid.NewGuid();
            migrationBuilder.Sql($@"
                INSERT INTO ""Merchants"" (""Id"", ""Username"", ""PasswordHash"", ""IsActive"", ""CreatedAt"")
                VALUES ('{defaultMerchantId}', 'default', 'v1$100000$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=', TRUE, NOW());

                UPDATE ""Products"" SET ""MerchantId"" = '{defaultMerchantId}' WHERE ""MerchantId"" IS NULL;
            ");

            migrationBuilder.AlterColumn<Guid>(
                name: "MerchantId",
                table: "Products",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Products_MerchantId",
                table: "Products",
                column: "MerchantId");

            migrationBuilder.AddForeignKey(
                name: "FK_Products_Merchants_MerchantId",
                table: "Products",
                column: "MerchantId",
                principalTable: "Merchants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Products_Merchants_MerchantId",
                table: "Products");

            migrationBuilder.DropIndex(
                name: "IX_Products_MerchantId",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "MerchantId",
                table: "Products");

            migrationBuilder.DropTable(
                name: "Merchants");
        }
    }
}
