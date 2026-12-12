using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace SocialAssistant.Contracts;

/// <summary>
/// Тонкая обёртка над RabbitMQ.Client: JSON-сообщения через default exchange,
/// чтобы их понимало расширение (STOMP /queue/*). MassTransit не используем:
/// его конверт и топология несовместимы с простыми STOMP-сообщениями.
/// </summary>
public sealed class RabbitBus(IOptions<RabbitOptions> options, ILogger<RabbitBus> logger) : IAsyncDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private IConnection? _connection;
    private IChannel? _publishChannel;

    private async Task<IConnection> ConnectionAsync(CancellationToken ct)
    {
        if (_connection is { IsOpen: true }) return _connection;
        await _lock.WaitAsync(ct);
        try
        {
            if (_connection is { IsOpen: true }) return _connection;
            var o = options.Value;
            var factory = new ConnectionFactory
            {
                HostName = o.Host, Port = o.Port, UserName = o.User, Password = o.Password,
                AutomaticRecoveryEnabled = true,
            };
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    _connection = await factory.CreateConnectionAsync("social-assistant", ct);
                    break;
                }
                catch (Exception e) when (attempt < 30 && !ct.IsCancellationRequested)
                {
                    logger.LogWarning("RabbitMQ not reachable ({Message}), retry {Attempt}", e.Message, attempt);
                    await Task.Delay(TimeSpan.FromSeconds(2), ct);
                }
            }
            await using var ch = await _connection.CreateChannelAsync(cancellationToken: ct);
            foreach (var q in Queues.All)
                await ch.QueueDeclareAsync(q, durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);
            return _connection;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task PublishAsync<T>(string queue, T message, CancellationToken ct = default)
    {
        var conn = await ConnectionAsync(ct);
        await _lock.WaitAsync(ct);
        try
        {
            _publishChannel ??= await conn.CreateChannelAsync(cancellationToken: ct);
            var body = JsonSerializer.SerializeToUtf8Bytes(message, Json.Options);
            var props = new BasicProperties { ContentType = "application/json", DeliveryMode = DeliveryModes.Persistent };
            await _publishChannel.BasicPublishAsync("", queue, mandatory: false, props, body, ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Подписка: ack после успешной обработки, при исключении — ack + лог (без бесконечных повторов).</summary>
    public async Task SubscribeAsync<T>(string queue, Func<T, CancellationToken, Task> handler, CancellationToken ct)
    {
        var conn = await ConnectionAsync(ct);
        var ch = await conn.CreateChannelAsync(cancellationToken: ct);
        await ch.BasicQosAsync(0, 1, false, ct);
        var consumer = new AsyncEventingBasicConsumer(ch);
        consumer.ReceivedAsync += async (_, ea) =>
        {
            try
            {
                var msg = JsonSerializer.Deserialize<T>(ea.Body.Span, Json.Options);
                if (msg is not null) await handler(msg, ct);
            }
            catch (Exception e)
            {
                logger.LogError(e, "Failed to handle message from {Queue}: {Body}", queue, Encoding.UTF8.GetString(ea.Body.Span));
            }
            await ch.BasicAckAsync(ea.DeliveryTag, false, ct);
        };
        await ch.BasicConsumeAsync(queue, autoAck: false, consumer, ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_publishChannel is not null) await _publishChannel.DisposeAsync();
        if (_connection is not null) await _connection.DisposeAsync();
    }
}
