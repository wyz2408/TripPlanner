using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace TripCloud;

// The data key lives outside the database. Bind each ciphertext to its account,
// object, revision and retention state to prevent accidental record substitution.
public sealed class Vault(byte[] key, string folder)
{
    private const int NonceSize = 12;
    private const int TagSize = 16;

    public bool HasRoom(int bytes) =>
        new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace > 1_073_741_824L + 4L * bytes;

    public void VerifyKey(Store db)
    {
        db.Database.ExecuteSqlRaw("CREATE TABLE IF NOT EXISTS KeyCheck (Id INTEGER PRIMARY KEY, Fingerprint TEXT NOT NULL)");
        var fingerprint = Convert.ToHexString(HMACSHA256.HashData(key, "TripCloud key check v1"u8));
        db.Database.ExecuteSqlInterpolated($"INSERT OR IGNORE INTO KeyCheck VALUES (1, {fingerprint})");
        if (db.Database.SqlQueryRaw<string>("SELECT Fingerprint AS Value FROM KeyCheck WHERE Id=1").Single() != fingerprint)
            throw new InvalidOperationException("Storage key does not match this database.");
    }

    private static byte[] Context(Document doc) =>
        Encoding.UTF8.GetBytes(FormattableString.Invariant($"v1/{doc.Owner}/{doc.Kind}/{doc.Key}/{doc.Revision}/{doc.Expires}"));

    public byte[] Seal(Document doc, ReadOnlySpan<byte> body)
    {
        using var cipher = new AesGcm(key, TagSize);
        var buffer = new byte[NonceSize + TagSize + body.Length];
        var nonce = buffer.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        cipher.Encrypt(nonce, body, buffer.AsSpan(NonceSize + TagSize), buffer.AsSpan(NonceSize, TagSize), Context(doc));
        return buffer;
    }

    public byte[] Open(Document doc)
    {
        using var cipher = new AesGcm(key, TagSize);
        var buffer = doc.Payload.AsSpan();
        var data = new byte[buffer.Length - NonceSize - TagSize];
        cipher.Decrypt(buffer[..NonceSize], buffer[(NonceSize + TagSize)..], buffer.Slice(NonceSize, TagSize), data, Context(doc));
        return data;
    }
}
