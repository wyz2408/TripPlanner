using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TripCloud;

internal sealed partial class Chat
{
    internal record EditProfile(string? Nickname, string? Username, bool? AllowEmailSearch, bool? ShareEmailWithFriends);
    internal record Lookup(string? Type, string? Value);
    internal record Scan(string? Content);
    internal record Invite(string? UserId, Guid ClientRequestId);
    internal record Decision(string? Action);
    private record PublicProfile(string UserId, string Nickname, string? Username, long AvatarRevision,
        string Relationship, string? RequestId, string? ConversationId, string? FriendshipId);

    private const long Cooldown = 30 * 86400;
    private const string Prefix = "tripplanner://friend/";
    private static string Handle(string? input)
    {
        var value = (input ?? "").Trim().ToLowerInvariant();
        return value.StartsWith('@') ? value[1..] : value;
    }
    private static bool ValidHandle(string handle) => Regex.IsMatch(handle, @"\A[a-z0-9_]{3,24}\z");
    private static string? NormalizeNickname(string? input)
    {
        var nick = (input ?? "").Trim().Normalize(NormalizationForm.FormC);
        return nick.EnumerateRunes().Count() is >= 1 and <= 32 && !nick.Any(char.IsControl) ? nick : null;
    }
    private bool Exists(string id) => Number($"SELECT 1 FROM AspNetUsers WHERE Id={id} AND Disabled=0") == 1;
    private void EnsureProfile() => Exec($"INSERT OR IGNORE INTO ChatProfiles(Owner) VALUES({Me})");

    private PublicProfile Profile(string id)
    {
        var info = Rows($"""
            SELECT coalesce(p.Nick,'旅行者'),p.Handle,coalesce((SELECT Revision FROM Documents
            WHERE Owner=u.Id AND Kind='profile' AND "Key"='avatar' AND Length>0),0)
            FROM AspNetUsers u LEFT JOIN ChatProfiles p ON p.Owner=u.Id WHERE u.Id={id}
            """, r => new { Nick = r.GetString(0), Handle = Str(r, 1), Avatar = r.GetInt64(2) }).SingleOrDefault();
        var pair = PairWith(id);
        var pending = Pending(id);
        var state = id == Me ? "self" : info == null ? "closed" : pair?.Friendship != null ? "friends" :
            pending == null ? "none" : pending.Sender == Me ? "outgoing" : "incoming";
        return new(id, info?.Nick ?? "已注销用户", info?.Handle, info?.Avatar ?? 0, state, pending?.Id, pair?.Id, pair?.Friendship);
    }

    private IResult MyProfile()
    {
        var p = Profile(Me);
        var changed = Number($"SELECT Changed FROM ChatProfiles WHERE Owner={Me}");
        return Results.Ok(new
        {
            p.UserId,
            p.Nickname,
            p.Username,
            p.AvatarRevision,
            allowEmailSearch = Number($"SELECT 1 FROM ChatProfiles WHERE Owner={Me} AND NOT Searchable") == 0,
            shareEmailWithFriends = Number($"SELECT ShareEmail FROM ChatProfiles WHERE Owner={Me}") != 0,
            usernameChangeAt = changed == 0 ? (long?)null : changed + Cooldown
        });
    }

    private IResult Update(EditProfile input)
    {
        EnsureProfile();
        if (input.Nickname != null)
        {
            var nick = NormalizeNickname(input.Nickname);
            if (nick == null) return Fail("invalid_nickname");
            Exec($"UPDATE ChatProfiles SET Nick={nick} WHERE Owner={Me}");
        }
        if (input.Username != null)
        {
            var name = Handle(input.Username);
            if (!ValidHandle(name)) return Fail("invalid_username");
            if (Scalar($"SELECT Handle FROM ChatProfiles WHERE Owner={Me}") as string != name)
            {
                var changed = Number($"SELECT Changed FROM ChatProfiles WHERE Owner={Me}");
                if (changed != 0 && changed + Cooldown > Now)
                    return Results.Json(new { error = "username_cooldown", usernameChangeAt = changed + Cooldown }, statusCode: 409);
                if (Number($"SELECT 1 FROM ChatProfiles WHERE Handle={name}") != 0) return Fail("username_taken", 409);
                Exec($"UPDATE ChatProfiles SET Handle={name},Changed={Now} WHERE Owner={Me}");
            }
        }
        if (input.AllowEmailSearch is bool enabled)
            Exec($"UPDATE ChatProfiles SET Searchable={enabled} WHERE Owner={Me}");
        var sharingChanged = input.ShareEmailWithFriends is bool share &&
            Exec($"UPDATE ChatProfiles SET ShareEmail={share} WHERE Owner={Me} AND ShareEmail<>{share}") > 0;
        if (input.Nickname != null || input.Username != null || sharingChanged) Event(Me, "profile", Me);
        return MyProfile();
    }

