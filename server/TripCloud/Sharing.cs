using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace TripCloud;

// Uses the chat request scope so membership checks, document writes and events share one SQLite transaction.
internal sealed partial class Chat
{
    internal record Invitation(string Key, long Revision, string ConversationId, string FriendshipId, Guid ClientMessageId);
    private record Share(string Id, string Owner, string Resource, string? Guest, string? Epoch, long Baseline);
    private record Card(string Name, int DayCount);
    private record InviteRow(string Id, string Share, string Guest, string Pair, string Friendship, long Message,
        string State, long Expires, byte[] Card, string Hash);
    private static Share ReadShare(SqliteDataReader r) => new(r.GetString(0), r.GetString(1), r.GetString(2), Str(r, 3), Str(r, 4), Num(r, 5) ?? 0);
    private Share? Sharing(string id) => Rows($"SELECT Id,Owner,Resource,Guest,Epoch,Baseline FROM Shares WHERE Id={id}", ReadShare).SingleOrDefault();

    private static void MapShares(RouteGroupBuilder group)
    {
        group.MapGet("/", (Chat c) => c.Run(false, c.ShareList));
        group.MapGet("/invites", (Chat c) => c.Run(false, c.Invites));
        group.MapGet("/invites/{invite}", (Chat c, string invite) => c.Run(false, () => c.ReadInvite(invite)));
        group.MapPost("/invites", (Chat c, Invitation input) => c.Run(true, () => c.InviteTrip(input))).RequireRateLimiting("sync");
        group.MapPost("/invites/{invite}", (Chat c, string invite, Decision input) => c.Run(true, () => c.DecideShare(invite, input.Action))).RequireRateLimiting("sync");
        var m = group.MapGroup("/{id}/members/{epoch}");
        m.MapPost("/end", (Chat c, string id, string epoch, Decision input) => c.Access(id, epoch, true, s => c.End(s, input.Action)));
        m.MapGet("/snapshot", (Chat c, string id, string epoch, long? after) => c.Access(id, epoch, false, s => c.Snapshot(s, after))).RequireRateLimiting("sync");
        m.MapGet("/locks", (Chat c, string id, string epoch) => c.Access(id, epoch, false, s => Results.Ok(new { serverTime = c.Now, items = c.Locks(s) })));
        m.MapPost("/locks", (Chat c, string id, string epoch, LeaseRequest body) => c.Access(id, epoch, true, s => c.Lease(s, body)));
        m.MapPost("/ops", (Chat c, string id, string epoch, Edit edit) => c.Access(id, epoch, true, s => c.CommitEdit(s, edit))).RequireRateLimiting("sync");
        m.MapGet("/ops/{operation:guid}", (Chat c, string id, string epoch, Guid operation) =>
            c.Access(id, epoch, false, s => c.Receipt(s, operation, null) ?? Missing()));
    }

    private IResult Access(string id, string epoch, bool write, Func<Share, IResult> handler) => Run(write, () =>
    {
        var s = Sharing(id);
        if (s == null || s.Epoch != epoch || (Me != s.Owner && Me != s.Guest)) return Fail("membership_revoked", 403);
        return handler(s);
    });

    private void Signal(Share s, string kind, long? revision = null, string? invite = null)
    {
        Exec($"""
            INSERT INTO ChatEvents(Owner,Kind,SharedId,MembershipId,ShareRevision,InviteId,Stamp)
            SELECT Id,{kind},{s.Id},{s.Epoch},{revision},{invite},{Now} FROM AspNetUsers
            WHERE Id IN ({s.Owner},{s.Guest})
            """);
    }

    private Document? Original(Share s) => Rows($"""
        SELECT Revision,Payload,Length FROM Documents WHERE Owner={s.Owner} AND Kind='trip' AND [Key]={s.Resource}
        AND Expires IS NULL AND Length>0
        """, r => new Document { Owner = s.Owner, Kind = "trip", Key = s.Resource, Revision = r.GetInt64(0), Payload = (byte[])r[1], Length = r.GetInt64(2) }).SingleOrDefault();

    // Identity and sync share the same account-wide revision and the owner's byte counter.
    private long Publish(Document doc, byte[] bytes, long? editedAt = null)
    {
        var delta = bytes.Length - doc.Length;
        Exec($"UPDATE AspNetUsers SET Revision=Revision+1,Used=Used+{delta},ConcurrencyStamp={Id()} WHERE Id={doc.Owner}");
        doc.Revision = Number($"SELECT Revision FROM AspNetUsers WHERE Id={doc.Owner}");
        Exec($"""
            UPDATE Documents SET Revision={doc.Revision},Operation={Guid.NewGuid()},Length={bytes.Length},Payload={vault.Seal(doc, bytes)},
                EditedAt=coalesce({editedAt},EditedAt)
            WHERE Owner={doc.Owner} AND Kind='trip' AND [Key]={doc.Key}
            """);
        return doc.Revision;
    }

