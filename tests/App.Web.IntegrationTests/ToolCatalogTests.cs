using App.Web.Mcp;
using App.Web.Services;
using App.Web.Tooling;

using FluentAssertions;

namespace App.Web.IntegrationTests;

/// <summary>
///     The assistant and the MCP server use one tool catalog. These checks fail when a tool is
///     added, removed, renamed, or given a different capability on only one surface.
/// </summary>
public class ToolCatalogTests
{
    [Fact]
    public void AiSchemaNames_MatchTheCatalog()
    {
        var names = AiToolNames();

        names.Should().BeEquivalentTo(BoardToolCatalog.AiNames);
        names.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void McpToolNames_MatchTheCatalog()
    {
        var names = McpServerCard.ListToolMetadata().Select(tool => tool.Name).ToList();

        names.Should().BeEquivalentTo(BoardToolCatalog.McpNames);
        names.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void McpMetadata_MatchesTheCatalogTitleAndCapabilities()
    {
        foreach (var tool in McpServerCard.ListToolMetadata())
        {
            var definition = BoardToolCatalog.FindMcp(tool.Name);
            definition.Should().NotBeNull($"{tool.Name} must be declared in the catalog");
            definition.Title.Should().Be(tool.Title, $"{tool.Name} title");
            definition.ReadOnly.Should().Be(tool.ReadOnly, $"{tool.Name} read-only flag");
            definition.Destructive.Should().Be(tool.Destructive, $"{tool.Name} destructive flag");
            definition.OpenWorld.Should().Be(tool.OpenWorld, $"{tool.Name} open-world flag");
            definition.Idempotent.Should().Be(tool.Idempotent, $"{tool.Name} idempotent flag");
        }
    }

    [Fact]
    public void CatalogEntries_AreUniqueAndHaveASurface()
    {
        BoardToolCatalog.All.Select(definition => definition.Operation).Should().OnlyHaveUniqueItems();
        BoardToolCatalog.All.Select(definition => definition.AiName).Where(name => name is not null)
            .Should().OnlyHaveUniqueItems();
        BoardToolCatalog.All.Select(definition => definition.McpName).Where(name => name is not null)
            .Should().OnlyHaveUniqueItems();
        BoardToolCatalog.All.Should().OnlyContain(
            definition => definition.AiName != null || definition.McpName != null);
    }

    [Fact]
    public void AiSurface_NeverExposesDestructiveTools()
    {
        foreach (var definition in BoardToolCatalog.All.Where(definition => definition.AiName is not null))
        {
            definition.Destructive.Should().BeFalse(
                $"{definition.AiName} is exposed to the assistant, whose copy promises it never deletes");
        }
    }

    [Fact]
    public void KnownMcpOnlyCapabilities_StayMcpOnly()
    {
        string[] mcpOnly =
        [
            BoardToolCatalog.Names.DeleteItem,
            BoardToolCatalog.Names.DeleteTag,
            BoardToolCatalog.Names.ImportData,
            BoardToolCatalog.Names.ReorderItem,
            BoardToolCatalog.Names.BatchToggleItems,
            BoardToolCatalog.Names.BulkArchive,
            BoardToolCatalog.Names.BulkUnarchive,
            BoardToolCatalog.Names.RenameTag,
        ];
        BoardToolCatalog.McpNames.Should().Contain(mcpOnly);
        BoardToolCatalog.AiNames.Should().NotContain(mcpOnly);
    }

    [Fact]
    public void AiOnlyConvenienceTools_AreDeclared()
    {
        string[] aiOnly =
        [
            BoardToolCatalog.Names.SetDueDate,
            BoardToolCatalog.Names.UpdateTags,
            BoardToolCatalog.Names.AppendNotes,
            BoardToolCatalog.Names.SetDailyWeekdays,
            BoardToolCatalog.Names.SetHabitWeekdays,
        ];

        BoardToolCatalog.AiNames.Should().Contain(aiOnly);
        BoardToolCatalog.McpNames.Should().NotContain(aiOnly);
    }

    [Fact]
    public void AiSchemas_DescribeEveryTool()
    {
        foreach (var function in AiFunctions())
        {
            function["description"]!.GetValue<string>().Should().NotBeNullOrWhiteSpace();
            function["parameters"].Should().NotBeNull();
            function["parameters"]!["type"]!.GetValue<string>().Should().Be("object");
        }
    }

    private static List<string> AiToolNames() =>
        [.. AiFunctions().Select(function => function["name"]!.GetValue<string>())];

    private static List<System.Text.Json.Nodes.JsonObject> AiFunctions() =>
        [.. AiAssistantService.GetToolsSchema()
            .Select(node => node!.AsObject()["function"]!.AsObject())];
}
