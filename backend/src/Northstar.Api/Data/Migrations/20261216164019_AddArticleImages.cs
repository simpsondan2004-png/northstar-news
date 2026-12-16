using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Northstar.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddArticleImages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "image_alt",
                table: "articles",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "image_credit",
                table: "articles",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "image_url",
                table: "articles",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "image_alt",
                table: "articles");

            migrationBuilder.DropColumn(
                name: "image_credit",
                table: "articles");

            migrationBuilder.DropColumn(
                name: "image_url",
                table: "articles");
        }
    }
}
