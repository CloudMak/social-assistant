using Microsoft.EntityFrameworkCore;

namespace SocialAssistant.Workflow.Data;

public sealed class AppDb(DbContextOptions<AppDb> options) : DbContext(options)
{
    public DbSet<TrackedChat> Chats => Set<TrackedChat>();
    public DbSet<StoredMessage> Messages => Set<StoredMessage>();
    public DbSet<ContactFact> Facts => Set<ContactFact>();
    public DbSet<QuestionTemplate> Questions => Set<QuestionTemplate>();
    public DbSet<SentLog> SentLog => Set<SentLog>();
    public DbSet<Setting> Settings => Set<Setting>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<TrackedChat>().HasIndex(x => x.ThreadId).IsUnique();
        b.Entity<StoredMessage>().HasIndex(x => new { x.ChatId, x.Seq });
        b.Entity<ContactFact>().HasIndex(x => x.ChatId);
        b.Entity<SentLog>().HasIndex(x => x.SentAt);
        b.Entity<Setting>().HasKey(x => x.Key);
    }
}

/// <summary>Чат Instagram под наблюдением.</summary>
public sealed class TrackedChat
{
    public int Id { get; set; }
    public required string ThreadId { get; set; }
    public string Title { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastCheckedAt { get; set; }
    /// <summary>Когда ассистент последний раз написал (или сделал черновик в dry-run).</summary>
    /// <summary>Последнее действие ИИ. Для нового чата — давно, чтобы ИИ сразу мог написать.</summary>
    public DateTimeOffset LastActionAt { get; set; } = DateTimeOffset.UnixEpoch;
    /// <summary>Подпись последнего входящего сообщения, на которое уже отреагировали.</summary>
    public string? LastHandledSignature { get; set; }
}

/// <summary>Сообщение из переписки (как его видит расширение). Seq растёт по порядку.</summary>
public sealed class StoredMessage
{
    public long Id { get; set; }
    public int ChatId { get; set; }
    public long Seq { get; set; }
    public bool FromMe { get; set; }
    public required string Text { get; set; }
    /// <summary>Когда бот впервые увидел сообщение.</summary>
    public DateTimeOffset SeenAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>Время сообщения в Instagram (по разделителю с датой), если известно.</summary>
    public DateTimeOffset? SentAt { get; set; }
}

/// <summary>Факт о собеседнике, извлечённый ИИ из переписки.</summary>
public sealed class ContactFact
{
    public long Id { get; set; }
    public int ChatId { get; set; }
    public required string Fact { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Вопрос из заготовленного списка.</summary>
public sealed class QuestionTemplate
{
    public int Id { get; set; }
    public required string Text { get; set; }
}

/// <summary>Журнал отправок: для лимитов и чтобы не повторять вопросы из списка.</summary>
public sealed class SentLog
{
    public long Id { get; set; }
    public int ChatId { get; set; }
    public required string Kind { get; set; }
    public required string Text { get; set; }
    public int? QuestionTemplateId { get; set; }
    public bool DryRun { get; set; }
    /// <summary>Какая ветка схемы сработала и почему.</summary>
    public string? Branch { get; set; }
    public DateTimeOffset SentAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Setting
{
    public required string Key { get; set; }
    public required string Value { get; set; }
}
