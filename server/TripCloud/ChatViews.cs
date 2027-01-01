namespace TripCloud;

internal sealed partial class Chat
{
    internal record ClearTo(long? ThroughMessageId);
    internal record Mark(bool? Unread);
    // null means never cleared; zero means an empty chat was explicitly removed.
    private sealed record ViewState(long? ClearedThrough = null, bool MarkedUnread = false);

    private ViewState ViewOf(Pair p) => Rows($"""
        SELECT ClearedThrough,MarkedUnread FROM ChatViews WHERE Owner={Me} AND Pair={p.Id}
        """, r => new ViewState(Num(r, 0), r.GetBoolean(1))).SingleOrDefault() ?? new();

    private void SetView(Pair p, ViewState view)
    {
        Exec($"""
            INSERT INTO ChatViews(Owner,Pair,ClearedThrough,MarkedUnread)
            VALUES({Me},{p.Id},{view.ClearedThrough},{view.MarkedUnread})
            ON CONFLICT(Owner,Pair) DO UPDATE SET
                ClearedThrough=excluded.ClearedThrough, MarkedUnread=excluded.MarkedUnread
            """);
        Exec($"""
            INSERT INTO ChatEvents(Owner,Kind,Peer,Pair,Stamp,ExceptDevice)
            VALUES({Me},'conversationState',{p.Peer},{p.Id},{Now},{device.Id})
            """);
    }

    private long Latest(Pair p, ViewState view) => Number($"""
        SELECT Id FROM ChatMessages WHERE Pair={p.Id} AND Id>{view.ClearedThrough ?? 0}
        AND (CASE WHEN {p.First} THEN HideA ELSE HideB END)=0
        ORDER BY Id DESC LIMIT 1
        """);

    private static bool InRecents(Pair p, ViewState view, long last) =>
        last > 0 || (p.Friendship != null && view.ClearedThrough == null);

    private IResult MarkThread(string id, bool? unread)
    {
        if (Member(id) is not Pair p) return Missing();
        if (unread is not bool value) return Fail("invalid_unread");
        var view = ViewOf(p);
        if (value && !InRecents(p, view, Latest(p, view))) return Fail("conversation_hidden", 409);
        if (view.MarkedUnread != value) SetView(p, view with { MarkedUnread = value });
        return Results.Ok(Thread(p));
    }

    private IResult ClearThread(string id, long? through)
    {
        if (Member(id) is not Pair p) return Missing();
        if (through is not long point || point < 0 ||
            (point > 0 && Number($"SELECT 1 FROM ChatMessages WHERE Pair={id} AND Id={point}") == 0))
            return Fail("invalid_clear_point");
        var view = ViewOf(p);
        if (view.ClearedThrough >= point) return Results.Ok(Thread(p));

        // Materialize this account's watermark into the existing visibility flags.
        // This keeps history, thumbnails, single-message deletion and billing consistent.
        var previous = view.ClearedThrough ?? 0;
        if (point > previous)
        {
            Exec(p.First
                ? (FormattableString)$"UPDATE ChatMessages SET HideA=1 WHERE Pair={id} AND Id>{previous} AND Id<={point} AND NOT HideA"
                : $"UPDATE ChatMessages SET HideB=1 WHERE Pair={id} AND Id>{previous} AND Id<={point} AND NOT HideB");
            Exec($"""
                DELETE FROM ChatFiles WHERE Id IN (
                    SELECT File FROM ChatMessages WHERE Pair={id} AND Id>{previous} AND Id<={point}
                    AND HideA AND HideB AND File IS NOT NULL)
                """);
            Exec($"""
                UPDATE ChatMessages SET Body=NULL,File=NULL,Bytes=0
                WHERE Pair={id} AND Id>{previous} AND Id<={point} AND HideA AND HideB AND Bytes>0
                """);
        }
        var next = view with { ClearedThrough = point };
        SetView(p, next with { MarkedUnread = view.MarkedUnread && Latest(p, next) > 0 });
        return Results.Ok(Thread(p));
    }
}
