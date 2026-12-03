using App.Shared.RCL.Services;

using FluentAssertions;

namespace App.Shared.RCL.Tests;

public sealed class InitialBoardLoadGateExtensionsTests
{
    [Fact]
    public async Task WaitForCompletionAsync_ReturnsImmediately_WhenBoardLoadAlreadyCompleted()
    {
        var gate = new InitialBoardLoadGate();
        gate.MarkComplete();

        var wait = gate.WaitForCompletionAsync(TimeSpan.FromSeconds(1));

        await wait;
        wait.IsCompletedSuccessfully.Should().BeTrue();
    }

    [Fact]
    public async Task WaitForCompletionAsync_Returns_WhenTheBoardMarksComplete()
    {
        var gate = new InitialBoardLoadGate();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var wait = Task.Run(async () =>
        {
            started.SetResult();
            await gate.WaitForCompletionAsync(TimeSpan.FromSeconds(5));
        });

        await started.Task;
        gate.MarkComplete();

        await wait.WaitAsync(TimeSpan.FromSeconds(2));
        wait.IsCompletedSuccessfully.Should().BeTrue();
    }

    [Fact]
    public async Task WaitForCompletionAsync_ReturnsAfterTimeout_WhenBoardNeverMounts()
    {
        var gate = new InitialBoardLoadGate();

        var wait = gate.WaitForCompletionAsync(TimeSpan.FromMilliseconds(50));

        await wait.WaitAsync(TimeSpan.FromSeconds(2));
        gate.IsComplete.Should().BeFalse();
    }
}
