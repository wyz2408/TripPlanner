using Microsoft.EntityFrameworkCore;

namespace TripCloud;

// Additive schema shared by upgrades and new installations. No changes to Identity or trip revisions.
internal static class ChatSchema
{
    public static void Install(Store db)
    {
        using var tx = db.Database.BeginTransaction();
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS ChatProfiles(
                Owner TEXT PRIMARY KEY REFERENCES AspNetUsers(Id) ON DELETE CASCADE,
                Nick TEXT NOT NULL DEFAULT '旅行者', Handle TEXT UNIQUE, Changed INTEGER,
                Searchable INTEGER NOT NULL DEFAULT 1, Code TEXT UNIQUE);
            CREATE INDEX IF NOT EXISTS ChatNickname ON ChatProfiles(Nick COLLATE NOCASE, Owner);
            CREATE TABLE IF NOT EXISTS ChatGrants(
                Viewer TEXT REFERENCES AspNetUsers(Id) ON DELETE CASCADE,
                Peer TEXT REFERENCES AspNetUsers(Id) ON DELETE CASCADE, Until INTEGER NOT NULL,
                PRIMARY KEY(Viewer,Peer));
            CREATE TABLE IF NOT EXISTS ChatRequests(
                Id TEXT PRIMARY KEY, Sender TEXT REFERENCES AspNetUsers(Id) ON DELETE CASCADE,
                Recipient TEXT REFERENCES AspNetUsers(Id) ON DELETE CASCADE,
                Client TEXT NOT NULL, State TEXT NOT NULL, Created INTEGER NOT NULL,
                UNIQUE(Sender,Client));
            CREATE UNIQUE INDEX IF NOT EXISTS ChatOnePending ON ChatRequests(min(Sender,Recipient),max(Sender,Recipient)) WHERE State='pending';
            CREATE INDEX IF NOT EXISTS ChatInbox ON ChatRequests(Recipient,State);
            CREATE INDEX IF NOT EXISTS ChatOutbox ON ChatRequests(Sender,State);
            -- Keep opaque participant identifiers after closure for the survivor's history.
            CREATE TABLE IF NOT EXISTS ChatPairs(
                Id TEXT PRIMARY KEY, A TEXT NOT NULL, B TEXT NOT NULL, Friendship TEXT,
                ReadA INTEGER NOT NULL DEFAULT 0, ReadB INTEGER NOT NULL DEFAULT 0, UNIQUE(A,B));
            CREATE INDEX IF NOT EXISTS ChatPairB ON ChatPairs(B);
            CREATE TABLE IF NOT EXISTS ChatViews(
                Owner TEXT NOT NULL REFERENCES AspNetUsers(Id) ON DELETE CASCADE,
                Pair TEXT NOT NULL REFERENCES ChatPairs(Id) ON DELETE CASCADE,
                ClearedThrough INTEGER, MarkedUnread INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY(Owner,Pair));
            CREATE TABLE IF NOT EXISTS ChatFiles(
                Id TEXT PRIMARY KEY, Owner TEXT REFERENCES AspNetUsers(Id) ON DELETE CASCADE,
                Bytes INTEGER NOT NULL, Width INTEGER NOT NULL, Height INTEGER NOT NULL,
                Image BLOB NOT NULL, Thumb BLOB NOT NULL, Expires INTEGER);
            CREATE INDEX IF NOT EXISTS ChatStaged ON ChatFiles(Owner,Expires);
            CREATE TABLE IF NOT EXISTS ChatMessages(
                Id INTEGER PRIMARY KEY AUTOINCREMENT, Pair TEXT NOT NULL REFERENCES ChatPairs(Id) ON DELETE CASCADE,
                Sender TEXT NOT NULL, Client TEXT NOT NULL, Kind TEXT NOT NULL, Body BLOB, File TEXT,
                Bytes INTEGER NOT NULL, Sent INTEGER NOT NULL, Recalled INTEGER,
                HideA INTEGER NOT NULL DEFAULT 0, HideB INTEGER NOT NULL DEFAULT 0,
                UNIQUE(Pair,Sender,Client), UNIQUE(File));
            CREATE INDEX IF NOT EXISTS ChatThread ON ChatMessages(Pair,Id);
            CREATE INDEX IF NOT EXISTS ChatBilling ON ChatMessages(Sender,Bytes);
            CREATE TABLE IF NOT EXISTS ChatEvents(
                Id INTEGER PRIMARY KEY AUTOINCREMENT, Owner TEXT REFERENCES AspNetUsers(Id) ON DELETE CASCADE,
                Kind TEXT NOT NULL, Peer TEXT, Pair TEXT, Message INTEGER, Point INTEGER, Stamp INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS ChatStream ON ChatEvents(Owner,Id);
            CREATE TRIGGER IF NOT EXISTS ChatErase BEFORE DELETE ON AspNetUsers BEGIN
                INSERT INTO ChatEvents(Owner,Kind,Peer,Pair,Stamp)
                    SELECT u.Id,'closed',OLD.Id,p.Id,unixepoch() FROM ChatPairs p JOIN AspNetUsers u
                    ON u.Id=CASE WHEN p.A=OLD.Id THEN p.B ELSE p.A END WHERE OLD.Id IN (p.A,p.B);
                INSERT INTO ChatEvents(Owner,Kind,Peer,Stamp)
                    SELECT CASE WHEN Sender=OLD.Id THEN Recipient ELSE Sender END,'closed',OLD.Id,unixepoch()
                    FROM ChatRequests WHERE State='pending' AND OLD.Id IN (Sender,Recipient);
                UPDATE ChatPairs SET Friendship=NULL WHERE OLD.Id IN (A,B);
                UPDATE ChatMessages SET Body=NULL,File=NULL,Bytes=0,Recalled=coalesce(Recalled,unixepoch()) WHERE Sender=OLD.Id;
                UPDATE ChatMessages SET HideA=1 WHERE Pair IN (SELECT Id FROM ChatPairs WHERE A=OLD.Id);
                UPDATE ChatMessages SET HideB=1 WHERE Pair IN (SELECT Id FROM ChatPairs WHERE B=OLD.Id);
                DELETE FROM ChatFiles WHERE Id IN (SELECT File FROM ChatMessages WHERE HideA=1 AND HideB=1
                    AND Pair IN (SELECT Id FROM ChatPairs WHERE OLD.Id IN (A,B)));
                UPDATE ChatMessages SET Body=NULL, File=NULL, Bytes=0 WHERE HideA=1 AND HideB=1
                    AND Pair IN (SELECT Id FROM ChatPairs WHERE OLD.Id IN (A,B));
                DELETE FROM ChatPairs WHERE (A=OLD.Id AND NOT EXISTS(SELECT 1 FROM AspNetUsers WHERE Id=B))
                    OR (B=OLD.Id AND NOT EXISTS(SELECT 1 FROM AspNetUsers WHERE Id=A));
            END;
            CREATE TRIGGER IF NOT EXISTS ChatAvatarNew AFTER INSERT ON Documents WHEN NEW.Kind='profile' BEGIN
                INSERT INTO ChatEvents(Owner,Kind,Peer,Stamp) VALUES(NEW.Owner,'profile',NEW.Owner,unixepoch());
            END;
            CREATE TRIGGER IF NOT EXISTS ChatAvatarChanged AFTER UPDATE ON Documents WHEN NEW.Kind='profile' BEGIN
                INSERT INTO ChatEvents(Owner,Kind,Peer,Stamp) VALUES(NEW.Owner,'profile',NEW.Owner,unixepoch());
            END;
            CREATE TRIGGER IF NOT EXISTS ChatProfileBroadcast AFTER INSERT ON ChatEvents
            WHEN NEW.Kind='profile' AND NEW.Owner=NEW.Peer BEGIN
                INSERT INTO ChatEvents(Owner,Kind,Peer,Stamp)
                    SELECT CASE WHEN A=NEW.Owner THEN B ELSE A END,'profile',NEW.Owner,NEW.Stamp
                    FROM ChatPairs WHERE Friendship IS NOT NULL AND NEW.Owner IN (A,B);
            END;
            """);
        if (!db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('ChatProfiles')").Contains("ShareEmail"))
            db.Database.ExecuteSqlRaw("ALTER TABLE ChatProfiles ADD COLUMN ShareEmail INTEGER NOT NULL DEFAULT 0");
        if (!db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('ChatEvents')").Contains("ExceptDevice"))
            db.Database.ExecuteSqlRaw("ALTER TABLE ChatEvents ADD COLUMN ExceptDevice TEXT");
        tx.Commit();
    }
}
