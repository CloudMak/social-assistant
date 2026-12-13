namespace SocialAssistant.Workflow.Services;

/// <summary>
/// Будит цикл раньше срока. Wake — пройти чаты сейчас (/track, /resume, подключение браузера).
/// Reschedule — только пересчитать ожидание по новым настройкам, без внепланового прохода.
/// </summary>
public sealed class LoopSignal
{
    private TaskCompletionSource<bool> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Wake() => Signal(runNow: true);
    public void Reschedule() => Signal(runNow: false);

    private void Signal(bool runNow) =>
        Interlocked.Exchange(ref _tcs, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult(runNow);

    /// <summary>Ждёт до срока или сигнала. Возвращает true — проходить сейчас, false — только пересчитать ожидание.</summary>
    public async Task<bool> WaitAsync(TimeSpan delay, CancellationToken ct)
    {
        var signal = Volatile.Read(ref _tcs).Task;
        var timer = Task.Delay(delay, ct);
        var done = await Task.WhenAny(timer, signal);
        ct.ThrowIfCancellationRequested();
        return done == timer || signal.Result;
    }
}
