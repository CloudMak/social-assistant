using Microsoft.EntityFrameworkCore;
using SocialAssistant.Contracts;
using SocialAssistant.Workflow.Data;

namespace SocialAssistant.Workflow.Services;

/// <summary>Добавление/удаление чатов под наблюдение (из Telegram и кнопкой в расширении).</summary>
public sealed class TrackingService(AppDb db, ExtensionClient ext, LoopSignal signal)
{
    public async Task<TrackedChat> TrackAsync(string threadId, string title, CancellationToken ct)
    {
        var chat = await db.Chats.FirstOrDefaultAsync(c => c.ThreadId == threadId, ct);
        if (chat is null)
        {
            chat = new TrackedChat { ThreadId = threadId, Title = title };
            db.Chats.Add(chat);
        }
        else
        {
            chat.IsActive = true;
            if (!string.IsNullOrWhiteSpace(title)) chat.Title = title;
        }
        await db.SaveChangesAsync(ct);
        await PushToExtensionAsync(ct);
        signal.Wake();
        return chat;
    }

    public async Task<TrackedChat?> UntrackAsync(string threadId, CancellationToken ct)
    {
        var chat = await db.Chats.FirstOrDefaultAsync(c => c.ThreadId == threadId, ct);
        if (chat is null) return null;
        chat.IsActive = false;
        await db.SaveChangesAsync(ct);
        await PushToExtensionAsync(ct);
        return chat;
    }

    public Task<List<TrackedChat>> ActiveAsync(CancellationToken ct) =>
        db.Chats.Where(c => c.IsActive).OrderBy(c => c.Id).ToListAsync(ct);

    /// <summary>Отправляет расширению актуальный список, чтобы кнопки в списке чатов показывали верное состояние.</summary>
    public async Task PushToExtensionAsync(CancellationToken ct)
    {
        var ids = await db.Chats.Where(c => c.IsActive).Select(c => c.ThreadId).ToListAsync(ct);
        await ext.FireAsync(ExtCommandTypes.SetTracked, new SetTrackedArgs(ids), ct);
    }

    /// <summary>Принимает id треда или ссылку вида instagram.com/direct/t/&lt;id&gt;/.</summary>
    public static string? ParseThreadId(string input)
    {
        input = input.Trim();
        var m = System.Text.RegularExpressions.Regex.Match(input, @"/direct/t/([^/?#\s]+)");
        if (m.Success) return m.Groups[1].Value;
        return System.Text.RegularExpressions.Regex.IsMatch(input, @"^[\w-]+$") ? input : null;
    }
}
