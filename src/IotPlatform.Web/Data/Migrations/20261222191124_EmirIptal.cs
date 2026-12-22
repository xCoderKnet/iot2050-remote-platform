using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IotPlatform.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class EmirIptal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "CancelRequested",
                table: "WorkOrders",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CancelRequested",
                table: "WorkOrders");
        }
    }
}
