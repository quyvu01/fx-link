using FxLink.Abstractions.StateMachine;
using FxLink.StateMachines;
using StateMachine.Contracts;

namespace StateMachine.Reservations;

// Reserve -> Reserved -> (confirm: ask the warehouse) -> Confirmed | Cancelled, or released / expired on the way.
public sealed class ReservationStateMachine : StateMachine<ReservationInstance>
{
    public IState Reserved { get; private set; }
    public IState Confirmed { get; private set; }
    public IState Cancelled { get; private set; }

    public IEvent<ReserveStock> ReserveStockEvent { get; private set; }
    public IEvent<ConfirmReservation> ConfirmReservationEvent { get; private set; }
    public IEvent<ReleaseStock> ReleaseStockEvent { get; private set; }
    public IEvent<GetReservation> GetReservationEvent { get; private set; }

    // A message sent to ourselves after a delay, unless it is cancelled first.
    public ISchedule<ReservationExpired> Expiry { get; private set; }

    // Asks another service, and turns its answer (or silence) into events of this machine.
    public IRequest<CheckWarehouseStock, WarehouseStockChecked> WarehouseCheck { get; private set; }

    public ReservationStateMachine(ILogger<ReservationStateMachine> logger)
    {
        // Events are matched to an instance by the order id. ReserveStock is the only one that may start one.
        Event(ReserveStockEvent, e => e.CorrelationId(x => x.Message.OrderId));
        Event(ConfirmReservationEvent, e => e.CorrelationId(x => x.Message.OrderId));
        Event(ReleaseStockEvent, e =>
        {
            e.CorrelationId(x => x.Message.OrderId);
            // Releasing something that never existed is a mistake worth surfacing, so the message faults.
            e.OnMissingInstance(m => m.Fault());
        });
        Event(GetReservationEvent, e =>
        {
            e.CorrelationId(x => x.Message.OrderId);
            // A query is answered even when there is nothing: the instance is removed once it completes.
            e.OnMissingInstance(m => m.Execute(ctx => ctx.ResponseAsync(new ReservationView
            {
                OrderId = ctx.Message.OrderId,
                State = "None"
            })));
        });

        Schedule(Expiry, s =>
        {
            s.Delay = TimeSpan.FromSeconds(30);
            s.Received = e => e.CorrelationId(x => x.Message.OrderId);
            s.TokenIdProvider = instance => instance.ExpiryTokenId;
        });

        Request(WarehouseCheck, r =>
        {
            r.Timeout = TimeSpan.FromSeconds(5);
            r.Completed = e => e.CorrelationBy((instance, ctx) => instance.OrderId == ctx.Message.OrderId);
            r.Failed = e => e.CorrelationId(x => x.Message.Message.OrderId);
            r.TimeoutExpired = e => e.CorrelationId(x => x.Message.Message.OrderId);
        });

        Initially(When(ReserveStockEvent)
            .Then(ctx =>
            {
                ctx.Instance.OrderId = ctx.Message.OrderId;
                ctx.Instance.Sku = ctx.Message.Sku;
                ctx.Instance.Quantity = ctx.Message.Quantity;
                logger.LogInformation("[Reservations] Order {OrderId}: {Quantity} x {Sku} reserved", ctx.Message.OrderId,
                    ctx.Message.Quantity, ctx.Message.Sku);
            })
            .Schedule(Expiry, ctx => new ReservationExpired { OrderId = ctx.Message.OrderId })
            .TransitionTo(Reserved));

        During(Reserved,
            When(ConfirmReservationEvent)
                .Unschedule(Expiry)
                .Request(WarehouseCheck,
                    ctx => new CheckWarehouseStock { OrderId = ctx.Instance.OrderId, Sku = ctx.Instance.Sku })
                .TransitionTo(WarehouseCheck.Pending),
            When(ReleaseStockEvent)
                // If / IfElse run one of two branches depending on the instance and the message.
                .IfElse(ctx => ctx.Message.Quantity >= ctx.Instance.Quantity,
                    all => all
                        .Unschedule(Expiry)
                        .Publish(ctx => new StockReleased { OrderId = ctx.Instance.OrderId })
                        .Complete(),
                    some => some.Then(ctx =>
                    {
                        ctx.Instance.Quantity -= ctx.Message.Quantity;
                        logger.LogInformation("[Reservations] Order {OrderId}: {Quantity} left", ctx.Instance.OrderId,
                            ctx.Instance.Quantity);
                    })),
            When(Expiry.Received)
                .Publish(ctx => new StockReleased { OrderId = ctx.Instance.OrderId })
                .TransitionTo(Cancelled));

        During(WarehouseCheck.Pending,
            When(WarehouseCheck.Completed)
                .IfElse(ctx => ctx.Message.InStock,
                    inStock => inStock.Activity(a => a.OfInstanceType<ConfirmationActivity>()),
                    outOfStock => outOfStock
                        .Publish(ctx => new StockReleased { OrderId = ctx.Instance.OrderId })
                        .TransitionTo(Cancelled)),
            When(WarehouseCheck.TimeoutExpired)
                .Publish(ctx => new StockReleased { OrderId = ctx.Instance.OrderId })
                .TransitionTo(Cancelled),
            When(WarehouseCheck.Failed)
                .Publish(ctx => new StockReleased { OrderId = ctx.Instance.OrderId })
                .TransitionTo(Cancelled));

        // Listed states, not DuringAny: DuringAny also covers Initial, and a query must not create an instance.
        During(Reserved, WarehouseCheck.Pending, Confirmed, Cancelled, When(GetReservationEvent)
            .Response(ctx => new ReservationView
            {
                OrderId = ctx.Instance.OrderId,
                State = ctx.Instance.State,
                Sku = ctx.Instance.Sku,
                Quantity = ctx.Instance.Quantity
            }));

        // A released reservation completes and its row is deleted.
        RemoveInstanceWhenCompleted();
    }
}
