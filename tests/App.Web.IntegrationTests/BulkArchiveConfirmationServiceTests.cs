using App.Shared.RCL.Services;
using App.Web.Services;

using FluentAssertions;

using Microsoft.AspNetCore.DataProtection;

using NSubstitute;

namespace App.Web.IntegrationTests;

public sealed class BulkArchiveConfirmationServiceTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_token_round_trips_the_item_ids_for_the_same_user()
    {
        var service = CreateService();
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };

        var token = service.CreateToken(UserId, ids);

        service.TryResolve(token, UserId, out var resolved).Should().BeTrue();
        resolved.Should().BeEquivalentTo(ids);
    }

    [Fact]
    public void A_token_is_bound_to_one_user()
    {
        var service = CreateService();

        var token = service.CreateToken(UserId, [Guid.NewGuid()]);

        service.TryResolve(token, Guid.NewGuid(), out _).Should().BeFalse();
    }

    [Fact]
    public void A_token_expires()
    {
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);
        var service = new BulkArchiveConfirmationService(new EphemeralDataProtectionProvider(), clock);
        var token = service.CreateToken(UserId, [Guid.NewGuid()]);

        clock.UtcNow.Returns(Now.Add(BulkArchiveConfirmationService.Lifetime));

        service.TryResolve(token, UserId, out _).Should().BeTrue("the token is valid through its last second");

        clock.UtcNow.Returns(Now.Add(BulkArchiveConfirmationService.Lifetime).AddSeconds(1));

        service.TryResolve(token, UserId, out _).Should().BeFalse();
    }

    [Fact]
    public void A_tampered_or_empty_token_is_rejected()
    {
        var service = CreateService();
        var token = service.CreateToken(UserId, [Guid.NewGuid()]);

        service.TryResolve(token + "x", UserId, out _).Should().BeFalse();
        service.TryResolve(string.Empty, UserId, out _).Should().BeFalse();
        service.TryResolve(null, UserId, out _).Should().BeFalse();
    }

    [Fact]
    public void Empty_and_duplicate_ids_are_dropped_and_the_cap_holds()
    {
        var service = CreateService();
        var first = Guid.NewGuid();
        var many = Enumerable.Range(0, BulkArchiveConfirmationService.MaxItemIds + 10)
            .Select(_ => Guid.NewGuid())
            .ToList();

        var token = service.CreateToken(UserId, [first, first, Guid.Empty, .. many]);

        service.TryResolve(token, UserId, out var resolved).Should().BeTrue();
        resolved.Should().HaveCount(BulkArchiveConfirmationService.MaxItemIds);
        resolved.Should().Contain(first);
    }

    private static BulkArchiveConfirmationService CreateService()
    {
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);
        return new BulkArchiveConfirmationService(new EphemeralDataProtectionProvider(), clock);
    }
}
