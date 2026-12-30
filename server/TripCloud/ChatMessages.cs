using System.Text;

namespace TripCloud;

internal sealed partial class Chat
{
    internal record Outgoing(Guid ClientMessageId, string? FriendshipId, string? Type, string? Text, string? ImageId);
    internal record ReadTo(long MessageId);
    private record Pair(string Id, string Peer, bool First, string? Friendship, long Mine, long Theirs);
    private Pair ReadPair(Microsoft.Data.Sqlite.SqliteDataReader r)
    {
        bool first = r.GetString(1) == Me;
        return new(r.GetString(0), r.GetString(first ? 2 : 1), first, Str(r, 3), r.GetInt64(first ? 4 : 5), r.GetInt64(first ? 5 : 4));
    }
    private Pair? PairWith(string other) => Rows($"""
        SELECT Id,A,B,Friendship,ReadA,ReadB FROM ChatPairs WHERE A=min({Me},{other}) AND B=max({Me},{other})
        """, ReadPair).SingleOrDefault();
    private Pair? Member(string id) => Rows($"""
        SELECT Id,A,B,Friendship,ReadA,ReadB FROM ChatPairs WHERE Id={id} AND (A={Me} OR B={Me})
        """, ReadPair).SingleOrDefault();
    private long Unread(Pair p, ViewState view) => Math.Max(view.MarkedUnread ? 1L : 0L, Number($"""
        SELECT count(*) FROM ChatMessages WHERE Pair={p.Id} AND Sender!={Me} AND Id>{Math.Max(p.Mine, view.ClearedThrough ?? 0)}
        AND Recalled IS NULL AND (CASE WHEN {p.First} THEN HideA ELSE HideB END)=0
        """));
    private object Thread(Pair p)
    {
        var view = ViewOf(p);
        var last = Latest(p, view);
        var inRecents = InRecents(p, view, last);
        var markedUnread = inRecents && view.MarkedUnread;
        return new
        {
            conversationId = p.Id,
            person = Profile(p.Peer),
            readThrough = p.Mine,
            peerReadThrough = p.Theirs,
            markedUnread,
            clearedThrough = view.ClearedThrough ?? 0,
            inRecents,
            unread = inRecents ? Unread(p, view) : 0,
            last = last == 0 ? null : Message(p, last)
        };
    }
    private IResult Conversation(string id) => Member(id) is Pair p ? Results.Ok(Thread(p)) : Missing();
    private IResult Conversations(string? cursor)
    {
        long last = long.MaxValue;
        string key = "";
        if (cursor != null)
        {
            var split = cursor.Split(':');
            if (split.Length != 2 || !long.TryParse(split[0], out last) || last < 0 || !Guid.TryParse(split[1], out _))
                return Fail("invalid_cursor");
            key = split[1];
        }
        var rows = Rows($"""
            WITH visible AS (
                SELECT p.*,v.ClearedThrough,coalesce((SELECT m.Id FROM ChatMessages m WHERE m.Pair=p.Id AND m.Id>coalesce(v.ClearedThrough,0)
                AND (CASE WHEN p.A={Me} THEN m.HideA ELSE m.HideB END)=0 ORDER BY m.Id DESC LIMIT 1),0) AS Latest
                FROM ChatPairs p LEFT JOIN ChatViews v ON v.Pair=p.Id AND v.Owner={Me}
                WHERE p.A={Me} OR p.B={Me})
            SELECT Id,A,B,Friendship,ReadA,ReadB,Latest FROM visible
            WHERE (Latest<{last} OR (Latest={last} AND Id>{key}))
                AND ((Friendship IS NOT NULL AND ClearedThrough IS NULL) OR Latest>0)
            ORDER BY Latest DESC, Id LIMIT 31
            """, r => (Pair: ReadPair(r), Last: r.GetInt64(6)));
        return Results.Ok(new
        {
            items = rows.Take(30).Select(x => Thread(x.Pair)).ToArray(),
            next = rows.Count > 30 ? $"{rows[29].Last}:{rows[29].Pair.Id}" : null
        });
    }

