namespace SocialAssistant.Workflow.Services;

/// <summary>Будит цикл раньше срока: после /interval, /resume, /track.</summary>
public sealed class LoopSignal
{
    private TaskCompletionSource _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Wake() => Interlocked.Exchange(ref _tcs, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

    public async Task WaitAsync(TimeSpan delay, CancellationToken ct)
    {
        var wake = Volatile.Read(ref _tcs).Task;
        await Task.WhenAny(Task.Delay(delay, ct), wake);
        ct.ThrowIfCancellationRequested();
    }
}
