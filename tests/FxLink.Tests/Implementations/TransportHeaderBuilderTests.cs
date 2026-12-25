using System.Text.Json;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Implementations;
using Shouldly;
using Xunit;

namespace FxLink.Tests.Implementations;

public class TransportHeaderBuilderTests
{
    private sealed record Payload(string Value);

    private static ConsumeContext<Payload> Context(HeaderBag headers = null, DateTime? sentTime = null,
        Guid? messageId = null, Guid? correlationId = null) =>
        new(new Payload("x"), headers ?? new HeaderBag(), correlationId ?? Guid.NewGuid(), null, sentTime,
            messageId: messageId ?? Guid.NewGuid());

    private static TransportHeaderBuilder Builder() => new();

    [Fact]
    public void The_standard_headers_carry_the_ids_and_the_sent_time()
    {
        var messageId = Guid.NewGuid();
        var correlationId = Guid.NewGuid();
        var sent = new DateTime(2026, 5, 17, 8, 30, 0, DateTimeKind.Utc);

        var headers = Builder().Build(Context(sentTime: sent, messageId: messageId, correlationId: correlationId));

        headers[MessagingConstants.Headers.MessageIdKey].ShouldBe(messageId.ToString("D"));
        headers[MessagingConstants.Headers.CorrelationIdKey].ShouldBe(correlationId.ToString("D"));
        headers[MessagingConstants.Headers.SentTimeKey].ShouldBe("2026-05-17T08:30:00.0000000Z");
    }

    [Fact]
    public void The_retry_count_and_delivery_kind_are_copied_when_the_message_has_them()
    {
        var bag = new HeaderBag();
        bag.Set(MessagingConstants.Headers.RetryCountKey, 2);
        bag.Set(MessagingConstants.Headers.DeliveryKindKey, MessagingConstants.DeliveryKinds.Retry);

        var headers = Builder().Build(Context(bag));

        headers[MessagingConstants.Headers.RetryCountKey].ShouldBe("2");
        headers[MessagingConstants.Headers.DeliveryKindKey].ShouldBe(MessagingConstants.DeliveryKinds.Retry);
        Builder().Build(Context()).ContainsKey(MessagingConstants.Headers.RetryCountKey).ShouldBeFalse();
    }

    [Fact]
    public void Every_header_the_message_carries_is_copied()
    {
        var bag = new HeaderBag();
        bag.Set("tenant", "acme");
        bag.Set("x-reply-to", "reply-queue");

        var headers = Builder().Build(Context(bag));

        headers["tenant"].ShouldBe("acme");
        headers["x-reply-to"].ShouldBe("reply-queue");
    }

    [Fact]
    public void A_header_cannot_replace_a_standard_one()
    {
        var bag = new HeaderBag();
        bag.Set(MessagingConstants.Headers.MessageIdKey, "forged");
        var messageId = Guid.NewGuid();

        var headers = Builder().Build(Context(bag, messageId: messageId));

        headers[MessagingConstants.Headers.MessageIdKey].ShouldBe(messageId.ToString("D"));
    }

    [Fact]
    public void Values_are_written_as_text_whatever_their_type_and_whether_or_not_they_came_through_json()
    {
        var bag = new HeaderBag();
        bag.Set("number", 42);
        bag.Set("flag", true);
        bag.Set("id", Guid.Parse("00000000-0000-0000-0000-000000000001"));
        bag.Set("when", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        bag.Set("fromjson", JsonDocument.Parse("\"from the body\"").RootElement);
        bag.Set("numberfromjson", JsonDocument.Parse("7").RootElement);

        var headers = Builder().Build(Context(bag));

        headers["number"].ShouldBe("42");
        headers["flag"].ShouldBe("true");
        headers["id"].ShouldBe("00000000-0000-0000-0000-000000000001");
        headers["when"].ShouldBe("2026-01-02T03:04:05.0000000Z");
        headers["fromjson"].ShouldBe("from the body");
        headers["numberfromjson"].ShouldBe("7");
    }

    [Fact]
    public void A_value_longer_than_a_broker_header_can_hold_is_cut()
    {
        var bag = new HeaderBag();
        bag.Set("note", new string('a', TransportHeaderBuilder.MaxValueLength + 100));

        Builder().Build(Context(bag))["note"].Length.ShouldBe(TransportHeaderBuilder.MaxValueLength);
    }

    [Fact]
    public void The_exception_travels_as_x_fault_and_only_on_a_dead_letter()
    {
        var bag = new HeaderBag();
        bag.Set(MessagingConstants.Headers.ExceptionTypeKey, "System.InvalidOperationException");
        bag.Set(MessagingConstants.Headers.ExceptionMessageKey, "boom");
        bag.Set(MessagingConstants.Headers.ExceptionStackTraceKey, "at A.B()");
        bag.Set(MessagingConstants.Headers.DeliveryKindKey, MessagingConstants.DeliveryKinds.Retry);

        var retry = Builder().Build(Context(bag));
        retry.Keys.ShouldNotContain(k => k.StartsWith("x-fault", StringComparison.Ordinal));
        retry.Keys.ShouldNotContain(k => k.StartsWith("x-exception", StringComparison.Ordinal));

        bag.Set(MessagingConstants.Headers.DeliveryKindKey, MessagingConstants.DeliveryKinds.DeadLetter);
        var deadLetter = Builder().Build(Context(bag));
        deadLetter[MessagingConstants.Headers.FaultTypeKey].ShouldBe("System.InvalidOperationException");
        deadLetter[MessagingConstants.Headers.FaultMessageKey].ShouldBe("boom");
        deadLetter[MessagingConstants.Headers.FaultStackTraceKey].ShouldBe("at A.B()");
        deadLetter.Keys.ShouldNotContain(k => k.StartsWith("x-exception", StringComparison.Ordinal));
    }

    [Fact]
    public void The_large_state_of_a_routing_slip_stays_in_the_body_but_its_tracking_number_does_not()
    {
        var bag = new HeaderBag();
        bag.Set(RoutingSlipHeaders.RemainingItineraryKey, "[...]");
        bag.Set(RoutingSlipHeaders.ActivityLogKey, "[...]");
        bag.Set($"{RoutingSlipHeaders.VariablePrefix}order", "42");
        bag.Set(RoutingSlipHeaders.TrackingNumberKey, "tracking-1");

        var headers = Builder().Build(Context(bag));

        headers.ContainsKey(RoutingSlipHeaders.RemainingItineraryKey).ShouldBeFalse();
        headers.ContainsKey(RoutingSlipHeaders.ActivityLogKey).ShouldBeFalse();
        headers.ContainsKey($"{RoutingSlipHeaders.VariablePrefix}order").ShouldBeFalse();
        headers[RoutingSlipHeaders.TrackingNumberKey].ShouldBe("tracking-1");
    }
}
