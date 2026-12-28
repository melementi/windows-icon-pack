// Right-click "Folder color" and "Change icon..." entries for the Icon Pack.
// FolderColor.exe install | uninstall | <Color|reset> <folder> | icon <folder|shortcut> | set <file|default> <index> <folder|shortcut>
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

static class FolderColor
{
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    static readonly string[] Colors = { "Yellow", "Orange", "Red", "Pink", "Purple", "Blue",
                                        "Teal", "Green", "Brown", "Gray", "White", "Black" };
    const string Key = @"Software\Classes\Directory\shell\IconPackFolderColor";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Settings
    {
        public uint dwSize, dwMask;
        public IntPtr pvid;
        public string pszWebViewTemplate; public uint cchWebViewTemplate;
        public string pszWebViewTemplateVersion;
        public string pszInfoTip; public uint cchInfoTip;
        public IntPtr pclsid; public uint dwFlags;
        public string pszIconFile; public uint cchIconFile; public int iIconIndex;
        public string pszLogo; public uint cchLogo;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHGetSetFolderCustomSettings(ref Settings s, string path, uint readWrite);

    static readonly string[] IconKeys = { @"Software\Classes\Directory\shell\IconPackChangeIcon",
                                          @"Software\Classes\lnkfile\shell\IconPackChangeIcon" };

    [DllImport("shell32.dll", EntryPoint = "#62", CharSet = CharSet.Unicode)]
    public static extern int PickIconDlg(IntPtr owner, StringBuilder path, uint size, ref int index);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetPrivateProfileString(string section, string key, string def, StringBuilder value, int size, string file);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool WritePrivateProfileString(string section, string key, string value, string file);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern void SHChangeNotify(int eventId, uint flags, string item1, IntPtr item2);

    static string Pack { get { return Path.GetDirectoryName(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\')); } }

    [STAThread]
    static int Main(string[] a)
    {
        try
        {
            if (a.Length == 1 && a[0] == "install") Install();
            else if (a.Length == 1 && a[0] == "uninstall") Uninstall();
            else if (a.Length == 2 && a[0] == "icon") Application.Run(Picker(a[1]));
            else if (a.Length == 4 && a[0] == "set") SetIcon(a[3], a[1] == "default" ? null : a[1], int.Parse(a[2]));
            else if (a.Length == 2) Apply(a[0], a[1]);
            else return 2;
            return 0;
        }
        catch (Exception e) { MessageBox.Show(e.Message, "Folder color"); return 1; }
    }

    static void Uninstall()
    {
        Registry.CurrentUser.DeleteSubKeyTree(Key, false);
        foreach (var k in IconKeys) Registry.CurrentUser.DeleteSubKeyTree(k, false);
    }

    static void Install()
    {
        Uninstall();
        foreach (var k in IconKeys)
            using (var v = Registry.CurrentUser.CreateSubKey(k))
            {
                v.SetValue("MUIVerb", "Change icon...");
                v.SetValue("Icon", Plain("Purple"));
                using (var c = v.CreateSubKey("command"))
                    c.SetValue("", "\"" + Application.ExecutablePath + "\" icon \"%1\"");
            }
        using (var menu = Registry.CurrentUser.CreateSubKey(Key))
        {
            menu.SetValue("MUIVerb", "Folder color");
            menu.SetValue("Icon", Plain("Blue"));
            menu.SetValue("SubCommands", "");
            for (int i = 0; i < Colors.Length; i++)
                Verb(menu, i, Colors[i], Colors[i], Plain(Colors[i]));
            Verb(menu, Colors.Length, "Reset to default", "reset", null);
        }
    }

    static void Verb(RegistryKey menu, int order, string label, string arg, string icon)
    {
        using (var v = menu.CreateSubKey(@"shell\" + order.ToString("00")))
        {
            v.SetValue("MUIVerb", label);
            if (icon != null) v.SetValue("Icon", icon);
            using (var c = v.CreateSubKey("command"))
                c.SetValue("", "\"" + Application.ExecutablePath + "\" " + arg + " \"%1\"");
        }
    }

    static string Plain(string color) { return Path.Combine(Pack, @"1 Win11 Folders\Plain colors\" + color + ".ico"); }

    static void Apply(string color, string folder)
    {
        string icon = null; int index = 0;
        if (color != "reset")
        {
            if (Array.IndexOf(Colors, color) < 0) throw new ArgumentException("Unknown color: " + color);
            icon = Plain(color);
            KeepSymbol(folder, color, ref icon, ref index);
            if (!File.Exists(icon)) throw new FileNotFoundException("Icon not found: " + icon);
        }
        SetIcon(folder, icon, index);
    }

    // The icon a folder had before the pack first touched it (Documents, Pictures and so on have their own)
    // is kept in desktop.ini, so "reset" can put it back.
    const string Section = "IconPack", OriginalKey = "Original", Missing = "?";

    static string Read(string ini, string section, string key)
    {
        var value = new StringBuilder(1024);
        GetPrivateProfileString(section, key, Missing, value, value.Capacity, ini);
        return value.ToString();
    }

    static string CurrentIcon(string ini)
    {
        string resource = Read(ini, ".ShellClassInfo", "IconResource");
        if (resource != Missing) return resource;
        string file = Read(ini, ".ShellClassInfo", "IconFile"), index = Read(ini, ".ShellClassInfo", "IconIndex");
        return file == Missing ? "" : file + "," + (index == Missing ? "0" : index);
    }

    // desktop.ini is written in the system code page unless it is already UTF-16.
    static void MakeUnicode(string ini)
    {
        var attributes = FileAttributes.Hidden | FileAttributes.System;
        string text = "[.ShellClassInfo]\r\n";
        if (File.Exists(ini))
        {
            var bytes = File.ReadAllBytes(ini);
            if (bytes.Length > 1 && bytes[0] == 0xFF && bytes[1] == 0xFE) return;
            text = File.ReadAllText(ini, Encoding.Default);
            attributes = File.GetAttributes(ini);
            File.SetAttributes(ini, FileAttributes.Normal);
        }
        File.WriteAllText(ini, text, Encoding.Unicode);
        File.SetAttributes(ini, attributes);
    }

    static void SetFolderIcon(string folder, string icon, int index)
    {
        string ini = Path.Combine(folder, "desktop.ini"), saved = Read(ini, Section, OriginalKey);
        if (icon == null)
        {
            var m = Regex.Match(saved, @"^(.+?)(?:,\s*(-?\d+))?\s*$");
            if (saved != Missing && m.Success) { icon = m.Groups[1].Value; index = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0; }
        }
        else
        {
            if (icon.Any(c => c > 127)) MakeUnicode(ini);
            string current = CurrentIcon(ini);
            if (saved != Missing || current.StartsWith(Pack + "\\", StringComparison.OrdinalIgnoreCase)) current = null;
            Write(folder, icon, index);
            if (current != null) WritePrivateProfileString(Section, OriginalKey, current, ini);
            return;
        }
        Write(folder, icon, index);
        if (saved != Missing) WritePrivateProfileString(Section, null, null, ini);
    }

    static void Write(string folder, string icon, int index)
    {
        var s = new Settings { dwMask = 0x10, pszIconFile = icon, iIconIndex = index };
        s.dwSize = (uint)Marshal.SizeOf(typeof(Settings));
        // A read-only desktop.ini makes the call report success without writing.
        string ini = Path.Combine(folder, "desktop.ini");
        if (File.Exists(ini)) File.SetAttributes(ini, File.GetAttributes(ini) & ~FileAttributes.ReadOnly);
        Marshal.ThrowExceptionForHR(SHGetSetFolderCustomSettings(ref s, folder, 0x2));
    }

    static PickerForm Picker(string target)
    {
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        return new PickerForm(Pack, target, (icon, index) => SetIcon(target, icon, index));
    }

    // icon == null restores the folder's default.
    static void SetIcon(string target, string icon, int index)
    {
        if (Directory.Exists(target)) { SetFolderIcon(target, icon, index); return; }
        // Shell.Application instead of WScript.Shell: it handles any Unicode file name.
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
        dynamic link = shell.NameSpace(Path.GetDirectoryName(target)).ParseName(Path.GetFileName(target)).GetLink;
        link.SetIconLocation(icon ?? "", index);   // "" restores the default
        link.Save();
        SHChangeNotify(0x2000, 0x5, target, IntPtr.Zero);   // SHCNE_UPDATEITEM, SHCNF_PATHW
    }

    // A folder that already has a pack symbol keeps it and only changes color.
    static void KeepSymbol(string folder, string color, ref string icon, ref int index)
    {
        string ini = Path.Combine(folder, "desktop.ini");
        if (!File.Exists(ini)) return;
        var m = Regex.Match(File.ReadAllText(ini), @"^IconResource=(.*),(-?\d+)\s*$", RegexOptions.Multiline);
        if (!m.Success) return;
        string old = m.Groups[1].Value, pack = Pack + "\\";
        if (!old.StartsWith(pack, StringComparison.OrdinalIgnoreCase)) return;
        string rel = old.Substring(pack.Length);
        var ico = Regex.Match(rel, @"^1 Win11 Folders\\(?!Plain colors)[^\\/]+\\([^\\/]+\.ico)$", RegexOptions.IgnoreCase);
        if (ico.Success) icon = Path.Combine(pack, @"1 Win11 Folders\" + color + @"\" + ico.Groups[1].Value);
        else if (Regex.IsMatch(rel, @"^Libraries\\Folders - (?!Plain)\w+\.dll$", RegexOptions.IgnoreCase))
        {
            icon = Path.Combine(pack, @"Libraries\Folders - " + color + ".dll");
            index = int.Parse(m.Groups[2].Value);
        }
    }
}
