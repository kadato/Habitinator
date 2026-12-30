using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace App.Web.Data.Migrations;

/// <inheritdoc />
public partial class AddCueMinimumAndDeadline : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Cue",
            table: "BoardItems",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "IsHardDeadline",
            table: "BoardItems",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "MinimumVersion",
            table: "BoardItems",
            type: "text",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Cue",
            table: "BoardItems");

        migrationBuilder.DropColumn(
            name: "IsHardDeadline",
            table: "BoardItems");

        migrationBuilder.DropColumn(
            name: "MinimumVersion",
            table: "BoardItems");
    }
}
