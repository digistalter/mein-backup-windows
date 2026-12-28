using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LocalBackup.Core;

public sealed partial class WindowsPc : IPc
{
    public string Name => Environment.MachineName;
    public string UserProfile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public string KnownPath(string kind) => Environment.GetFolderPath(kind switch
    {
        KnownFolder.Desktop => Environment.SpecialFolder.DesktopDirectory,
        KnownFolder.Documents => Environment.SpecialFolder.MyDocuments,
        KnownFolder.Pictures => Environment.SpecialFolder.MyPictures,
        KnownFolder.Videos => Environment.SpecialFolder.MyVideos,
        KnownFolder.Music => Environment.SpecialFolder.MyMusic,
        KnownFolder.Rest => Environment.SpecialFolder.UserProfile,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    }, Environment.SpecialFolderOption.DoNotVerify);

    public IReadOnlyList<DriveEntry> Drives()
    {
        var list = new List<DriveEntry>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType is not (DriveType.Fixed or DriveType.Removable) || !d.IsReady) continue;
                var (disk, usb) = Query(d.Name);
                var kind = d.DriveType == DriveType.Removable ? DriveKind.UsbStick : usb ? DriveKind.External : DriveKind.Internal;
                list.Add(new(d.Name, d.VolumeLabel, kind, d.DriveFormat, d.TotalSize, d.AvailableFreeSpace, disk));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return list;
    }

    public bool HasUnformatted() => DriveInfo.GetDrives().Any(d => d.DriveType is DriveType.Fixed or DriveType.Removable && !d.IsReady
        // 1005: there is a medium, but Windows does not recognise its contents. An empty card reader answers differently.
        && !GetVolumeInformationW(d.Name, 0, 0, 0, 0, 0, new char[1], 0) && Marshal.GetLastPInvokeError() == 1005);

    public DriveEntry? Share(string root)
    {
        if (!WindowsNetwork.Answers(WindowsNetwork.HostOf(root), 2500)) return null;
        try
        {
            if (!Directory.Exists(root) || !GetDiskFreeSpaceExW(root, out var free, out var size, out _)) return null;
            // Listing it shows whether the login is still valid.
            _ = Directory.EnumerateFileSystemEntries(root).Any();
            var format = new char[64];
            var known = GetVolumeInformationW(root, 0, 0, 0, 0, 0, format, format.Length);
            return new(root, Path.GetFileName(root.TrimEnd('\\')), DriveKind.Network, known ? new string(format).Split('\0')[0] : "", size, free, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public int? DiskOf(string path)
    {
        var root = Path.GetPathRoot(path);
        return root is { Length: 3 } ? Query(root).Disk : null;
    }

    private static (int? Disk, bool Usb) Query(string root)
    {
        // Access 0 only asks for device information and needs no administrator rights.
        using var h = CreateFileW(@"\\.\" + root.TrimEnd('\\'), 0, 3, 0, 3, 0, 0);
        if (h.IsInvalid) return (null, false);
        int? disk = null;
        Span<byte> buf = stackalloc byte[256];
        if (DeviceIoControl(h, 0x2D1080, default, 0, buf, buf.Length, out _, 0)) disk = MemoryMarshal.Read<int>(buf[4..]);
        Span<byte> query = stackalloc byte[12];
        query.Clear();
        const int busUsb = 7;
        var usb = DeviceIoControl(h, 0x2D1400, query, query.Length, buf, buf.Length, out var n, 0) && n >= 32 && MemoryMarshal.Read<int>(buf[28..]) == busUsb;
        return (disk, usb);
    }

    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDiskFreeSpaceExW(string folder, out long free, out long size, out long total);

    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeInformationW(string root, nint name, int nameSize, nint serial, nint longest, nint flags, [Out] char[] format, int formatSize);

    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle h, uint code, ReadOnlySpan<byte> input, int inputSize, Span<byte> output, int outputSize, out int returned, nint overlapped);
}
