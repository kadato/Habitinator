using System;

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace App.Web.Data.Migrations;

/// <inheritdoc />
public partial class AddTodoRepeat : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "TodoLastCompletedOn",
            table: "BoardItems",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "TodoRepeat",
            table: "BoardItems",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<DateTime>(
            name: "TodoRepeatEndDate",
            table: "BoardItems",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "TodoRepeatInterval",
            table: "BoardItems",
            type: "integer",
            nullable: false,
            defaultValue: 1);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "TodoLastCompletedOn",
            table: "BoardItems");

        migrationBuilder.DropColumn(
            name: "TodoRepeat",
            table: "BoardItems");

        migrationBuilder.DropColumn(
            name: "TodoRepeatEndDate",
            table: "BoardItems");

        migrationBuilder.DropColumn(
            name: "TodoRepeatInterval",
            table: "BoardItems");
    }
}
