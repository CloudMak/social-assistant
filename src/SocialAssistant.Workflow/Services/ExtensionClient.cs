using System.Collections.Concurrent;
using System.Text.Json;
using SocialAssistant.Contracts;

namespace SocialAssistant.Workflow.Services;

/// <summary>
/// Запрос-ответ поверх очередей: команда в ext.commands, ответ (type=result) из ext.events по correlationId.
/// Команды выполняются по одной: расширение работает в одной вкладке.
/// </summary>
public sealed class ExtensionClient(RabbitBus bus, ILogger<ExtensionClient> logger)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<ExtEvent>> _pending = new();
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    public async Task<T> SendAsync<T>(string type, object? payload, CancellationToken ct)
    {
        var result = await SendRawAsync(type, payload, ct);
        if (result.Payload is not { } p) throw new ExtensionException($"{type}: empty payload");
        return p.Deserialize<T>(Json.Options) ?? throw new ExtensionException($"{type}: bad payload");
    }

    public async Task<ExtEvent> SendRawAsync(string type, object? payload, CancellationToken ct)
    {
        await _oneAtATime.WaitAsync(ct);
        var id = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<ExtEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            await bus.PublishAsync(Queues.ExtCommands, new ExtCommand(type, id, payload), ct);
            var result = await tcs.Task.WaitAsync(Timeout, ct);
            if (result.Ok != true) throw new ExtensionException($"{type}: {result.Error}");
            return result;
        }
        catch (TimeoutException)
        {
            throw new ExtensionException($"{type}: extension did not answer in {Timeout.TotalSeconds}s (Chrome closed?)");
        }
        finally
        {
            _pending.TryRemove(id, out _);
            _oneAtATime.Release();
        }
    }

    /// <summary>Отправка без ожидания ответа (например, set_tracked).</summary>
    public Task FireAsync(string type, object? payload, CancellationToken ct) =>
        bus.PublishAsync(Queues.ExtCommands, new ExtCommand(type, Guid.NewGuid().ToString("N"), payload), ct);

    public void Complete(ExtEvent e)
    {
        if (e.CorrelationId is { } id && _pending.TryGetValue(id, out var tcs)) tcs.TrySetResult(e);
        else logger.LogDebug("Result for unknown correlationId {Id}", e.CorrelationId);
    }
}

public sealed class ExtensionException(string message) : Exception(message);
