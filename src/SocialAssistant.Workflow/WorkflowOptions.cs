namespace SocialAssistant.Workflow;

public sealed class WorkflowOptions
{
    /// <summary>Период цикла: случайный между Min и Max, секунды. Меняется командой /interval (10 с – 10 мин).</summary>
    public int MinIntervalSeconds { get; set; } = 300;
    public int MaxIntervalSeconds { get; set; } = 600;
    public const int IntervalFloorSeconds = 10;
    public const int IntervalCeilingSeconds = 600;
    /// <summary>Начальное значение dry-run; дальше переключается командой /dryrun и хранится в БД.</summary>
    public bool DryRun { get; set; } = true;
    /// <summary>Пауза между чатами в одном цикле, секунды (меняется в веб-интерфейсе).</summary>
    public int ChatDelaySeconds { get; set; } = 5;
    /// <summary>Сколько сообщений максимум читать при «Проанализировать контакт».</summary>
    public int AnalyzeMaxMessages { get; set; } = 1000;
    /// <summary>Сколько сообщений читать из чата за проход.</summary>
    public int ReadLimit { get; set; } = 30;
    /// <summary>Через сколько часов без ответа писать снова.</summary>
    public double FollowUpHours { get; set; } = 24;
    /// <summary>Максимум моих сообщений подряд без ответа (защита от спама).</summary>
    public int MaxConsecutiveOwn { get; set; } = 5;
    public int MaxMessagesPerDay { get; set; } = 50;
    public string TimeZone { get; set; } = "Asia/Ho_Chi_Minh";
    /// <summary>Тихие часы (локальное время), в них ничего не отправляется.</summary>
    public int QuietHoursStart { get; set; } = 23;
    public int QuietHoursEnd { get; set; } = 9;
    /// <summary>Город для вопросов «по событиям».</summary>
    public string City { get; set; } = "Хошимин";
    /// <summary>Пауза между сообщениями рассылки, секунды.</summary>
    public int BroadcastMinDelaySeconds { get; set; } = 60;
    public int BroadcastMaxDelaySeconds { get; set; } = 180;
}

public sealed class OpenAIOptions
{
    public string ApiKey { get; set; } = "";
    public string Model { get; set; } = "gpt-5.4-mini";
    /// <summary>Другой адрес API, совместимый с OpenAI (прокси, тестовая заглушка). Пусто — api.openai.com.</summary>
    public string Endpoint { get; set; } = "";
}
