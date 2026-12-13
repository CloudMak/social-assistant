namespace SocialAssistant.Workflow.Services;

/// <summary>
/// Проход по чатам: из цикла (WorkflowLoop) и по кнопкам Execute / «Проанализировать» в веб-интерфейсе.
/// Работа с браузером идёт строго по одной: ручной запуск ждёт, пока закончится текущий цикл, и наоборот.
/// </summary>
public sealed class WorkflowRunner(IServiceScopeFactory scopes, Notifier notifier, ILogger<WorkflowRunner> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _lastError;

    public bool IsBusy => _gate.CurrentCount == 0;

    /// <summary>Выполнить работу эксклюзивно, в своей области DI.</summary>
    public async Task<T> ExclusiveAsync<T>(Func<IServiceProvider, Task<T>> work, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            return await work(scope.ServiceProvider);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Пройти по всем отслеживаемым чатам (chatId = null) или по одному. Между чатами — пауза из настроек.
    /// notifyErrors: ошибки в Telegram (цикл); из веб-интерфейса они приходят в ответе.
    /// </summary>
    public Task<List<ChatRunResult>> RunAsync(int? chatId, RunMode mode, bool notifyErrors, CancellationToken ct) =>
        ExclusiveAsync(async sp =>
        {
            var tracking = sp.GetRequiredService<TrackingService>();
            var chatService = sp.GetRequiredService<ChatService>();
            var delay = await sp.GetRequiredService<SettingsStore>().GetChatDelayAsync(ct);
            var chats = (await tracking.ActiveAsync(ct)).Where(c => chatId is null || c.Id == chatId).ToList();
            var results = new List<ChatRunResult>();
            for (var i = 0; i < chats.Count; i++)
            {
                var chat = chats[i];
                if (i > 0 && delay > 0) await Task.Delay(TimeSpan.FromSeconds(delay), ct);
                try
                {
                    results.Add(await chatService.ProcessAsync(chat, ct, mode));
                    _lastError = null;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    logger.LogError(e, "Chat {Thread} failed", chat.ThreadId);
                    results.Add(new ChatRunResult(chat.Id, chat.Title, "error", Reason: e.Message));
                    // Не засыпаем Telegram одинаковыми ошибками каждый цикл.
                    if (notifyErrors && _lastError != e.Message)
                    {
                        _lastError = e.Message;
                        await notifier.SendAsync($"⚠️ Ошибка в чате {Notifier.ChatLink(chat.ThreadId, chat.Title)}: {Notifier.Esc(e.Message)}", ct);
                    }
                    if (e is ExtensionException) break; // браузер недоступен — остальные чаты тоже не пройдут
                }
            }
            return results;
        }, ct);
}
