using Microsoft.EntityFrameworkCore;

namespace TripCloud;

internal static class ShareSchema
{
    internal static void Install(Store db)
    {
        using var tx = db.Database.BeginTransaction();
        if (!db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('ChatEvents')").Contains("SharedId"))
            db.Database.ExecuteSqlRaw("""
                ALTER TABLE ChatEvents ADD COLUMN SharedId TEXT;
                ALTER TABLE ChatEvents ADD COLUMN MembershipId TEXT;
                ALTER TABLE ChatEvents ADD COLUMN InviteId TEXT;
                ALTER TABLE ChatEvents ADD COLUMN ShareRevision INTEGER;
                """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS Shares(
                Id TEXT PRIMARY KEY, Owner TEXT NOT NULL REFERENCES AspNetUsers(Id) ON DELETE CASCADE,
                Resource TEXT NOT NULL, Guest TEXT, Epoch TEXT UNIQUE, Baseline INTEGER, UNIQUE(Owner,Resource));
            CREATE INDEX IF NOT EXISTS ShareGuest ON Shares(Guest);
            CREATE TABLE IF NOT EXISTS ShareInvites(
                Id TEXT PRIMARY KEY, Share TEXT NOT NULL REFERENCES Shares(Id) ON DELETE CASCADE,
                Recipient TEXT NOT NULL REFERENCES AspNetUsers(Id) ON DELETE CASCADE,
                Pair TEXT NOT NULL, Friendship TEXT NOT NULL, Message INTEGER UNIQUE NOT NULL,
                Card BLOB NOT NULL, RequestHash TEXT NOT NULL, Expires INTEGER NOT NULL, State TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS InviteExpiry ON ShareInvites(Expires) WHERE State='pending';
            CREATE UNIQUE INDEX IF NOT EXISTS OneInvite ON ShareInvites(Share) WHERE State='pending';
            CREATE INDEX IF NOT EXISTS Invited ON ShareInvites(Recipient,State);
            CREATE TABLE IF NOT EXISTS EditLocks(
                Share TEXT NOT NULL REFERENCES Shares(Id) ON DELETE CASCADE, Epoch TEXT NOT NULL,
                Kind TEXT NOT NULL, Target TEXT NOT NULL, Holder TEXT NOT NULL,
                Device TEXT NOT NULL REFERENCES Devices(Id) ON DELETE CASCADE,
                Instance TEXT NOT NULL, Token TEXT NOT NULL, Until INTEGER NOT NULL,
                PRIMARY KEY(Share,Kind,Target));
            CREATE INDEX IF NOT EXISTS EditExpiry ON EditLocks(Until);
            CREATE TABLE IF NOT EXISTS ShareObjects(
                Share TEXT NOT NULL REFERENCES Shares(Id) ON DELETE CASCADE, Kind TEXT NOT NULL,
                Target TEXT NOT NULL, Revision INTEGER NOT NULL, Removed INTEGER NOT NULL,
                PRIMARY KEY(Share,Kind,Target));
            CREATE TABLE IF NOT EXISTS ShareOps(
                Share TEXT NOT NULL REFERENCES Shares(Id) ON DELETE CASCADE, Actor TEXT NOT NULL,
                Op TEXT NOT NULL, RequestHash TEXT NOT NULL, Revision INTEGER NOT NULL,
                Kind TEXT NOT NULL, Target TEXT NOT NULL, Undo BLOB, PRIMARY KEY(Actor,Op));
            CREATE INDEX IF NOT EXISTS ShareHistory ON ShareOps(Share,Actor,Revision);
            CREATE TRIGGER IF NOT EXISTS ReleaseEdit AFTER DELETE ON EditLocks BEGIN
                INSERT INTO ChatEvents(Owner,Kind,SharedId,MembershipId,Stamp)
                SELECT u.Id,'shareLocks',s.Id,s.Epoch,unixepoch() FROM Shares s
                JOIN AspNetUsers u ON u.Id IN (s.Owner,s.Guest) WHERE s.Id=OLD.Share AND s.Epoch=OLD.Epoch;
            END;
            CREATE TRIGGER IF NOT EXISTS NotifyInvite AFTER UPDATE OF State ON ShareInvites BEGIN
                INSERT INTO ChatEvents(Owner,Kind,SharedId,InviteId,Stamp)
                SELECT u.Id,'shareInvite',s.Id,NEW.Id,unixepoch() FROM Shares s
                JOIN AspNetUsers u ON u.Id IN (s.Owner,NEW.Recipient) WHERE s.Id=NEW.Share;
            END;
            CREATE TRIGGER IF NOT EXISTS CancelFriendInvite AFTER UPDATE OF Friendship ON ChatPairs
            WHEN NEW.Friendship IS NULL BEGIN
                UPDATE ShareInvites SET State='invalid' WHERE State='pending' AND Pair=NEW.Id;
            END;
            CREATE TRIGGER IF NOT EXISTS CancelRecallInvite AFTER UPDATE OF Recalled ON ChatMessages
            WHEN NEW.Kind='shareInvite' AND NEW.Recalled IS NOT NULL BEGIN
                UPDATE ShareInvites SET State='cancelled' WHERE State='pending' AND Message=NEW.Id;
            END;
            CREATE TRIGGER IF NOT EXISTS CancelTrashInvite AFTER UPDATE OF Expires,Length ON Documents
            WHEN NEW.Kind='trip' AND (NEW.Expires IS NOT NULL OR NEW.Length=0) BEGIN
                UPDATE ShareInvites SET State='invalid' WHERE State='pending' AND Share IN
                    (SELECT Id FROM Shares WHERE Owner=NEW.Owner AND Resource=NEW."Key");
            END;
            """);
        tx.Commit();
    }
}

internal sealed class ShareExpiry(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ShareExpiry> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<Store>();
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            try
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM EditLocks WHERE Until<={now}", stoppingToken);
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE ShareInvites SET State='expired' WHERE State='pending' AND Expires<={now}", stoppingToken);
            }
            catch (Microsoft.Data.Sqlite.SqliteException ex) { log.LogWarning("Share cleanup delayed ({Code})", ex.SqliteErrorCode); }
        }
    }
}
