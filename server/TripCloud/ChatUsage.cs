using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;

namespace TripCloud;

internal sealed class ChatUsage
{
    [JsonIgnore] public string Owner { get; init; } = "";
    public long Texts { get; init; }
    public long Images { get; init; }
    public long TextBytes { get; init; }
    public long ImageBytes { get; init; }
    public long PendingImages { get; init; }
    public long Reserved { get; init; }
    public long Friends { get; init; }
    public long Requests { get; init; }
    public long Hosting { get; init; }
    public long Joined { get; init; }

    // Group before joining: an image moves from staged to billed when sent.
    // Do not read payloads, thumbnails, contact identifiers or conversation contents.
    internal static Task<Dictionary<string, ChatUsage>> Read(Store db, long now, CancellationToken token) =>
        db.Database.SqlQuery<ChatUsage>($"""
            WITH sent AS (
                SELECT Sender,
                    count(*) FILTER (WHERE Kind='text') AS Texts,
                    count(*) FILTER (WHERE Kind='image') AS Images,
                    sum(Bytes) FILTER (WHERE Kind='text') AS TextBytes,
                    sum(Bytes) FILTER (WHERE Kind='image') AS ImageBytes
                FROM ChatMessages WHERE Bytes>0 GROUP BY Sender
            ), staged AS (
                SELECT Owner, count(*) AS PendingImages, sum(Bytes) AS Reserved
                FROM ChatFiles WHERE Expires>{now} GROUP BY Owner
            )
            SELECT u.Id AS Owner, coalesce(m.Texts,0) AS Texts, coalesce(m.Images,0) AS Images,
                coalesce(m.TextBytes,0) AS TextBytes, coalesce(m.ImageBytes,0) AS ImageBytes,
                coalesce(f.PendingImages,0) AS PendingImages, coalesce(f.Reserved,0) AS Reserved,
                (SELECT count(*) FROM ChatPairs WHERE A=u.Id AND Friendship IS NOT NULL) +
                (SELECT count(*) FROM ChatPairs WHERE B=u.Id AND Friendship IS NOT NULL) AS Friends,
                (SELECT count(*) FROM ChatRequests WHERE Recipient=u.Id AND State='pending') AS Requests,
                (SELECT count(*) FROM Shares WHERE Owner=u.Id AND Epoch IS NOT NULL) AS Hosting,
                (SELECT count(*) FROM Shares WHERE Guest=u.Id AND Epoch IS NOT NULL) AS Joined
            FROM AspNetUsers u
            LEFT JOIN sent m ON m.Sender=u.Id
            LEFT JOIN staged f ON f.Owner=u.Id
            """).ToDictionaryAsync(row => row.Owner, token);
}
