using App.Web.Auth;
using App.Web.DependencyInjection;

using FluentAssertions;

using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

using NSubstitute;

namespace App.Web.IntegrationTests;

public class JwtOptionsValidationTests
{
    [Fact]
    public void AddWebOptions_InDevelopment_AllowsDefaultKey()
    {
        var options = BuildJwtOptions("replace-with-long-random-key-change-in-production", Environments.Development);
        var act = () => { _ = options.Value; };
        act.Should().NotThrow();
    }

    [Theory]
    [InlineData("replace-with-long-random-key-change-in-production")]
    [InlineData("replace-this-with-a-long-random-64-char-minimum-key")]
    [InlineData("some-other-replace-key-that-is-too-long-but-has-replace-in-it")]
    public void AddWebOptions_InProduction_ThrowsOptionsValidationException_ForDefaultOrReplaceKeys(string invalidKey)
    {
        var options = BuildJwtOptions(invalidKey, Environments.Production);
        var act = () => { _ = options.Value; };
        act.Should().Throw<OptionsValidationException>()
            .WithMessage("*JWT SigningKey must be changed in non-development environments.*");
    }

    [Fact]
    public void AddWebOptions_InProduction_AllowsValidSecureKey()
    {
        var options = BuildJwtOptions(
            "super-secret-secure-signing-key-that-is-at-least-32-chars-long-012",
            Environments.Production);
        var act = () => { _ = options.Value; };
        act.Should().NotThrow();
    }

    [Fact]
    public void AddWebOptions_KeyTooShort_ThrowsOptionsValidationException()
    {
        var options = BuildJwtOptions("too-short", Environments.Development);
        var act = () => { _ = options.Value; };
        act.Should().Throw<OptionsValidationException>()
            .WithMessage("*JWT Signing Key must be at least 32 characters*");
    }

    private static IOptions<JwtOptions> BuildJwtOptions(string signingKey, string environmentName)
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = "Habitinator",
                ["Jwt:Audience"] = "HabitinatorClients",
                ["Jwt:SigningKey"] = signingKey,
                ["Jwt:ExpirationMinutes"] = "60"
            })
            .Build();

        services.AddSingleton<IConfiguration>(configuration);

        var environment = Substitute.For<IWebHostEnvironment>();
        environment.EnvironmentName.Returns(environmentName);

        services.AddWebOptions(configuration, environment);
        var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<JwtOptions>>();
    }
}
