using FxLink.Abstractions;
using FxLink.Abstractions.StateMachine;
using FxLink.Extensions;
using FxLink.StateMachines;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.Tests.Implementations;

public class StateMachineResponseTests
{
    public sealed record Open(Guid Id, string Label);

    public sealed record Ask(Guid Id);

    public sealed record Answer(string Label, string State);

    public sealed class TicketInstance : IStateMachineInstance
    {
        public Guid CorrelationId { get; set; }
        public string State { get; set; }
        public string Label { get; set; }
    }

    public sealed class TicketStateMachine : StateMachine<TicketInstance>
    {
        public IState Opened { get; private set; }
        public IEvent<Open> OpenEvent { get; private set; }
        public IEvent<Ask> AskEvent { get; private set; }

        public TicketStateMachine()
        {
            Event(OpenEvent, cfg => cfg.CorrelationId(x => x.Message.Id));
            Event(AskEvent, cfg => cfg.CorrelationId(x => x.Message.Id));

            Initially(When(OpenEvent).Then(ctx => ctx.Instance.Label = ctx.Message.Label).TransitionTo(Opened));
            During(Opened, When(AskEvent)
                .Response(ctx => new Answer(ctx.Instance.Label, ctx.Instance.State)));
        }
    }

    [Fact]
    public async Task A_response_step_answers_the_requester_with_data_from_the_instance()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(cfg =>
        {
            cfg.UseInMemory();
            cfg.AddStateMachines(machines => machines.Of<TicketStateMachine>(setup => setup.InMemoryRepository()));
        });
        await using var provider = services.BuildServiceProvider();
        var id = Guid.NewGuid();
        await provider.GetRequiredService<IPublisher>().PublishAsync(new Open(id, "printer"));
        await Task.Delay(300); // the in-memory transport delivers in the background

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var response = await provider.GetRequiredService<IRequester<Ask>>()
            .RequestAsync<Answer>(new Ask(id), cts.Token);

        response.Message.ShouldBe(new Answer("printer", "Opened"));
    }
}
