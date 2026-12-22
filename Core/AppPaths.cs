namespace Painter;

/// <summary>
/// Where Painter keeps its files.
///  • settings/data: %APPDATA%\Creaps\Painter
///  • cache, recovery, AI models: %LOCALAPPDATA%\Creaps\Painter
///  • on a Mac all of it: ~/Library/Application Support/Creaps/Painter
/// If CREAPS_DATA_DIR is set (tests), everything goes there and nothing is migrated.
/// On first start the old Ressam folders are copied (never moved or deleted).
/// </summary>
public static class AppPaths
{
    public const string AppId = "Creaps.Painter";
    public const string AppName = "Painter";

    static readonly string Override = Environment.GetEnvironmentVariable("CREAPS_DATA_DIR") is string s && s.Trim().Length > 0 ? s.Trim() : null;
    public static bool IsTestData => Override != null;

#if MAC
    static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "Creaps", AppName);
    public static string Data => Override ?? Home;
    public static string Local => Override != null ? Path.Combine(Override, "local") : Home;
#else
    public static string Data => Override ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Creaps", AppName);
    public static string Local => Override != null ? Path.Combine(Override, "local") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Creaps", AppName);
#endif
    public static string Models => Path.Combine(Local, "models");
    public static string Recovery => Path.Combine(Local, "Recovery");
    public static string SettingsFile => Path.Combine(Data, "settings.json");

    static bool migrated;

    /// <summary>Copies the old Ressam / Resim settings once, if the new folder does not exist yet.</summary>
    public static void Migrate()
    {
        if (migrated) return;
        migrated = true;
        if (Override != null) return;
        try
        {
            if (!Directory.Exists(Data))
            {
                var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                // legacy folder names of the old Turkish app (Ressam / Resim): kept to migrate old data
                var old = new[] { Path.Combine(roaming, "Ressam"), Path.Combine(roaming, "Resim") }.FirstOrDefault(Directory.Exists);
                if (old != null) CopyDir(old, Data);
            }
            // old settings file name (legacy Ressam constant, kept to migrate old data)
            var oldFile = Path.Combine(Data, "ayarlar.json");
            if (!File.Exists(SettingsFile) && File.Exists(oldFile)) File.Copy(oldFile, SettingsFile);
        }
        catch { }
        try
        {
            if (!Directory.Exists(Recovery))
            {
                // legacy Ressam recovery folder ("Kurtarma") and file ("kurtarma.resim"): kept to migrate old data
                var oldRec = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ressam", "Kurtarma");
                if (Directory.Exists(oldRec) && Directory.EnumerateFileSystemEntries(oldRec).Any()) CopyDir(oldRec, Recovery);
            }
            var oldRecFile = Path.Combine(Recovery, "kurtarma.resim");
            var newRecFile = Path.Combine(Recovery, "recovery.resim");
            if (File.Exists(oldRecFile) && !File.Exists(newRecFile)) File.Move(oldRecFile, newRecFile);
        }
        catch { }
    }

    static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), false);
        foreach (var d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
    }
}
