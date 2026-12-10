using FxLink.Abstractions;
using FxLink.Contexts;
using FxLink.Extensions;
using FxLink.IntegrationTests.Support;
using FxLink.RabbitMq.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

// RabbitMQ stores the message type in a property limited to 255 bytes; a closed generic over a long type
// has an assembly-qualified name well past that.
public class RabbitMqLongTypeNameTests
{
    public sealed record AVeryLongMessageTypeNameThatKeepsGoingAndGoingToMakeTheAssemblyQualifiedNameOfAnyGenericOverItTooLongForAShortString(
        string Value);

    public sealed record Wrapper<T>(T Inner);

    public sealed record AnAnswerWithAnEquallyLongTypeNameSoTheReplyTypeCannotFitInAShortStringEitherWhenWrapped(
        string Value);

    // Replies arrive on the default exchange, so for them the Type property is the only way to find the
    // type: this is the path that has to resolve a shortened or hashed name.
    public sealed class AskConsumer : IConsumer<Wrapper<AVeryLongMessageTypeNameThatKeepsGoingAndGoingToMakeTheAssemblyQualifiedNameOfAnyGenericOverItTooLongForAShortString>>
    {
        public Task ConsumeAsync(IConsumeContext<Wrapper<AVeryLongMessageTypeNameThatKeepsGoingAndGoingToMakeTheAssemblyQualifiedNameOfAnyGenericOverItTooLongForAShortString>> context, CancellationToken token = default) =>
            context.ResponseAsync(
                new Wrapper<AnAnswerWithAnEquallyLongTypeNameSoTheReplyTypeCannotFitInAShortStringEitherWhenWrapped>(
                    new(context.Message.Inner.Value + "!")), token);
    }

    private static readonly TaskCompletionSource<string> Received = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public sealed class WrapperConsumer
        : IConsumer<Wrapper<AVeryLongMessageTypeNameThatKeepsGoingAndGoingToMakeTheAssemblyQualifiedNameOfAnyGenericOverItTooLongForAShortString>>
    {
        public Task ConsumeAsync(
            IConsumeContext<Wrapper<AVeryLongMessageTypeNameThatKeepsGoingAndGoingToMakeTheAssemblyQualifiedNameOfAnyGenericOverItTooLongForAShortString>> context,
            CancellationToken token = default)
        {
            Received.TrySetResult(context.Message.Inner.Value);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task A_message_with_a_very_long_type_name_is_published_and_consumed()
    {
        if (!await LocalBrokers.IsReachableAsync("localhost", 5672))
            return; // No local RabbitMQ container reachable — skipped, not failed.

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(o =>
        {
            o.AddConsumer<WrapperConsumer>();
            o.AddRabbitMq(c => c.Host("localhost", "/"));
        });
        await using var provider = services.BuildServiceProvider();
        var connector = provider.GetRequiredService<IMessageBrokerConnector>();

        using var cts = new CancellationTokenSource();
        var startTask = connector.StartAsync(cts.Token);
        try
        {
            await connector.WaitUntilReadyAsync(startTask);
            await using var scope = provider.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IPublisher>().PublishAsync(
                new Wrapper<AVeryLongMessageTypeNameThatKeepsGoingAndGoingToMakeTheAssemblyQualifiedNameOfAnyGenericOverItTooLongForAShortString>(
                    new("hello")));

            (await Received.Task.WaitAsync(TimeSpan.FromSeconds(10))).ShouldBe("hello");
        }
        finally
        {
            await cts.CancelAsync();
            await connector.StopAsync();
        }
    }

    [Fact]
    public async Task A_reply_with_a_very_long_type_name_finds_its_way_back_to_the_requester()
    {
        if (!await LocalBrokers.IsReachableAsync("localhost", 5672))
            return; // No local RabbitMQ container reachable — skipped, not failed.

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(o =>
        {
            o.AddConsumer<AskConsumer>();
            o.AddRabbitMq(c => c.Host("localhost", "/"));
        });
        await using var provider = services.BuildServiceProvider();
        var connector = provider.GetRequiredService<IMessageBrokerConnector>();

        using var cts = new CancellationTokenSource();
        var startTask = connector.StartAsync(cts.Token);
        try
        {
            await connector.WaitUntilReadyAsync(startTask);
            var requester = provider.GetRequiredService<IRequester<Wrapper<AVeryLongMessageTypeNameThatKeepsGoingAndGoingToMakeTheAssemblyQualifiedNameOfAnyGenericOverItTooLongForAShortString>>>();

            var response = await requester.RequestAsync<Wrapper<AnAnswerWithAnEquallyLongTypeNameSoTheReplyTypeCannotFitInAShortStringEitherWhenWrapped>>(
                new Wrapper<AVeryLongMessageTypeNameThatKeepsGoingAndGoingToMakeTheAssemblyQualifiedNameOfAnyGenericOverItTooLongForAShortString>(new("ping")),
                c => c.Timeout = TimeSpan.FromSeconds(10));

            response.Message.Inner.Value.ShouldBe("ping!");
        }
        finally
        {
            await cts.CancelAsync();
            await connector.StopAsync();
        }
    }
}
