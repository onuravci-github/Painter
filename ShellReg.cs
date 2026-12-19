using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Painter;

/// <summary>
/// Adds Painter to the Explorer right-click menu of image files ("Edit with Painter", "Resize with Painter"),
/// to the "Open with" list, and opens project files (.painter, and the old .resim).
/// Only writes to this user's registry (HKCU), no admin rights needed.
/// It runs only when asked: the installer calls "Painter.exe --register" after installing and
/// "Painter.exe --unregister" before uninstalling. A normal start never touches the registry.
/// Every key and value it creates carries the Creaps.Painter name, so removal is exact.
/// </summary>
public static class ShellReg
{
    public static readonly string[] Images = { ".png", ".jpg", ".jpeg", ".jfif", ".webp", ".bmp", ".gif", ".tif", ".tiff" };
    public const string ImgProg = "Creaps.Painter.Image", ProjProg = "Creaps.Painter.Project";
    public const string VerbEdit = "Creaps.Painter.Edit", VerbResize = "Creaps.Painter.Resize";
    public const string ExeName = "Painter.exe";
    /// <summary>Project file extensions that open in Painter: .painter and the old Ressam .resim.</summary>
    public static readonly string[] ProjExts = { ".painter", ".resim" };
    const string PrevDefault = "Creaps.Painter.PrevDefault";

    /// <summary>Value (under the project ProgID) that remembers an extension's previous default program.
    /// .resim keeps the original value name, so installs made before .painter existed are restored correctly.</summary>
    static string PrevDefaultName(string ext) => ext == ".resim" ? PrevDefault : PrevDefault + ext;

    /// <summary>Registry branch that holds the classes. Tests point it somewhere harmless (e.g. Software\Creaps\PainterTest\Classes).</summary>
    public static string ClassesPath = @"Software\Classes";

    [DllImport("shell32.dll")] static extern void SHChangeNotify(int eventId, uint flags, IntPtr a, IntPtr b);

