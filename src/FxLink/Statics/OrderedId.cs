namespace FxLink.Statics;

// A version 7 GUID that is also strictly increasing inside this process: the 12 bits after the millisecond timestamp
// are a counter, so two ids made in the same millisecond still compare in the order they were made. "Ordered", not
// "sequential": the ids are far apart, only their order is guaranteed, and only within one process.
//
// The outbox needs this. EF Core sorts the rows of one SaveChanges by primary key, and the identity column that
// orders dispatch is assigned in that order, so with ids that are random inside a millisecond (Guid.NewGuid, or
// Guid.CreateVersion7 which only orders across milliseconds) the messages a handler published together could be sent
// in a different order than it published them.
internal static class OrderedId
{
    private static readonly object Gate = new();
    private static long _lastMilliseconds;
    private static int _counter;

    public static Guid New()
    {
        long milliseconds;
        int counter;
        lock (Gate)
        {
            milliseconds = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (milliseconds > _lastMilliseconds)
            {
                _lastMilliseconds = milliseconds;
                _counter = Random.Shared.Next(0, 1 << 8); // leave room to count up inside the millisecond
            }
            else if (++_counter > 0xFFF)
            {
                // More than 4096 ids in one millisecond: borrow from the next one rather than go backwards.
                _lastMilliseconds++;
                _counter = 0;
            }

            milliseconds = _lastMilliseconds;
            counter = _counter;
        }

        Span<byte> bytes = stackalloc byte[16];
        Random.Shared.NextBytes(bytes);
        bytes[0] = (byte)(milliseconds >> 40);
        bytes[1] = (byte)(milliseconds >> 32);
        bytes[2] = (byte)(milliseconds >> 24);
        bytes[3] = (byte)(milliseconds >> 16);
        bytes[4] = (byte)(milliseconds >> 8);
        bytes[5] = (byte)milliseconds;
        bytes[6] = (byte)(0x70 | (counter >> 8)); // version 7
        bytes[7] = (byte)counter;
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // variant
        return new Guid(bytes, bigEndian: true);
    }
}
