namespace LocalBackup.Core;

/// <summary>The few texts of the core that people see. The app plugs in its translation.</summary>
public static class Words
{
    public static Func<string, string> Translate { get; set; } = s => s;
    /// <summary>Decides how the folders inside a new backup are named.</summary>
    public static bool German { get; set; } = true;
    internal static string T(string german) => Translate(german);
}
