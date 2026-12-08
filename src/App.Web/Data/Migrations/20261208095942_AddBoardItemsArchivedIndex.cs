using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace App.Web.Data.Migrations;

/// <inheritdoc />
public partial class AddBoardItemsArchivedIndex : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_BoardItems_UserId_DeletedAtUtc",
            table: "BoardItems");

        migrationBuilder.CreateIndex(
            name: "IX_BoardItems_UserId_DeletedAtUtc_IsArchived",
            table: "BoardItems",
            columns: new[] { "UserId", "DeletedAtUtc", "IsArchived" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_BoardItems_UserId_DeletedAtUtc_IsArchived",
            table: "BoardItems");

        migrationBuilder.CreateIndex(
            name: "IX_BoardItems_UserId_DeletedAtUtc",
            table: "BoardItems",
            columns: new[] { "UserId", "DeletedAtUtc" });
    }
}
