namespace App.Web.Services;

/// <summary>
///     Tracks whether this process has created any demo guest clones that need background expiry.
///     Keeps <see cref="DemoGuestCloneCleanupHostedService" /> asleep with zero database wakeups
///     when no demo clones are active.
/// </summary>
public sealed class DemoGuestCloneActivityTracker
{
    private readonly Lock _gate = new();
    private bool _hasActiveWork;
    private long _creationGeneration;
    private long _observedGeneration;
    private TaskCompletionSource _activitySignal = CreateSignal();

    public bool HasActiveWork
    {
        get
        {
            lock (_gate)
            {
                return _hasActiveWork;
            }
        }
    }

    public void MarkCloneCreated()
    {
        TaskCompletionSource toRelease;
        lock (_gate)
        {
            _hasActiveWork = true;
            _creationGeneration++;
            toRelease = _activitySignal;
        }

        toRelease.TrySetResult();
    }

    public Task WaitForActivityAsync(CancellationToken cancellationToken)
    {
        Task waitTask;
        lock (_gate)
        {
            if (_hasActiveWork)
            {
                return Task.CompletedTask;
            }

            waitTask = _activitySignal.Task;
        }

        return waitTask.WaitAsync(cancellationToken);
    }

    public void MarkIdleIfNoClonesRemaining(int remainingClones)
    {
        lock (_gate)
        {
            if (_creationGeneration != _observedGeneration)
            {
                // A clone was created after the caller counted remaining clones.
                // Keep the tracker active so the next cleanup pass sees it.
                _observedGeneration = _creationGeneration;
                return;
            }

            if (remainingClones > 0)
            {
                return;
            }

            _hasActiveWork = false;
            if (_activitySignal.Task.IsCompleted)
            {
                _activitySignal = CreateSignal();
            }
        }
    }

    private static TaskCompletionSource CreateSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
