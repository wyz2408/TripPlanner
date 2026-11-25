namespace Trip.Core;

// Finishing an atomic write: the temporary file replaces (or becomes) the target. Antivirus, cloud sync and
// search indexing briefly hold freshly written files open, so the swap can fail with a sharing violation;
// like editors and Office, retry a few times with a short backoff (about 0.8 s in total) before failing.
public static class SafeFile
{
    const int Attempts = 6;
    static int Wait(int attempt) => 25 << attempt;
    static void Swap(string temp, string target) { if (File.Exists(target)) File.Replace(temp, target, null); else File.Move(temp, target); }
    static bool Transient(Exception e, int attempt) => attempt < Attempts - 1 && e is IOException or UnauthorizedAccessException;
    public static void Commit(string temp, string target)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { Swap(temp, target); return; }
            catch (Exception e) when (Transient(e, attempt)) { Thread.Sleep(Wait(attempt)); }
        }
    }
    public static async Task CommitAsync(string temp, string target)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { Swap(temp, target); return; }
            catch (Exception e) when (Transient(e, attempt)) { await Task.Delay(Wait(attempt)); }
        }
    }
}
