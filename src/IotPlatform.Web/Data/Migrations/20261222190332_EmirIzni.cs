using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IotPlatform.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class EmirIzni : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "OrdersEnabled",
                table: "Machines",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OrdersEnabled",
                table: "Machines");
        }
    }
}
