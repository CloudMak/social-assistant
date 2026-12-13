using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using SocialAssistant.Contracts;
using SocialAssistant.Workflow.Hubs;

namespace SocialAssistant.Workflow.Services;

/// <summary>
/// Запрос-ответ с расширением поверх SignalR: команда → "Command", ответ — событие result с тем же correlationId.
/// Активно одно соединение (последнее подключившееся). Команды выполняются по одной: расширение работает в одной вкладке.
/// </summary>
public sealed class ExtensionClient(IHubContext<ExtensionHub> hub, ILogger<ExtensionClient> logger)
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(2);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<ExtEvent>> _pending = new();
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private string? _connectionId;

    public bool IsConnected => Volatile.Read(ref _connectionId) is not null;

    public void Attach(string connectionId) => Volatile.Write(ref _connectionId, connectionId);

    public void Detach(string connectionId)
    {
        if (Interlocked.CompareExchange(ref _connectionId, null, connectionId) != connectionId) return;
        foreach (var tcs in _pending.Values)
            tcs.TrySetException(new ExtensionException("extension disconnected"));
    }

    public bool IsCurrent(string connectionId) => Volatile.Read(ref _connectionId) == connectionId;

    public async Task<T> SendAsync<T>(string type, object? payload, CancellationToken ct, TimeSpan? timeout = null)
    {
        var result = await SendRawAsync(type, payload, ct, timeout);
        if (result.Payload is not { } p) throw new ExtensionException($"{type}: empty payload");
        return p.Deserialize<T>(Json.Options) ?? throw new ExtensionException($"{type}: bad payload");
    }

    public async Task<ExtEvent> SendRawAsync(string type, object? payload, CancellationToken ct, TimeSpan? timeout = null)
    {
        var wait = timeout ?? DefaultTimeout;
        await _oneAtATime.WaitAsync(ct);
        var id = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<ExtEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            var conn = Volatile.Read(ref _connectionId) ?? throw new ExtensionException("Chrome extension is not connected");
            await hub.Clients.Client(conn).SendAsync(ExtensionHub.CommandMethod, new ExtCommand(type, id, payload), ct);
            var result = await tcs.Task.WaitAsync(wait, ct);
            if (result.Ok != true) throw new ExtensionException($"{type}: {result.Error}");
            return result;
        }
        catch (TimeoutException)
        {
            throw new ExtensionException($"{type}: extension did not answer in {wait.TotalSeconds}s");
        }
        finally
        {
            _pending.TryRemove(id, out _);
            _oneAtATime.Release();
        }
    }

    /// <summary>Отправка без ожидания ответа (set_tracked). Если расширение не подключено — пропускаем: оно получит список при подключении.</summary>
    public async Task FireAsync(string type, object? payload, CancellationToken ct)
    {
        if (Volatile.Read(ref _connectionId) is not { } conn) return;
        await hub.Clients.Client(conn).SendAsync(ExtensionHub.CommandMethod, new ExtCommand(type, Guid.NewGuid().ToString("N"), payload), ct);
    }

    public void Complete(ExtEvent e)
    {
        if (e.CorrelationId is { } id && _pending.TryGetValue(id, out var tcs)) tcs.TrySetResult(e);
        else logger.LogDebug("Result for unknown correlationId {Id}", e.CorrelationId);
    }
}

public sealed class ExtensionException(string message) : Exception(message);