    /// <summary>Why registering is refused for this exe (null = allowed).</summary>
    public static string Refuse(string exe)
    {
        if (string.IsNullOrEmpty(exe)) return "no exe path";
        // only the real Painter.exe registers: not PowerShell/dotnet hosting the code, not a dev build in bin\
        if (!string.Equals(Path.GetFileName(exe), ExeName, StringComparison.OrdinalIgnoreCase)) return "not " + ExeName;
        var norm = exe.Replace('/', '\\');
        if (norm.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase) || norm.Contains(@"\bin\Release\", StringComparison.OrdinalIgnoreCase)) return "development build";
        return null;
    }

    public static bool Register(string exe = null)
    {
        exe ??= Environment.ProcessPath;
        if (ClassesPath == @"Software\Classes" && Refuse(exe) != null) return false;
        try
        {
            var dir = Path.GetDirectoryName(exe);
            var ico = Path.Combine(dir, "painter.ico");
            string icon = File.Exists(ico) ? ico : exe;
            string cmd = $"\"{exe}\" \"%1\"";
            string rzCmd = $"\"{exe}\" --resize \"%1\"";
            using var classes = Registry.CurrentUser.CreateSubKey(ClassesPath);

            void Prog(string id, string nameKey)
            {
                using var k = classes.CreateSubKey(id);
                k.SetValue("", Loc.T(nameKey));
                k.SetValue("FriendlyTypeName", Loc.T(nameKey));
                using (var di = k.CreateSubKey("DefaultIcon")) di.SetValue("", icon);
                using (var c = k.CreateSubKey(@"shell\open\command")) c.SetValue("", cmd);
                using (var o = k.CreateSubKey(@"shell\open")) o.SetValue("FriendlyAppName", AppPaths.AppName);
            }
            Prog(ImgProg, "shell.image_type");
            Prog(ProjProg, "shell.project_type");

            foreach (var ext in Images)
            {
                using (var k = classes.CreateSubKey($@"{ext}\OpenWithProgids")) k.SetValue(ImgProg, Array.Empty<byte>(), RegistryValueKind.None);
                // right-click menu on every image type, whatever the default program is
                using (var k = classes.CreateSubKey($@"SystemFileAssociations\{ext}\shell\{VerbEdit}"))
                {
                    k.SetValue("", Loc.T("shell.edit_with"));
                    k.SetValue("Icon", icon);
                    k.SetValue("MultiSelectModel", "Single");
                    using var c = k.CreateSubKey("command"); c.SetValue("", cmd);
                }
                using (var k = classes.CreateSubKey($@"SystemFileAssociations\{ext}\shell\{VerbResize}"))
                {
                    k.SetValue("", Loc.T("shell.resize_with"));
                    k.SetValue("Icon", icon);
                    k.SetValue("MultiSelectModel", "Player");
                    using var c = k.CreateSubKey("command"); c.SetValue("", rzCmd);
                }
            }

            // project files open in Painter; each extension's previous default (e.g. the old Ressam) is remembered and restored on removal
            foreach (var ext in ProjExts)
                using (var k = classes.CreateSubKey(ext))
                {
                    var prev = k.GetValue("") as string;
                    if (!string.IsNullOrEmpty(prev) && prev != ProjProg)
                        using (var pk = classes.CreateSubKey(ProjProg)) pk.SetValue(PrevDefaultName(ext), prev);
                    k.SetValue("", ProjProg);
                    using var o = k.CreateSubKey("OpenWithProgids"); o.SetValue(ProjProg, Array.Empty<byte>(), RegistryValueKind.None);
                }

            // "Open with" list shows the app name
            using (var app = classes.CreateSubKey($@"Applications\{ExeName}"))
            {
                app.SetValue("FriendlyAppName", AppPaths.AppName);
                using (var c = app.CreateSubKey(@"shell\open\command")) c.SetValue("", cmd);
                using (var st = app.CreateSubKey("SupportedTypes")) { foreach (var e in Images.Concat(ProjExts)) st.SetValue(e, ""); }
                using (var di = app.CreateSubKey("DefaultIcon")) di.SetValue("", icon);
            }
            Notify();
            return true;
        }
        catch { return false; }
    }

    /// <summary>Removes everything Register wrote (and only that).</summary>
    public static void Unregister()
    {
        try
        {
            using var classes = Registry.CurrentUser.OpenSubKey(ClassesPath, true);
            if (classes == null) return;
            var prevs = new Dictionary<string, string>();
            using (var pk = classes.OpenSubKey(ProjProg))
                foreach (var ext in ProjExts) prevs[ext] = pk?.GetValue(PrevDefaultName(ext)) as string;

            // only keys we actually emptied are removed; keys that were empty before are left alone
            foreach (var ext in Images)
            {
                if (RemoveValue(classes, $@"{ext}\OpenWithProgids", ImgProg)) { DeleteIfEmpty(classes, $@"{ext}\OpenWithProgids"); DeleteIfEmpty(classes, ext); }
                bool a = RemoveTree(classes, $@"SystemFileAssociations\{ext}\shell\{VerbEdit}");
                bool b = RemoveTree(classes, $@"SystemFileAssociations\{ext}\shell\{VerbResize}");
                if (a || b) { DeleteIfEmpty(classes, $@"SystemFileAssociations\{ext}\shell"); DeleteIfEmpty(classes, $@"SystemFileAssociations\{ext}"); }
            }
            foreach (var ext in ProjExts)
            {
                bool touched = RemoveValue(classes, $@"{ext}\OpenWithProgids", ProjProg);
                using (var k = classes.OpenSubKey(ext, true))
                {
                    if (k != null && k.GetValue("") as string == ProjProg)
                    {
                        if (!string.IsNullOrEmpty(prevs[ext])) k.SetValue("", prevs[ext]);
                        else k.DeleteValue("", false);
                        touched = true;
                    }
                }
                if (touched) { DeleteIfEmpty(classes, $@"{ext}\OpenWithProgids"); DeleteIfEmpty(classes, ext); }
            }
            classes.DeleteSubKeyTree(ImgProg, false);
            classes.DeleteSubKeyTree(ProjProg, false);
            classes.DeleteSubKeyTree($@"Applications\{ExeName}", false);
            Notify();
        }
        catch { }
    }

    static bool RemoveValue(RegistryKey root, string sub, string name)
    {
        using var k = root.OpenSubKey(sub, true);
        if (k == null || !k.GetValueNames().Contains(name)) return false;
        k.DeleteValue(name, false);
        return true;
    }

    static bool RemoveTree(RegistryKey root, string sub)
    {
        using (var k = root.OpenSubKey(sub)) if (k == null) return false;
        root.DeleteSubKeyTree(sub, false);
        return true;
    }

    /// <summary>True if Painter's own entries exist (registered earlier).</summary>
    public static bool IsRegistered()
    {
        using var k = Registry.CurrentUser.OpenSubKey(ClassesPath + "\\" + ImgProg);
        return k != null;
    }

    static void DeleteIfEmpty(RegistryKey root, string sub)
    {
        try
        {
            using (var k = root.OpenSubKey(sub))
            {
                if (k == null || k.SubKeyCount > 0 || k.ValueCount > 0) return;
            }
            root.DeleteSubKey(sub, false);
        }
        catch { }
    }

    static void Notify()
    {
        if (ClassesPath == @"Software\Classes") SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED
    }
}
