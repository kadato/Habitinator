using App.Shared.RCL.Services;

using FluentAssertions;

namespace App.Shared.RCL.Tests;

public sealed class AppRoutesTests
{
    [Theory]
    [InlineData("/auth/login")]
    [InlineData("/auth/register")]
    [InlineData("/auth/forgot-password")]
    [InlineData("/auth/reset-password")]
    [InlineData("/login")]
    [InlineData("/register")]
    [InlineData("/AUTH/LOGIN")]
    [InlineData("/auth/login/")]
    public void IsAuth_matches_every_auth_page(string path)
    {
        AppRoutes.IsAuth(path).Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    [InlineData("/board")]
    [InlineData("/upcoming/2026-12-01")]
    [InlineData("/settings")]
    [InlineData("/auth")]
    public void IsAuth_rejects_other_pages(string path)
    {
        AppRoutes.IsAuth(path).Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/")]
    [InlineData("///")]
    public void IsHome_matches_the_board_root(string? path)
    {
        AppRoutes.IsHome(path).Should().BeTrue();
    }

    [Theory]
    [InlineData("/board")]
    [InlineData("/auth/login")]
    [InlineData("/settings/")]
    public void IsHome_rejects_other_pages(string path)
    {
        AppRoutes.IsHome(path).Should().BeFalse();
    }
}
