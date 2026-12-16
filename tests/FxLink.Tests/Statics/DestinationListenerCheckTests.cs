using FxLink.Statics;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace FxLink.Tests.Statics;

public class DestinationListenerCheckTests
{
    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception,
            Func<TState, Exception, string> formatter) => Entries.Add((logLevel, formatter(state, exception)));
    }

    private static string Key() => $"key-{Guid.NewGuid():N}";

    [Fact]
    public async Task Warns_when_nothing_listens()
    {
        var logger = new CapturingLogger();

        await DestinationListenerCheck.WarnWhenUnlistenedAsync(logger, "T", Key(), "queue-x", () => Task.FromResult(false));

        var entry = logger.Entries.ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Warning);
        entry.Message.ShouldContain("queue-x");
    }

    [Fact]
    public async Task Stays_quiet_when_something_listens()
    {
        var logger = new CapturingLogger();

        await DestinationListenerCheck.WarnWhenUnlistenedAsync(logger, "T", Key(), "queue-x", () => Task.FromResult(true));

        logger.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task Asks_the_broker_and_warns_only_once_per_destination()
    {
        var logger = new CapturingLogger();
        var key = Key();
        var asked = 0;

        for (var i = 0; i < 3; i++)
            await DestinationListenerCheck.WarnWhenUnlistenedAsync(logger, "T", key, "queue-x", () =>
            {
                asked++;
                return Task.FromResult(false);
            });

        asked.ShouldBe(1);
        logger.Entries.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_broker_that_cannot_answer_does_not_fail_the_publish_and_is_asked_again_next_time()
    {
        var logger = new CapturingLogger();
        var key = Key();

        await DestinationListenerCheck.WarnWhenUnlistenedAsync(logger, "T", key, "queue-x",
            () => throw new InvalidOperationException("boom"));
        logger.Entries.ShouldAllBe(e => e.Level < LogLevel.Warning);

        await DestinationListenerCheck.WarnWhenUnlistenedAsync(logger, "T", key, "queue-x", () => Task.FromResult(false));
        logger.Entries.Count(e => e.Level == LogLevel.Warning).ShouldBe(1);
    }

    [Fact]
    public async Task Without_a_logger_nothing_is_asked()
    {
        var asked = false;

        await DestinationListenerCheck.WarnWhenUnlistenedAsync(null, "T", Key(), "queue-x", () =>
        {
            asked = true;
            return Task.FromResult(true);
        });

        asked.ShouldBeFalse();
    }
}
