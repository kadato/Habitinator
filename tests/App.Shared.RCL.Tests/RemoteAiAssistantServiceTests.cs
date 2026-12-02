using System.Net;
using System.Net.Http.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services.Remote;

using FluentAssertions;

using NSubstitute;

namespace App.Shared.RCL.Tests;

public sealed class RemoteAiAssistantServiceTests
{
    [Fact]
    public async Task ConfirmBulkArchive_posts_the_token_and_reads_the_result()
    {
        string? path = null;
        string? body = null;
        var handler = new StubHandler(async request =>
        {
            path = request.RequestUri?.AbsolutePath;
            body = request.Content is null ? null : await request.Content.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new AiBulkArchiveConfirmResponse
                {
                    Success = true,
                    ArchivedCount = 6,
                    Titles = ["One", "Two"]
                })
            };
        });

        var result = await CreateService(handler)
            .ConfirmBulkArchiveAsync(new AiBulkArchiveConfirmRequest { Token = "signed-token" });

        result.Success.Should().BeTrue();
        result.ArchivedCount.Should().Be(6);
        result.Titles.Should().BeEquivalentTo("One", "Two");
        path.Should().Be("/api/ai/bulk-archive/confirm");
        body.Should().Contain("signed-token");
    }

    [Fact]
    public async Task ConfirmBulkArchive_surfaces_a_failed_response()
    {
        var handler = new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("This confirmation expired.")
        }));

        var result = await CreateService(handler)
            .ConfirmBulkArchiveAsync(new AiBulkArchiveConfirmRequest { Token = "stale" });

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("expired");
    }

    private static RemoteAiAssistantService CreateService(StubHandler handler)
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>())
            .Returns(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") });
        return new RemoteAiAssistantService(factory);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => respond(request);
    }
}
