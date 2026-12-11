using FxLink.Aws.Sqs.Extensions;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Registries;

public class SqsNamingTests
{
    public sealed class Plain;

    public sealed class Wrapper<T>;

    public sealed class AVeryLongConsumerTypeNameThatGoesWellPastTheEightyCharactersSqsAllowsForAQueue;

    [Fact]
    public void A_name_that_fits_is_only_re_punctuated() =>
        SqsNamingExtensions.SanitizeQueue("My.Orders.Plain").ShouldBe("my-orders-plain");

    [Fact]
    public void A_generic_type_gets_a_legal_name_that_tells_its_arguments_apart()
    {
        var first = typeof(Wrapper<Plain>).GetTopicName();

        first.ShouldNotContain("`");
        first.ShouldNotContain("+");
        first.ShouldNotBe(typeof(Wrapper<int>).GetTopicName());
    }

    [Fact]
    public void A_long_queue_name_leaves_room_for_its_dead_letter_queue_and_stays_unique()
    {
        var name = typeof(AVeryLongConsumerTypeNameThatGoesWellPastTheEightyCharactersSqsAllowsForAQueue).GetQueueName();

        name.DeadLetterQueueName().Length.ShouldBeLessThanOrEqualTo(80);
        SqsNamingExtensions.SanitizeQueue($"{name}-1").ShouldNotBe(SqsNamingExtensions.SanitizeQueue($"{name}-2"));
    }
}