    private static Document Envelope(string owner, string kind, string key, byte[]? payload = null) =>
        new() { Owner = owner, Kind = "chat-" + kind, Key = key, Payload = payload };
    private record MessageDto(long MessageId, string ConversationId, string SenderId, string ClientMessageId,
        string Type, string? Text, string? ImageId, long SentAt, long? RecalledAt, bool Deleted, string? InviteId);

    private MessageDto Decode(Pair p, Microsoft.Data.Sqlite.SqliteDataReader r)
    {
        var hidden = r.GetBoolean(7);
        var sender = r.GetString(0);
        var client = r.GetString(1);
        var text = hidden || r.IsDBNull(3) ? null :
            Encoding.UTF8.GetString(vault.Open(Envelope(sender, "text", p.Id + "/" + client, (byte[])r[3])));
        return new MessageDto(r.GetInt64(8), p.Id, sender, client, r.GetString(2), text, hidden ? null : Str(r, 4),
            r.GetInt64(5), Num(r, 6), hidden, hidden || !r.IsDBNull(6) ? null : Str(r,9));
    }

    private MessageDto? Message(Pair p, long id) => Rows($"""
        SELECT Sender,Client,Kind,Body,File,Sent,Recalled,CASE WHEN {p.First} THEN HideA ELSE HideB END,Id,(SELECT Id FROM ShareInvites WHERE Message=ChatMessages.Id)
        FROM ChatMessages WHERE Pair={p.Id} AND Id={id}
        """, r => Decode(p, r)).SingleOrDefault();

    private IResult History(string id, long? before)
    {
        if (before <= 0) return Fail("invalid_cursor");
        if (Member(id) is not Pair p) return Missing();
        var clearedThrough = ViewOf(p).ClearedThrough ?? 0;
        var page = Rows($"""
            SELECT Sender,Client,Kind,Body,File,Sent,Recalled,0,Id,(SELECT Id FROM ShareInvites WHERE Message=ChatMessages.Id) FROM ChatMessages
            WHERE Pair={id} AND Id>{clearedThrough} AND Id<{before ?? long.MaxValue}
            AND (CASE WHEN {p.First} THEN HideA ELSE HideB END)=0 ORDER BY Id DESC LIMIT 51
            """, r => Decode(p, r));
        return Results.Ok(new
        {
            items = page.Take(50).ToArray(),
            next = page.Count > 50 ? (long?)page[49].MessageId : null,
            clearedThrough,
            readThrough = p.Mine,
            peerReadThrough = p.Theirs
        });
    }
    private IResult GetMessage(string id, long mid) =>
        Member(id) is Pair p && mid > (ViewOf(p).ClearedThrough ?? 0) && Message(p, mid) is MessageDto m ? Results.Ok(m) : Missing();

    internal long Capacity => Math.Max(0, config.GetValue("Cloud:ChatBytes", 134217728L));
    private long Used() => Number($"SELECT sum(Bytes) FROM ChatMessages WHERE Sender={Me}");
    private long Reserved() => Number($"SELECT sum(Bytes) FROM ChatFiles WHERE Owner={Me} AND Expires>{Now}");
    private IResult? CheckSpace(int bytes)
    {
        if (Used() + Reserved() + bytes > Capacity) return Fail("chat_quota_exceeded", 507);
        return vault.HasRoom(bytes) ? null : Fail("storage_low", 507);
    }