    private object Describe(Share s) => new
    {
        sharedId = s.Id,
        membershipId = s.Epoch,
        role = s.Owner == Me ? "owner" : "guest",
        owner = Profile(s.Owner),
        guest = Profile(s.Guest!),
        ownerKey = s.Owner == Me ? s.Resource : null,
        baseline = s.Baseline,
        editedAt = Scalar($"SELECT EditedAt FROM Documents WHERE Owner={s.Owner} AND Kind='trip' AND [Key]={s.Resource}") as long?,
        revision = Number($"SELECT Revision FROM Documents WHERE Owner={s.Owner} AND Kind='trip' AND [Key]={s.Resource}")
    };
    private IResult ShareList() => Results.Ok(new { items = Rows($"""
        SELECT Id,Owner,Resource,Guest,Epoch,Baseline FROM Shares WHERE Epoch IS NOT NULL AND (Owner={Me} OR Guest={Me}) ORDER BY Id
        """, ReadShare).Select(Describe).ToArray() });

    private InviteRow? FindInvite(string id) => Rows($"""
        SELECT Id,Share,Recipient,Pair,Friendship,Message,State,Expires,Card,RequestHash FROM ShareInvites WHERE Id={id}
        """, r => new InviteRow(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt64(5),
            r.GetString(6), r.GetInt64(7), (byte[])r[8], r.GetString(9))).SingleOrDefault();

    private object CardDto(InviteRow invite, Share s)
    {
        var card = JsonSerializer.Deserialize<Card>(vault.Open(Envelope(s.Owner, "invite", invite.Id, invite.Card)))!;
        var state = invite.State == "pending" && Now >= invite.Expires ? "expired" : invite.State;
        return new
        {
            inviteId = invite.Id,
            conversationId = invite.Pair,
            messageId = invite.Message,
            state,
            invite.Expires,
            card.Name,
            card.DayCount,
            inviter = Profile(s.Owner),
            recipientId = invite.Guest,
            share = state == "accepted" && s.Guest == invite.Guest && s.Epoch != null ? Describe(s) : null
        };
    }

    private IResult ReadInvite(string id)
    {
        var i = FindInvite(id);
        if (i == null || Sharing(i.Share) is not Share s || (s.Owner != Me && i.Guest != Me)) return Missing();
        return Results.Ok(CardDto(i, s));
    }
    private IResult Invites() => Results.Ok(new
    {
        items = Rows($"""
        SELECT i.Id FROM ShareInvites i JOIN Shares s ON i.Share=s.Id WHERE (s.Owner={Me} OR i.Recipient={Me})
        AND i.State='pending' AND i.Expires>{Now} ORDER BY i.Message DESC
        """, r => r.GetString(0)).Select(key =>
        {
            var i = FindInvite(key)!;
            return CardDto(i, Sharing(i.Share)!);
        }).ToArray()
    });

    private IResult InviteTrip(Invitation input)
    {
        if (input.ClientMessageId == Guid.Empty || input.Key == null || input.Revision < 1) return Fail("invalid_invite");
        var pair = Member(input.ConversationId);
        if (pair == null || pair.Friendship == null || pair.Friendship != input.FriendshipId || !Exists(pair.Peer)) return Fail("friendship_required", 403);
        var client = input.ClientMessageId.ToString("D");
        var hash = Accounts.Digest(JsonSerializer.Serialize(input));
        var prev = Number($"SELECT Id FROM ChatMessages WHERE Pair={pair.Id} AND Sender={Me} AND Client={client}");
        if (prev > 0)
        {
            if (Scalar($"SELECT Id FROM ShareInvites WHERE Message={prev} AND RequestHash={hash}") is string prior) return ReadInvite(prior);
            return Fail("operation_conflict", 409);
        }
        Exec($"INSERT OR IGNORE INTO Shares(Id,Owner,Resource) VALUES({Id()},{Me},{input.Key})");
        var s = Sharing((string)Scalar($"SELECT Id FROM Shares WHERE Owner={Me} AND Resource={input.Key}")!)!;
        if (s.Epoch != null) return Fail("share_full", 409);
        if (Original(s) is not Document doc) return Fail("original_missing", 404);
        if (doc.Revision != input.Revision) return Results.Conflict(new { error = "revision_conflict", revision = doc.Revision });
        Exec($"UPDATE ShareInvites SET State='expired' WHERE Share={s.Id} AND State='pending' AND Expires<={Now}");
        if (Number($"SELECT 1 FROM ShareInvites WHERE Share={s.Id} AND State='pending'") != 0) return Fail("invite_pending", 409);
        var project = JsonNode.Parse(vault.Open(doc))!["project"]!.AsObject();
        if (TripRules.Check(project) is IResult issue) return issue;
        var invite = Id();
        var card = vault.Seal(Envelope(Me, "invite", invite), JsonSerializer.SerializeToUtf8Bytes(new Card(project.S("name"), project.A("days").Count)));
        Exec($"INSERT INTO ChatMessages(Pair,Sender,Client,Kind,Bytes,Sent) VALUES({pair.Id},{Me},{client},'shareInvite',0,{Now})");
        var mid = Number($"SELECT last_insert_rowid()");
        Exec($"""
            INSERT INTO ShareInvites(Id,Share,Recipient,Pair,Friendship,Message,Card,RequestHash,Expires,State)
            VALUES({invite},{s.Id},{pair.Peer},{pair.Id},{pair.Friendship},{mid},{card},{hash},{Now + 604800},'pending')
            """);
        Event(Me, "message", pair.Peer, pair.Id, mid);
        Event(pair.Peer, "message", Me, pair.Id, mid);
        Signal(s with { Guest = pair.Peer }, "shareInvite", invite: invite);
        return ReadInvite(invite);
    }

