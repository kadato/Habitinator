using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;

using FluentAssertions;

namespace App.Shared.RCL.Tests;

public sealed class InitialBoardLoadGateExtensionsTests
{
    [Fact]
    public async Task WaitForCompletionAsync_ReturnsImmediately_WhenBoardLoadAlreadyCompleted()
    {
        var gate = new BoardInitialLoadSignal();
        gate.MarkComplete();

        var wait = gate.WaitForCompletionAsync(TimeSpan.FromSeconds(1));

        wait.IsCompleted.Should().BeTrue();
        await wait;
    }

    [Fact]
    public async Task WaitForCompletionAsync_Returns_WhenTheBoardMarksComplete()
    {
        var gate = new BoardInitialLoadSignal();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var wait = Task.Run(async () =>
        {
            started.SetResult();
            await gate.WaitForCompletionAsync(TimeSpan.FromSeconds(5));
        });

        await started.Task;
        gate.MarkComplete();

        await wait.WaitAsync(TimeSpan.FromSeconds(2));
        gate.IsComplete.Should().BeTrue();
    }

    [Fact]
    public async Task WaitForCompletionAsync_ReturnsAfterTimeout_WhenBoardNeverMounts()
    {
        var gate = new BoardInitialLoadSignal();

        var wait = gate.WaitForCompletionAsync(TimeSpan.FromMilliseconds(50));

        await wait.WaitAsync(TimeSpan.FromSeconds(2));
        gate.IsComplete.Should().BeFalse();
    }
}
