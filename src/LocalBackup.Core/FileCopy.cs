using System.Security.Cryptography;

namespace LocalBackup.Core;

public enum CopyResult { Ok, InUse, Changed, SourceError, Damaged }

/// <summary>Problem on the receiving side, as opposed to an unreadable source file.</summary>
public sealed class TargetException(Exception inner) : IOException(inner.Message, inner)
{
    public bool DiskFull => (InnerException!.HResult & 0xFFFF) is 112 or 39;
}

public static class FileCopy
{
    public const string TempPrefix = "~lb-";
    private const int Size = 1 << 20;
    [ThreadStatic] private static byte[]? _buffer, _pinned;

    /// <summary>Lets the tests damage a file after it was written.</summary>
    internal static Action<string>? BeforeCheck { get; set; }

    /// <summary>Copies into a temporary file, reads it back from the drive and compares. The caller moves it into place, so no half written file is ever visible.</summary>
    public static CopyResult ToTemp(string source, string temp, CancellationToken ct, Action<int>? copied = null)
    {
        FileStream input;
        DateTime modified, created;
        long length;
        try
        {
            input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
            length = input.Length;
            modified = File.GetLastWriteTimeUtc(source);
            created = File.GetCreationTimeUtc(source);
        }
        // The last two: a file called "nul" leads to a device, and dates beyond the year 9999.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { return IsSharing(e) ? CopyResult.InUse : CopyResult.SourceError; }

        var ok = false;
        try
        {
            using (input)
            {
                var buffer = _buffer ??= new byte[Size];
                long total = 0;
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using (var output = Target(() => new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1)))
                {
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        int n;
                        try { n = input.Read(buffer); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return IsSharing(e) ? CopyResult.InUse : CopyResult.SourceError; }
                        if (n == 0) break;
                        Target(() => { output.Write(buffer, 0, n); return 0; });
                        hash.AppendData(buffer, 0, n);
                        total += n;
                        // The second half is reading it back.
                        copied?.Invoke(n / 2);
                    }
                    // Without this, pulling the drive could leave a file of the right size but without its content.
                    Target(() => { output.Flush(true); return 0; });
                }
                try { if (total != length || new FileInfo(source) is not { Exists: true } now || now.Length != length || now.LastWriteTimeUtc != modified) return CopyResult.Changed; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return CopyResult.SourceError; }
                BeforeCheck?.Invoke(temp);
                if (!Target(() => HashOf(temp, true, ct, n => copied?.Invoke(n / 2))).AsSpan().SequenceEqual(hash.GetHashAndReset())) return CopyResult.Damaged;
            }
            // Not every device in the network keeps it, and nothing depends on it.
            try { File.SetCreationTimeUtc(temp, created); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            Target(() =>
            {
                try { File.SetLastWriteTimeUtc(temp, modified); }
                catch (Exception e) when (e is IOException or ArgumentException) { }
                // Some old dates are refused, others silently ignored.
                if (!Near(File.GetLastWriteTimeUtc(temp), modified)) File.SetLastWriteTimeUtc(temp, Storable(modified));
                return 0;
            });
            ok = true;
            return CopyResult.Ok;
        }
        finally { if (!ok) TryDelete(temp); }
    }

    /// <summary>Checksum of a file. With <paramref name="direct"/> it comes from the drive itself and not from the memory of Windows.</summary>
    public static byte[] HashOf(string path, bool direct, CancellationToken ct, Action<int>? read = null)
    {
        try { return Read(path, direct, ct, read); }
        // Some network devices do not offer it.
        catch (IOException e) when (direct && (e.HResult & 0xFFFF) is (1 or 50 or 87)) { return Read(path, false, ct, read); }
    }

    private static byte[] Read(string path, bool direct, CancellationToken ct, Action<int>? read)
    {
        const FileOptions noBuffering = (FileOptions)0x20000000;
        const int page = 4096;
        // Reading past the cache needs a buffer that starts at a page.
        var memory = _pinned ??= GC.AllocateUninitializedArray<byte>(Size + page, true);
        int start;
        unsafe { fixed (byte* p = memory) start = (int)((page - (nint)p % page) % page); }
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, direct ? noBuffering : FileOptions.SequentialScan);
        for (long at = 0; ;)
        {
            ct.ThrowIfCancellationRequested();
            var n = RandomAccess.Read(file, memory.AsSpan(start, Size), at);
            hash.AppendData(memory, start, n);
            read?.Invoke(n);
            at += n;
            // Only the end of the file is not a multiple of a page.
            if (n == 0 || n % page != 0) return hash.GetHashAndReset();
        }
    }

    /// <summary>FAT and exFAT know no dates before 1980.</summary>
    internal static DateTime Storable(DateTime t) => t < Oldest ? Oldest : t > Newest ? Newest : t;
    private static readonly DateTime Oldest = new(1980, 1, 2, 0, 0, 0, DateTimeKind.Utc), Newest = new(2107, 12, 30, 0, 0, 0, DateTimeKind.Utc);

    public static bool Near(DateTime a, DateTime b) => Math.Abs((a - b).TotalSeconds) <= 2;

    /// <summary>Same size and date. FAT stores local time, so there a clock change shifts every file by an hour.</summary>
    public static bool Same(FileMeta a, FileMeta b, bool fat) =>
        a.Size == b.Size && (Near(a.ModifiedUtc, b.ModifiedUtc) || Near(Storable(a.ModifiedUtc), b.ModifiedUtc) || (fat && Math.Abs(Math.Abs((a.ModifiedUtc - b.ModifiedUtc).TotalSeconds) - 3600) <= 2));

    public static void TryDelete(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal static T Target<T>(Func<T> action)
    {
        try { return action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { throw e as TargetException ?? new TargetException(e); }
    }

    private static bool IsSharing(Exception e) => (e.HResult & 0xFFFF) is 32 or 33;
}
