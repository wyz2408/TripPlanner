namespace TripCloud;

internal sealed partial class Chat
{
    private long Cursor() => Number($"SELECT max(Id) FROM ChatEvents WHERE Owner={Me}");
    private IResult Summary()
    {
        long unread = Number($"""
            SELECT count(*) FROM ChatPairs p JOIN ChatMessages m ON p.Id=m.Pair
            WHERE (p.A={Me} OR p.B={Me}) AND m.Sender!={Me} AND m.Recalled IS NULL
            AND CASE WHEN p.A={Me} THEN m.Id>p.ReadA AND NOT m.HideA ELSE m.Id>p.ReadB AND NOT m.HideB END
            """);
        var used = Used();
        var reserved = Reserved();
        return Results.Ok(new
        {
            unread,
            pending = Number($"SELECT count(*) FROM ChatRequests WHERE Recipient={Me} AND State='pending'"),
            cursor = Cursor(),
            used,
            reserved,
            capacity = Capacity,
            warning = used + reserved >= Capacity * .8,
            storageLow = !vault.HasRoom(0)
        });
    }

    // Never hold a SQLite snapshot during a wait. Check the device again on each wake-up.
    private async Task<IResult> Poll(long after, int wait, CancellationToken cancellation)
    {
        if (after < 0 || wait is < 0 or > 20) return Fail("invalid_cursor");
        var started = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var empty = false;
            var reply = Run(false, () =>
            {
                if (after > Cursor()) return Fail("cursor_reset", 409);
                var events = Rows($"""
                    SELECT Id,Kind,Peer,Pair,Message,Point,Stamp,SharedId,MembershipId,InviteId,ShareRevision FROM ChatEvents
                    WHERE Owner={Me} AND Id>{after} ORDER BY Id LIMIT 101
                    """, r => new
                {
                    id = r.GetInt64(0),
                    type = r.GetString(1),
                    peerId = Str(r, 2),
                    conversationId = Str(r, 3),
                    messageId = Num(r, 4),
                    readThrough = Num(r, 5),
                    time = r.GetInt64(6),
                    sharedId = Str(r,7), membershipId = Str(r,8), inviteId = Str(r,9), shareRevision = Num(r,10)
                });
                empty = events.Count == 0;
                var items = events.Take(100).ToArray();
                return Results.Ok(new { items, next = items.LastOrDefault()?.id ?? after, hasMore = events.Count > 100 });
            });
            var remaining = wait * 1000 - started.ElapsedMilliseconds;
            if (!empty || remaining <= 0) return reply;
            await Task.Delay((int)Math.Min(750, remaining), cancellation);
        }
    }
}