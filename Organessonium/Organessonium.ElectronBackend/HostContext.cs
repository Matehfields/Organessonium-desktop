using System.Collections.Concurrent;

namespace Organessonium.ElectronBackend;

// Keep the shared controller's async UI continuations on a single thread, as in WPF.
internal sealed class HostContext : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();

    public override void Post(SendOrPostCallback callback, object? state)
    {
        try { _queue.TryAdd((callback, state)); }
        catch (InvalidOperationException) when (_queue.IsAddingCompleted) { }
    }

    internal int Run(Func<Task<int>> start)
    {
        SetSynchronizationContext(this);
        var task = start();
        _ = task.ContinueWith(_ => _queue.CompleteAdding(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        foreach (var (callback, state) in _queue.GetConsumingEnumerable()) callback(state);
        return task.GetAwaiter().GetResult();
    }

    internal async Task InvokeAsync(Func<Task> work)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async _ =>
        {
            try { await work(); completion.TrySetResult(); }
            catch (Exception error) { completion.TrySetException(error); }
        }, null);
        await completion.Task.ConfigureAwait(false);
    }
}