    private IResult DecideShare(string id, string? action)
    {
        var i = FindInvite(id);
        if (i == null || Sharing(i.Share) is not Share s || (Me != s.Owner && Me != i.Guest)) return Missing();
        var state = action switch { "accept" => "accepted", "reject" => "rejected", "cancel" => "cancelled", _ => null };
        if (state == null) return Fail("invalid_action");
        if ((action == "cancel") != (Me == s.Owner)) return Fail("forbidden", 403);
        if (i.State == state) return ReadInvite(id);
        if (i.State == "expired" || (i.State == "pending" && i.Expires <= Now)) return Fail("invite_expired", 410);
        if (i.State != "pending") return Fail("invite_inactive", 409);
        if (state == "accepted")
        {
            if (s.Epoch != null) return Fail("share_full", 409);
            if (Member(i.Pair)?.Friendship != i.Friendship || !Exists(s.Owner)) return Fail("friendship_required", 403);
            if (Original(s) is not Document doc) return Fail("original_missing", 404);
            var bytes = vault.Open(doc);
            if (TripRules.Check(JsonNode.Parse(bytes)!["project"]!.AsObject()) is IResult issue) return issue;
            if (!vault.HasRoom(bytes.Length)) return Fail("storage_low", 507);
            var revision = Publish(doc, bytes);
            var epoch = Id();
            Exec($"UPDATE Shares SET Guest={Me},Epoch={epoch},Baseline={revision} WHERE Id={s.Id}");
            Signal(Sharing(s.Id)!, "shareStarted", revision, id);
        }
        Exec($"UPDATE ShareInvites SET State={state} WHERE Id={id}");
        return ReadInvite(id);
    }

    private IResult End(Share s, string? action)
    {
        if (action != (Me == s.Owner ? "stop" : "leave")) return Fail("forbidden", 403);
        return Results.Ok(new { revision = EndShare(s, false) });
    }
    private long EndShare(Share s, bool deletingOwner)
    {
        var revision = 0L;
        if (!deletingOwner)
        {
            var doc = Original(s)!;
            revision = Publish(doc, vault.Open(doc));
        }
        Signal(s, "shareEnded", revision);
        Exec($"UPDATE Shares SET Epoch=NULL,Guest=NULL,Baseline=NULL WHERE Id={s.Id}");
        Exec($"UPDATE ShareInvites SET State='ended' WHERE Share={s.Id} AND State='accepted'");
        Exec($"DELETE FROM EditLocks WHERE Share={s.Id}");
        Exec($"DELETE FROM ShareObjects WHERE Share={s.Id}");
        Exec($"DELETE FROM ShareOps WHERE Share={s.Id}");
        return revision;
    }
    internal void CloseShares(Device current)
    {
        connection = (SqliteConnection)db.Database.GetDbConnection();
        tx = (SqliteTransaction)db.Database.CurrentTransaction!.GetDbTransaction();
        device = current;
        foreach (var s in Rows($"SELECT Id,Owner,Resource,Guest,Epoch,Baseline FROM Shares WHERE Epoch IS NOT NULL AND (Owner={Me} OR Guest={Me})", ReadShare))
            EndShare(s, s.Owner == Me);
        Exec($"UPDATE ShareInvites SET State='invalid' WHERE State='pending' AND (Recipient={Me} OR Share IN (SELECT Id FROM Shares WHERE Owner={Me}))");
    }
}
