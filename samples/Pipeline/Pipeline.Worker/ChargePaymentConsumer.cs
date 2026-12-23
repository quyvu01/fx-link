using System.Collections.Concurrent;
using FxLink.Abstractions;
using FxLink.Contexts;
using FxLink.Registries;
using Pipeline.Contracts;

namespace Pipeline.Worker;

public sealed class ChargePaymentConsumer(ILogger<ChargePaymentConsumer> logger) : IConsumer<ChargePayment>
{
    private static readonly ConcurrentDictionary<Guid, int> Attempts = new();

    public Task ConsumeAsync(IConsumeContext<ChargePayment> context, CancellationToken token = default)
    {
        var payment = context.Message;
        var attempt = Attempts.AddOrUpdate(payment.PaymentId, 1, (_, n) => n + 1);
        logger.LogInformation("[Payments] Charging {Amount} (payment {PaymentId}, attempt {Attempt})", payment.Amount,
            payment.PaymentId, attempt);

        switch (payment.Behavior)
        {
            case "invalid":
                throw new InvalidDataException("The payment is malformed");
            case "broken":
                throw new InvalidOperationException("The payment gateway is down");
            case "flaky" when attempt <= 2:
                throw new InvalidOperationException("The payment gateway timed out");
        }

        logger.LogInformation("[Payments] Charged {Amount} (payment {PaymentId})", payment.Amount, payment.PaymentId);
        return Task.CompletedTask;
    }
}

// How this consumer is retried. A throwing consumer is retried with these waits; when they run out, or the exception is
// ignored, the message goes to the dead-letter queue (<queue>-deadletter in the RabbitMQ management UI).
public sealed class ChargePaymentConsumerDefinition : ConsumerDefinition<ChargePaymentConsumer>
{
    public override void Configure(IConsumerConfigurator<ChargePaymentConsumer> options) =>
        options.UseMessageRetry(retry =>
        {
            retry.Intervals(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2));
            retry.Ignore<InvalidDataException>(); // no point in trying again: dead-letter at once
        });
}
