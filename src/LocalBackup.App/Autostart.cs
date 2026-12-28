using Windows.ApplicationModel;

namespace LocalBackup.App;

/// <summary>Start with Windows: a StartupTask in the Store version, a Run entry otherwise.</summary>
public static class Autostart
{
    private const string TaskId = "BackupStartup", RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", ValueName = "LocalBackup";
    public const string Argument = "--background";

    /// <returns>False if the user switched it off in Windows; only the user can turn it on again there.</returns>
    public static async Task<bool> EnableAsync()
    {
        try
        {
            if (Native.IsPackaged)
            {
                var task = await StartupTask.GetAsync(TaskId);
                var state = task.State is StartupTaskState.Disabled ? await task.RequestEnableAsync() : task.State;
                return state is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
            }
            using var run = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            run.SetValue(ValueName, $"\"{Environment.ProcessPath}\" {Argument}");
            using var approved = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(ApprovedKey);
            return approved?.GetValue(ValueName) is not byte[] { Length: > 0 } b || (b[0] & 1) == 0;
        }
        catch (Exception e) { App.LogError(e); return true; }
    }

    public static bool StartedByWindows(string[] args)
    {
        if (args.Contains(Argument)) return true;
        try { return Native.IsPackaged && AppInstance.GetActivatedEventArgs()?.Kind == Windows.ApplicationModel.Activation.ActivationKind.StartupTask; }
        catch (Exception e) { App.LogError(e); return false; }
    }
}