    private IResult Search(Lookup input)
    {
        if (input.Type == "nickname") return FindNickname(input.Value);
        var value = input.Value ?? "";
        string? id;
        if (input.Type == "email")
        {
            if (!Accounts.ValidEmail(value)) return Missing();
            id = Scalar($"""
                SELECT u.Id FROM AspNetUsers u LEFT JOIN ChatProfiles p ON u.Id=p.Owner
                WHERE u.NormalizedEmail={value.ToUpperInvariant()} AND coalesce(p.Searchable,1)=1 AND u.Disabled=0
                """) as string;
        }
        else if (input.Type == "username")
        {
            var name = Handle(value);
            if (!ValidHandle(name)) return Fail("invalid_username");
            id = Scalar($"SELECT Owner FROM ChatProfiles WHERE Handle={name}") as string;
        }
        else return Fail("invalid_search");
        return Discover(id);
    }

    private IResult FindNickname(string? value)
    {
        var nick = NormalizeNickname(value);
        if (nick == null || nick.IndexOfAny(['*', '?', '%', '_', '[', ']']) >= 0)
            return Fail("invalid_nickname");

        // A profile is created lazily. Include accounts with only the public default
        // name for that one exact query, without slowing down other name lookups.
        FormattableString query = nick == "旅行者" ? (FormattableString)$"""
            SELECT u.Id FROM AspNetUsers u LEFT JOIN ChatProfiles p ON p.Owner=u.Id
            WHERE u.Disabled=0 AND (p.Owner IS NULL OR p.Nick={nick})
            ORDER BY u.Id LIMIT 10
            """ : $"""
            SELECT p.Owner FROM ChatProfiles p JOIN AspNetUsers u ON u.Id=p.Owner
            WHERE p.Nick={nick} COLLATE NOCASE AND u.Disabled=0
            ORDER BY p.Owner LIMIT 10
            """;
        var ids = Rows(query, r => r.GetString(0));
        return Results.Ok(new { items = ids.Select(GrantAndRead).ToArray() });
    }

    private PublicProfile GrantAndRead(string id)
    {
        if (id != Me)
            Exec($"INSERT OR REPLACE INTO ChatGrants(Viewer,Peer,Until) VALUES({Me},{id},{Now + 900})");
        return Profile(id);
    }

    private IResult Discover(string? id)
    {
        if (id == null || !Exists(id)) return Missing();
        return Results.Ok(GrantAndRead(id));
    }

    private IResult Qr(bool reset)
    {
        EnsureProfile();
        var code = Scalar($"SELECT Code FROM ChatProfiles WHERE Owner={Me}") as string;
        if (reset || code == null)
        {
            code = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
            Exec($"UPDATE ChatProfiles SET Code={code} WHERE Owner={Me}");
            Event(Me, "qr");
        }
        return Results.Ok(new { content = Prefix + code });
    }

    private IResult Resolve(Scan scan) =>
        scan.Content is string q && q.StartsWith(Prefix, StringComparison.Ordinal) && q.Length == Prefix.Length + 48
            ? Discover(Scalar($"SELECT Owner FROM ChatProfiles WHERE Code={q[Prefix.Length..]}") as string) : Missing();

    private bool Granted(string id) => Number($"SELECT 1 FROM ChatGrants WHERE Viewer={Me} AND Peer={id} AND Until>{Now}") == 1;

    private IResult AvatarFor(string id)
    {
        if (id != Me && !Granted(id) && Pending(id) == null && PairWith(id) == null) return Missing();
        var doc = Rows($"""
            SELECT Revision,Payload FROM Documents WHERE Owner={id} AND Kind='profile' AND "Key"='avatar' AND Length>0
            """, r => new Document { Owner = id, Kind = "profile", Key = "avatar", Revision = r.GetInt64(0), Payload = (byte[])r[1] }).SingleOrDefault();
        return doc == null ? Missing() : Results.Bytes(vault.Open(doc), "image/jpeg");
    }