    private IResult Send(string id, Outgoing input)
    {
        if (Member(id) is not Pair p) return Missing();
        if (input.ClientMessageId == Guid.Empty) return Fail("invalid_message_id");
        var client = input.ClientMessageId.ToString("D");
        var previous = Number($"SELECT Id FROM ChatMessages WHERE Pair={id} AND Sender={Me} AND Client={client}");
        if (previous > 0) return GetMessage(id, previous);
        if (p.Friendship == null || p.Friendship != input.FriendshipId || !Exists(p.Peer)) return Fail("friendship_required", 403);
        byte[]? body = null;
        long bytes;
        if (input.Type == "text" && input.ImageId == null)
        {
            if (string.IsNullOrWhiteSpace(input.Text) || input.Text.EnumerateRunes().Count() > 512) return Fail("invalid_text");
            var plain = Encoding.UTF8.GetBytes(input.Text);
            bytes = plain.Length;
            if (CheckSpace(plain.Length) is IResult failure) return failure;
            body = vault.Seal(Envelope(Me, "text", id + "/" + client), plain);
        }
        else if (input.Type == "image" && input.ImageId != null && input.Text == null)
        {
            bytes = Number($"SELECT Bytes FROM ChatFiles WHERE Id={input.ImageId} AND Owner={Me} AND Expires>{Now}");
            if (bytes == 0) return Fail("image_unavailable", 409);
            if (Used() + bytes > Capacity) return Fail("chat_quota_exceeded", 507);
            if (!vault.HasRoom(0)) return Fail("storage_low", 507);
            Exec($"UPDATE ChatFiles SET Expires=NULL WHERE Id={input.ImageId}");
        }
        else return Fail("invalid_message");
        Exec($"""
            INSERT INTO ChatMessages(Pair,Sender,Client,Kind,Body,File,Bytes,Sent)
            VALUES({id},{Me},{client},{input.Type},{body},{input.ImageId},{bytes},{Now})
            """);
        var mid = Number($"SELECT last_insert_rowid()");
        Event(Me, "message", p.Peer, id, mid);
        Event(p.Peer, "message", Me, id, mid);
        return Results.Ok(Message(p, mid));
    }

    private IResult MarkRead(string id, long mid)
    {
        if (Member(id) is not Pair p) return Missing();
        var view = ViewOf(p);
        if (mid <= (view.ClearedThrough ?? 0) || Number($"SELECT 1 FROM ChatMessages WHERE Pair={id} AND Id={mid}") == 0) return Fail("invalid_read_point");
        if (view.MarkedUnread)
        {
            view = view with { MarkedUnread = false };
            SetView(p, view);
        }
        if (mid > p.Mine)
        {
            Exec(p.First ? (FormattableString)$"UPDATE ChatPairs SET ReadA={mid} WHERE Id={id}" : $"UPDATE ChatPairs SET ReadB={mid} WHERE Id={id}");
            Event(Me, "read", p.Peer, id, point: mid);
            if (Exists(p.Peer)) Event(p.Peer, "peerRead", Me, id, point: mid);
            p = p with { Mine = mid };
        }
        return Results.Ok(new { readThrough = p.Mine, unread = Unread(p, view), markedUnread = false });
    }

    private IResult RemoveMessage(string id, long mid, bool recall)
    {
        if (Member(id) is not Pair p || mid <= (ViewOf(p).ClearedThrough ?? 0) || Message(p, mid) is not MessageDto m) return Missing();
        if (recall)
        {
            if (m.SenderId != Me) return Fail("sender_only", 403);
            if (m.RecalledAt != null) return Results.NoContent();
            if (Now > m.SentAt + 120) return Fail("recall_expired", 409);
            Exec($"UPDATE ChatMessages SET Recalled={Now} WHERE Id={mid}");
            Event(Me, "recalled", p.Peer, id, mid);
            if (Number($"SELECT 1 FROM AspNetUsers WHERE Id={p.Peer}") == 1) Event(p.Peer, "recalled", Me, id, mid);
        }
        else
        {
            if (m.Deleted) return Results.NoContent();
            Exec(p.First ? (FormattableString)$"UPDATE ChatMessages SET HideA=1 WHERE Id={mid}" : $"UPDATE ChatMessages SET HideB=1 WHERE Id={mid}");
            Event(Me, "deleted", p.Peer, id, mid);
        }
        if (recall || Number($"SELECT HideA AND HideB FROM ChatMessages WHERE Id={mid}") != 0 ||
            Number($"SELECT 1 FROM AspNetUsers WHERE Id={p.Peer}") == 0)
        {
            Exec($"DELETE FROM ChatFiles WHERE Id=(SELECT File FROM ChatMessages WHERE Id={mid})");
            Exec($"UPDATE ChatMessages SET Body=NULL,File=NULL,Bytes=0 WHERE Id={mid}");
        }
        return Results.NoContent();
    }
}
