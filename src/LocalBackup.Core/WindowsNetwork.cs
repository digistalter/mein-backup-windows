using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace LocalBackup.Core;

public sealed partial class WindowsNetwork(IPc pc) : INetwork
{
    /// <summary>The port of Windows file sharing.</summary>
    private const int Smb = 445;

    public static string HostOf(string root) => root.TrimStart('\\').Split('\\')[0];

    /// <summary>Asks first, because Windows itself waits up to a minute for a device that is off.</summary>
    public static bool Answers(string host, int milliseconds)
    {
        using var stop = new CancellationTokenSource(milliseconds);
        return AnswersAsync(host, stop.Token).GetAwaiter().GetResult();
    }

    private static async Task<bool> AnswersAsync(string host, CancellationToken ct)
    {
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(host, Smb, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or ArgumentException) { return false; }
    }

    // ---- Searching

    /// <summary>
    /// Asks the network who offers folders, the way Windows and Apple devices do it, and looks at the router and at
    /// devices this PC knows already. It does not try out all addresses, which would be rude in a foreign network.
    /// </summary>
    public async Task DiscoverAsync(Action<NetDevice> found, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(TimeSpan.FromSeconds(9));
        var seen = new HashSet<IPAddress>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var work = new List<Task>();
        var own = new HashSet<IPAddress>();
        var routers = new HashSet<IPAddress>();
        var links = new List<(IPAddress Address, uint Net, uint Mask)>();
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp)))
            {
                var p = n.GetIPProperties();
                foreach (var a in p.UnicastAddresses) own.Add(a.Address);
                var gates = p.GatewayAddresses.Select(g => g.Address).Where(g => g.AddressFamily == AddressFamily.InterNetwork && IsHome(g)).ToList();
                if (gates.Count == 0) continue;
                routers.UnionWith(gates);
                foreach (var a in p.UnicastAddresses.Where(a => IsHome(a.Address))) links.Add((a.Address, Number(a.Address) & Number(a.IPv4Mask), Number(a.IPv4Mask)));
            }
        }
        catch (NetworkInformationException) { return; }

        void Look(IPAddress ip)
        {
            lock (work)
            {
                if (own.Contains(ip) || !links.Any(l => (Number(ip) & l.Mask) == l.Net) || seen.Count > 100 || !seen.Add(ip)) return;
                work.Add(LookAsync(ip));
            }
        }
        async Task LookAsync(IPAddress ip)
        {
            using var quick = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            quick.CancelAfter(2000);
            if (!await AnswersAsync(ip.ToString(), quick.Token).ConfigureAwait(false)) return;
            var device = await NameAsync(ip, routers.Contains(ip)).ConfigureAwait(false);
            lock (names) if (!names.Add(device.Host)) return;
            if (!ct.IsCancellationRequested) found(device);
        }

        foreach (var ip in routers) Look(ip);
        foreach (var ip in Neighbours()) Look(ip);
        await Task.WhenAll(links.Select(l => AskAsync(l.Address, Look, stop.Token))).ConfigureAwait(false);
        Task[] all;
        lock (work) all = [.. work];
        await Task.WhenAll(all).ConfigureAwait(false);
    }

    private static bool IsHome(IPAddress a) => a.AddressFamily == AddressFamily.InterNetwork && a.GetAddressBytes() is var b && (b[0] == 10 || b[0] == 172 && b[1] is >= 16 and < 32 || b[0] == 192 && b[1] == 168);
    private static uint Number(IPAddress a) => a.AddressFamily == AddressFamily.InterNetwork ? BitConverter.ToUInt32(a.GetAddressBytes()) : 0;

    private static async Task<NetDevice> NameAsync(IPAddress ip, bool router)
    {
        var name = "";
        try { name = (await Dns.GetHostEntryAsync(ip.ToString()).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false)).HostName; }
        catch (Exception e) when (e is SocketException or TimeoutException or ArgumentException) { }
        if (router && name.Contains("fritz", StringComparison.OrdinalIgnoreCase)) return new(await LeadsToAsync("fritz.box", ip).ConfigureAwait(false) ? "fritz.box" : ip.ToString(), "FRITZ!Box");
        if (name.Length == 0 || IPAddress.TryParse(name, out _)) return new(ip.ToString(), ip.ToString());
        // The address of a device may change, its name does not. But the name has to lead back to it.
        var label = name.Split('.')[0];
        foreach (var n in new[] { label, name, label + ".local" }) if (await LeadsToAsync(n, ip).ConfigureAwait(false)) return new(n, label);
        return new(ip.ToString(), label);
    }

    private static async Task<bool> LeadsToAsync(string name, IPAddress ip)
    {
        try { return (await Dns.GetHostAddressesAsync(name).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false)).Contains(ip); }
        catch (Exception e) when (e is SocketException or TimeoutException or ArgumentException) { return false; }
    }

    private static async Task AskAsync(IPAddress from, Action<IPAddress> answer, CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient(new IPEndPoint(from, 0));
            // Devices that are gone would otherwise end the waiting with an error.
            udp.Client.IOControl(unchecked((int)0x9800000C), [0], null);
            byte[] bonjour = [0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 4, .. "_smb"u8, 4, .. "_tcp"u8, 5, .. "local"u8, 0, 0, 12, 0, 1];
            var windows = Encoding.UTF8.GetBytes($"""<?xml version="1.0" encoding="utf-8"?><soap:Envelope xmlns:soap="http://www.w3.org/2003/05/soap-envelope" xmlns:wsa="http://schemas.xmlsoap.org/ws/2004/08/addressing" xmlns:wsd="http://schemas.xmlsoap.org/ws/2005/04/discovery"><soap:Header><wsa:To>urn:schemas-xmlsoap-org:ws:2005:04:discovery</wsa:To><wsa:Action>http://schemas.xmlsoap.org/ws/2005/04/discovery/Probe</wsa:Action><wsa:MessageID>urn:uuid:{Guid.NewGuid()}</wsa:MessageID></soap:Header><soap:Body><wsd:Probe /></soap:Body></soap:Envelope>""");
            var listen = Task.Run(async () => { while (true) answer((await udp.ReceiveAsync(ct).ConfigureAwait(false)).RemoteEndPoint.Address); }, CancellationToken.None);
            // Datagrams get lost, so ask more than once.
            for (var i = 0; i < 3 && !ct.IsCancellationRequested; i++)
            {
                await udp.SendAsync(bonjour, new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353), ct).ConfigureAwait(false);
                await udp.SendAsync(windows, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 3702), ct).ConfigureAwait(false);
                await Task.Delay(1200, ct).ConfigureAwait(false);
            }
            await listen.ConfigureAwait(false);
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException) { }
    }

    /// <summary>Devices this PC has talked to lately.</summary>
    private static List<IPAddress> Neighbours()
    {
        const int row = 24;
        var size = 0;
        if (GetIpNetTable(null, ref size, false) != 122 || size == 0) return [];
        var table = new byte[size += 10 * row];
        if (GetIpNetTable(table, ref size, false) != 0) return [];
        var list = new List<IPAddress>();
        for (var i = 0; i < BitConverter.ToInt32(table) && 4 + (i + 1) * row <= table.Length; i++)
        {
            var at = 4 + i * row;
            // Dynamic entries only; the fixed ones are broadcasts.
            if (BitConverter.ToInt32(table, at + 20) == 3) list.Add(new IPAddress(table.AsSpan(at + 16, 4)));
        }
        return list;
    }

    // ---- Connecting

    public Task<LoginResult> LoginAsync(string host, string user, string password) => Task.Run(() =>
    {
        if (!Answers(host, 5000)) return LoginResult.Unreachable;
        var where = new NetResource { Remote = Marshal.StringToHGlobalUni($@"\\{host}\IPC$") };
        try
        {
            var error = WNetAddConnection2W(where, password, user, 0);
            // Windows allows only one user per device. A connection without a name may just be left over from the search.
            if (error == 1219) { _ = WNetCancelConnection2W($@"\\{host}\IPC$", 0, true); error = WNetAddConnection2W(where, password, user, 0); }
            if (error == 1219) return LoginResult.OtherUser;
            if (error != 0) return error is 53 or 64 or 67 or 121 or 1231 ? LoginResult.Unreachable : LoginResult.Denied;
        }
        finally { Marshal.FreeHGlobal(where.Remote); }
        Remember(host, user, password);
        return LoginResult.Ok;
    });

    /// <summary>Puts the login where Windows itself keeps it, encrypted for this user.</summary>
    private static unsafe void Remember(string host, string user, string password)
    {
        fixed (char* h = host, u = user, p = password)
        {
            var c = new Credential { Type = 2, Target = (nint)h, BlobSize = password.Length * 2, Blob = (nint)p, Persist = 2, User = (nint)u };
            _ = CredWriteW(c, 0);
        }
    }

    public Task<bool> IsThereAsync(string host) => Task.Run(() => Answers(host, 5000));

    public Task<IReadOnlyList<DriveEntry>> FoldersAsync(string host, string? folder = null) => Task.Run<IReadOnlyList<DriveEntry>>(() =>
    {
        var list = new List<DriveEntry>();
        if (folder is not null)
        {
            if (pc.Share($@"\\{host}\{folder.Trim('\\')}\") is { } only) list.Add(only);
            return list;
        }
        if (!Answers(host, 5000)) return list;
        foreach (var name in Shares(host))
        {
            var root = $@"\\{host}\{name}\";
            if (pc.Share(root) is not { } d) continue;
            list.Add(d);
            // A FRITZ!Box shows sticks and disks as folders of its only share. They have a size of their own.
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root).Take(40))
                    if (pc.Share(dir + "\\") is { } inner && inner.Size != d.Size) list.Add(inner);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return list;
    });

    private static unsafe List<string> Shares(string host)
    {
        var list = new List<string>();
        var resume = 0;
        if (NetShareEnum(@"\\" + host, 1, out var buffer, -1, out var count, out _, ref resume) is not (0 or 234)) return list;
        try
        {
            var rows = new ReadOnlySpan<ShareInfo>((void*)buffer, count);
            foreach (var r in rows)
                // Only folders, without printers and the hidden shares of Windows.
                if (r.Type == 0 && Marshal.PtrToStringUni(r.Name) is { Length: > 0 } n && !n.EndsWith('$')) list.Add(n);
        }
        finally { _ = NetApiBufferFree(buffer); }
        return list;
    }

    public Task<PlaceResult> TryOutAsync(string root) => Task.Run(() =>
    {
        try { if (IsThisPc(HostOf(root))) return PlaceResult.ThisPc; }
        catch (SocketException) { return PlaceResult.NotFound; }
        return pc.Share(root) is null ? PlaceResult.NotFound : TryOut(root);
    });

    private static bool IsThisPc(string host) => Dns.GetHostAddresses(host) is var a && (a.Any(IPAddress.IsLoopback) || a.Intersect(Dns.GetHostAddresses("")).Any());

    public static PlaceResult TryOut(string root)
    {
        string one = Path.Combine(root, FileCopy.TempPrefix + Guid.NewGuid().ToString("N")), two = one + "-2";
        try
        {
            var date = new DateTime(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc);
            File.WriteAllText(one, "Mein Backup");
            File.SetLastWriteTimeUtc(one, date);
            File.Move(one, two);
            if (File.ReadAllText(two) != "Mein Backup") return PlaceResult.ReadOnly;
            return FileCopy.Near(File.GetLastWriteTimeUtc(two), date) ? PlaceResult.Ok : PlaceResult.NoDates;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return PlaceResult.ReadOnly; }
        finally { FileCopy.TryDelete(one); FileCopy.TryDelete(two); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct NetResource { public int Scope, Type, Display, Usage; public nint Local, Remote, Comment, Provider; }
    [StructLayout(LayoutKind.Sequential)] private struct ShareInfo { public nint Name; public uint Type; public nint Remark; }
    [StructLayout(LayoutKind.Sequential)] private struct Credential { public int Flags, Type; public nint Target, Comment; public long Written; public int BlobSize; public nint Blob; public int Persist, Attributes; public nint AttributeList, Alias, User; }

    [LibraryImport("mpr", StringMarshalling = StringMarshalling.Utf16)] private static partial int WNetAddConnection2W(in NetResource where, string password, string user, int flags);
    [LibraryImport("mpr", StringMarshalling = StringMarshalling.Utf16)] private static partial int WNetCancelConnection2W(string name, int flags, [MarshalAs(UnmanagedType.Bool)] bool force);
    [LibraryImport("advapi32", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool CredWriteW(in Credential c, int flags);
    [LibraryImport("netapi32", StringMarshalling = StringMarshalling.Utf16)] private static partial int NetShareEnum(string server, int level, out nint buffer, int max, out int read, out int total, ref int resume);
    [LibraryImport("netapi32")] private static partial int NetApiBufferFree(nint buffer);
    [LibraryImport("iphlpapi")] private static partial int GetIpNetTable([Out] byte[]? table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order);
}
