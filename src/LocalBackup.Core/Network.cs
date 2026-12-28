namespace LocalBackup.Core;

/// <param name="Host">How Windows addresses it, for example <c>DXP2800</c> or <c>fritz.box</c></param>
public sealed record NetDevice(string Host, string Name);

public enum LoginResult { Ok, Denied, Unreachable, OtherUser }
/// <summary>NoDates: the device does not keep the date of a file, so every file would look changed every day.</summary>
public enum PlaceResult { Ok, NotFound, ReadOnly, NoDates, ThisPc }

/// <summary>Finds storage in the home network. Replaced in the demo and in tests.</summary>
public interface INetwork
{
    /// <summary>Reports every device once until <paramref name="ct"/> or nothing more answers.</summary>
    Task DiscoverAsync(Action<NetDevice> found, CancellationToken ct);
    /// <summary>Windows keeps the login, so it also works after a restart. The app stores no password.</summary>
    Task<LoginResult> LoginAsync(string host, string user, string password);
    Task<bool> IsThereAsync(string host);
    /// <summary>Folders that can be opened with the current login: all of them, or only <paramref name="folder"/>.</summary>
    Task<IReadOnlyList<DriveEntry>> FoldersAsync(string host, string? folder = null);
    /// <summary>Tries out what a backup needs: writing, renaming, keeping dates and deleting.</summary>
    Task<PlaceResult> TryOutAsync(string root);
}
