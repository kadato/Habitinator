using App.Shared.RCL.Models;

namespace App.Shared.Tests;

public sealed class BoardTagUtilBulkTests
{
    [Fact]
    public void Add_Appends_New_Tags_In_Order()
    {
        Assert.Equal("home,work,health", BoardTagUtil.Add("home", ["work", "health"]));
    }

    [Fact]
    public void Add_Skips_Duplicates_Case_Insensitively()
    {
        Assert.Equal("Work,health", BoardTagUtil.Add("Work", ["work", "health", "HEALTH"]));
    }

    [Fact]
    public void Add_Skips_Blank_And_Comma_Tags()
    {
        Assert.Equal("work", BoardTagUtil.Add("work", ["  ", "a,b"]));
    }

    [Fact]
    public void Add_Returns_Null_When_Nothing_Is_Left()
    {
        Assert.Null(BoardTagUtil.Add(null, ["  "]));
        Assert.Null(BoardTagUtil.Add("", []));
    }

    [Fact]
    public void Add_Trims_The_New_Tag()
    {
        Assert.Equal("work,health", BoardTagUtil.Add("work", ["  health  "]));
    }

    [Fact]
    public void Remove_Drops_Whole_Tags_Case_Insensitively()
    {
        Assert.Equal("home,health", BoardTagUtil.Remove("home,work,health", ["WORK"]));
    }

    [Fact]
    public void Remove_Never_Drops_A_Partial_Match()
    {
        Assert.Equal("homework", BoardTagUtil.Remove("homework,home", ["home"]));
        Assert.Equal("homework", BoardTagUtil.Remove("homework", ["work"]));
    }

    [Fact]
    public void Remove_Returns_Null_When_Every_Tag_Is_Gone()
    {
        Assert.Null(BoardTagUtil.Remove("work", ["work", "work"]));
        Assert.Null(BoardTagUtil.Remove(null, ["work"]));
    }

    [Fact]
    public void Remove_Ignores_Blank_Removals()
    {
        Assert.Equal("work", BoardTagUtil.Remove("work", [" ", ""]));
    }
}
