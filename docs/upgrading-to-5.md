# Upgrading from 4.x to 5.x

The breaking changes are in [RELEASE_NOTES.md](../RELEASE_NOTES.md). This page covers what has to be done on the
broker, which the library does not do for you.

## RabbitMQ: remove the old bindings of the delay exchanges

In 4.x the delay exchange of a message (`{exchange}.delay`, type `x-delayed-message`) was bound to the **queues** of its
consumers. From 5.0.0 it is bound to the **exchange** of the message, and the consumers receive the message through
that exchange. FxLink declares the new binding the first time it publishes a delayed message, but it does not remove
the old ones. Until they are removed, a delayed message reaches a consumer twice: through the old binding and through
the new one.

Remove only the bindings whose **source** is a `.delay` exchange and whose **destination is a queue**. The binding
from the delay exchange to the exchange of the message is the new one: keep it.

1. List them. In the management UI open the exchange, or from a shell:

   ```sh
   rabbitmqadmin --vhost <vhost> list bindings source destination destination_type routing_key properties_key \
     | grep '\.delay'
   ```

   Rows whose `destination_type` is `queue` are the old bindings.

2. Delete each of them:

   ```sh
   rabbitmqadmin --vhost <vhost> delete binding source='<exchange>.delay' destination_type=queue \
     destination='<queue>' properties_key='<properties_key>'
   ```

Do this while no delayed message is being published, or accept that a delayed message published meanwhile arrives
twice. Messages that are waiting in the delay exchange are kept: only the bindings change.

If nothing waits in a delay exchange you may also delete the exchange itself, which removes its bindings. FxLink declares
it again, bound as 5.0.0 wants, on the next delayed publish. Whatever it held at that moment is lost.

## SQS: the redrive policy

Queues made by 4.x have a `RedrivePolicy` that points at their `{queue}-deadletter` queue, and it keeps working.
Queues made by 5.x have none: FxLink moves a message received more than `MaxReceiveCount` times to the dead-letter queue
itself, when a consumer receives it. To leave only the new mechanism on a queue of 4.x, remove its `RedrivePolicy` (set
the attribute to an empty value); the dead-letter queue stays where it is.

The dead-letter redrive of the AWS console does not apply to a queue without a `RedrivePolicy`. To give the messages
back, send them from the dead-letter queue to the queue they came from.

## Routing slips in flight

A routing slip started by 4.x cannot be read by 5.x: its itinerary and variables were headers and are now the body. Let
the slips of 4.x finish before the upgrade.

## Dead-letter queues that do not exist yet

A dead-letter queue (RabbitMQ, SQS) or durable dead-letter consumer (NATS) is made by the first dead letter. An alert
on its depth has to treat a missing queue as empty.