    private record RequestRow(string Id, string Sender, string Recipient, string State, long Created);
    private static RequestRow Request(System.Data.Common.DbDataReader r) =>
        new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt64(4));
    private RequestRow? Pending(string other) => Rows($"""
        SELECT Id,Sender,Recipient,State,Created FROM ChatRequests WHERE State='pending' AND
        ((Sender={Me} AND Recipient={other}) OR (Sender={other} AND Recipient={Me}))
        """, Request).SingleOrDefault();
    private object RequestDto(RequestRow row) => new
    {
        requestId = row.Id,
        row.State,
        row.Created,
        direction = row.Sender == Me ? "outgoing" : "incoming",
        person = Profile(row.Sender == Me ? row.Recipient : row.Sender)
    };
    private IResult Requests() => Results.Ok(new { items = Rows($"""
        SELECT Id,Sender,Recipient,State,Created FROM ChatRequests WHERE State='pending' AND (Sender={Me} OR Recipient={Me})
        ORDER BY Created DESC,Id
        """, Request).Select(RequestDto).ToArray() });

    private IResult SendRequest(Invite input)
    {
        if (input.UserId is not string other || other == Me || input.ClientRequestId == Guid.Empty) return Fail("invalid_request");
        var previous = Rows($"SELECT Id,Sender,Recipient,State,Created FROM ChatRequests WHERE Sender={Me} AND Client={input.ClientRequestId}", Request).SingleOrDefault();
        if (previous != null) return previous.Recipient == other ? Results.Ok(RequestDto(previous)) : Fail("request_id_conflict", 409);
        if (!Exists(other)) return Missing();
        if (PairWith(other)?.Friendship != null) return Fail("already_friends", 409);
        if (Pending(other) != null) return Fail("request_pending", 409);
        if (!Granted(other) && PairWith(other) == null) return Fail("lookup_required", 403);
        var row = new RequestRow(Id(), Me, other, "pending", Now);
        Exec($"INSERT INTO ChatRequests VALUES({row.Id},{Me},{other},{input.ClientRequestId},'pending',{row.Created})");
        Event(Me, "request", other);
        Event(other, "request", Me);
        return Results.Ok(RequestDto(row));
    }

    private IResult Decide(string id, string? action)
    {
        if (action is not ("accept" or "reject")) return Fail("invalid_action");
        var row = Rows($"SELECT Id,Sender,Recipient,State,Created FROM ChatRequests WHERE Id={id} AND Recipient={Me}", Request).SingleOrDefault();
        if (row == null) return Missing();
        var state = action == "accept" ? "accepted" : "rejected";
        if (row.State == state) return Results.Ok(RequestDto(row));
        if (row.State != "pending") return Fail("request_resolved", 409);
        Exec($"UPDATE ChatRequests SET State={state} WHERE Id={id}");
        string? pair = null;
        if (action == "accept")
        {
            if (!Exists(row.Sender)) return Missing();
            Exec($"""
                INSERT INTO ChatPairs(Id,A,B,Friendship) VALUES({Id()},min({Me},{row.Sender}),max({Me},{row.Sender}),{id})
                ON CONFLICT(A,B) DO UPDATE SET Friendship=excluded.Friendship
                """);
            pair = PairWith(row.Sender)!.Id;
        }
        Event(Me, state, row.Sender, pair);
        Event(row.Sender, state, Me, pair);
        return Results.Ok(RequestDto(row with { State = state }));
    }

    // Email is projected only here. Search, QR, request, conversation and share DTOs
    // must keep using PublicProfile without an email property.
    private IResult Friends()
    {
        var friends = Rows($"""
            SELECT u.Id,CASE WHEN p.ShareEmail=1 AND NOT u.Disabled THEN u.Email END
            FROM ChatPairs c JOIN AspNetUsers u ON u.Id=CASE WHEN c.A={Me} THEN c.B ELSE c.A END
            LEFT JOIN ChatProfiles p ON p.Owner=u.Id
            WHERE (c.A={Me} OR c.B={Me}) AND c.Friendship IS NOT NULL ORDER BY c.Id
            """, r => (Id: r.GetString(0), Email: Str(r,1)));
        return Results.Ok(new { items = friends.Select(f =>
        {
            var p = Profile(f.Id);
            return new { p.UserId, p.Nickname, p.Username, p.AvatarRevision, p.Relationship,
                p.RequestId, p.ConversationId, p.FriendshipId, f.Email };
        }).ToArray() });
    }

    private IResult Remove(string friendshipId)
    {
        var p = Rows($"SELECT Id,A,B,Friendship,ReadA,ReadB FROM ChatPairs WHERE Friendship={friendshipId} AND (A={Me} OR B={Me})", ReadPair).SingleOrDefault();
        if (p == null) return Missing();
        Exec($"UPDATE ChatPairs SET Friendship=NULL WHERE Id={p.Id}");
        Event(Me, "removed", p.Peer, p.Id);
        Event(p.Peer, "removed", Me, p.Id);
        return Results.NoContent();
    }
}
