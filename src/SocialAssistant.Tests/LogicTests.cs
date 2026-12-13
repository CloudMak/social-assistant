using SocialAssistant.Contracts;
using SocialAssistant.Workflow.Data;
using SocialAssistant.Workflow.Services;
using SocialAssistant.Workflow.Workers;

namespace SocialAssistant.Tests;

public class LogicTests
{
    private static List<StoredMessage> Stored(params (bool me, string t)[] xs) =>
        xs.Select((x, i) => new StoredMessage { Seq = i + 1, FromMe = x.me, Text = x.t }).ToList();

    private static List<ChatMessageDto> Read(params (bool me, string t)[] xs) =>
        xs.Select(x => new ChatMessageDto(x.me, x.t)).ToList();

    [Fact]
    public void Empty_history_takes_everything()
    {
        Assert.Equal(0, ChatService.NewMessagesStart([], Read((false, "hi"))));
    }

    [Fact]
    public void Finds_new_tail_after_overlap()
    {
        var stored = Stored((false, "a"), (true, "b"), (false, "c"));
        var read = Read((true, "b"), (false, "c"), (false, "d"), (true, "e"));
        Assert.Equal(2, ChatService.NewMessagesStart(stored, read));
    }

    [Fact]
    public void Nothing_new_when_identical()
    {
        var stored = Stored((false, "a"), (true, "b"));
        Assert.Equal(2, ChatService.NewMessagesStart(stored, Read((false, "a"), (true, "b"))));
    }

    [Fact]
    public void Repeated_texts_use_window_of_three()
    {
        var stored = Stored((false, "ok"), (true, "x"), (false, "ok"));
        var read = Read((false, "ok"), (true, "x"), (false, "ok"), (true, "y"), (false, "ok"));
        Assert.Equal(3, ChatService.NewMessagesStart(stored, read));
    }

    [Theory]
    [InlineData("10s 10m", 10, 600)]
    [InlineData("30s", 30, 30)]
    [InlineData("1m-5m", 60, 300)]
    [InlineData("45", 45, 45)]
    [InlineData("5m 1m", 60, 300)]
    public void Interval_parses(string input, int min, int max)
    {
        Assert.Equal((min, max), BotCommandsConsumer.ParseInterval(input));
    }

    [Theory]
    [InlineData("5s")]
    [InlineData("11m")]
    [InlineData("abc")]
    [InlineData("")]
    public void Interval_rejects_out_of_range(string input)
    {
        Assert.Null(BotCommandsConsumer.ParseInterval(input));
    }

    [Theory]
    [InlineData("https://www.instagram.com/direct/t/103012344426886/", "103012344426886")]
    [InlineData("103012344426886", "103012344426886")]
    [InlineData("not a link!", null)]
    public void Thread_id_parses(string input, string? expected)
    {
        Assert.Equal(expected, TrackingService.ParseThreadId(input));
    }

    [Theory]
    [InlineData("Как прошли выходные?", true)]
    [InlineData("А ты? 🙂", true)]
    [InlineData("Хорошего дня!", false)]
    public void MyQuestionDetected(string text, bool expected) => Assert.Equal(expected, ChatService.IsQuestion(text));

    [Theory]
    [InlineData("", true)]
    [InlineData("http://1.2.3.4:8080", true)]
    [InlineData("http://user:p%40ss@proxy.example.com:3128", true)]
    [InlineData("socks5://127.0.0.1:1080", true)]
    [InlineData("socks5://u:p@127.0.0.1:1080", false)]
    [InlineData("http://proxy.example.com", false)]
    [InlineData("ftp://proxy:21", false)]
    [InlineData("proxy:8080", false)]
    public void ProxyValidated(string proxy, bool ok) => Assert.Equal(ok, SettingsStore.ValidateProxy(proxy) is null);
}
