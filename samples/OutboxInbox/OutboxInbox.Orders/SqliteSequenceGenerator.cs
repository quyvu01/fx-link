using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.ValueGeneration;

namespace OutboxInbox.Orders;

// The outbox orders its messages by OutboxMessage.Sequence, which SQL Server and PostgreSQL assign with an identity
// column. SQLite cannot do that for a column that is not the primary key, so here the application assigns it: an
// increasing number that is unique within this process, which is all a single-file development database needs.
public sealed class SqliteSequenceGenerator : ValueGenerator<long>
{
    private static long _last = DateTime.UtcNow.Ticks;

    public override bool GeneratesTemporaryValues => false;

    public override long Next(EntityEntry entry)
    {
        long current, next;
        do
        {
            current = Interlocked.Read(ref _last);
            next = Math.Max(current + 1, DateTime.UtcNow.Ticks);
        } while (Interlocked.CompareExchange(ref _last, next, current) != current);

        return next;
    }
}
