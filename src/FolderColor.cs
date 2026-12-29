// Right-click "Folder color" and "Change icon..." entries for the Icon Pack.
// FolderColor.exe install | uninstall | <Color|reset> <folder> | icon <folder|shortcut> | set <file|default> <index> <folder|shortcut>
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class FolderColor
{
    [DllImport("user32.dll")]
    static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    static readonly IntPtr DpiAwarenessContextPerMonitorAwareV2 = new IntPtr(-4);

    static readonly string[] Colors = { "Yellow", "Orange", "Red", "Pink", "Purple", "Blue",
                                        "Teal", "Green", "Brown", "Gray", "White", "Black" };
    const string Key = @"Software\Classes\Directory\shell\IconPackFolderColor";
    static readonly string[] IconKeys = { @"Software\Classes\Directory\shell\IconPackChangeIcon",
                                          @"Software\Classes\lnkfile\shell\IconPackChangeIcon" };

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

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class ShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHGetSetFolderCustomSettings(ref Settings s, string path, uint readWrite);

    [DllImport("shell32.dll", EntryPoint = "#62", CharSet = CharSet.Unicode)]
    public static extern int PickIconDlg(IntPtr owner, StringBuilder path, uint size, ref int index);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetPrivateProfileString(string section, string key, string def, StringBuilder value, int size, string file);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool WritePrivateProfileString(string section, string key, string value, string file);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern uint GetFileAttributes(string lpFileName);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern void SHChangeNotify(int eventId, uint flags, string item1, IntPtr item2);

    const uint InvalidFileAttributes = 0xFFFFFFFFu;
    static readonly string Pack = ResolvePack();
    static readonly string PackPrefix = Pack + "\\";
    static readonly char[] PathSeps = { '\\', '/' };
    static readonly char[] LineSeps = { '\r', '\n' };
    static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    static string ShortcutOriginalsFile
    {
        get { return Path.Combine(Pack, @"Folder color menu\shortcut-originals.txt"); }
    }

    static string ResolvePack()
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
        string parent = Path.GetDirectoryName(baseDir);
        return string.IsNullOrEmpty(parent) ? baseDir : parent;
    }

    static string ExePath
    {
        get { return Assembly.GetExecutingAssembly().Location; }
    }

    static void EnableDpiAwareness()
    {
        try
        {
            if (SetProcessDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2)) return;
        }
        catch (EntryPointNotFoundException) { }
        catch (DllNotFoundException) { }
        try { SetProcessDPIAware(); }
        catch (EntryPointNotFoundException) { }
        catch (DllNotFoundException) { }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RunPicker(string target)
    {
        string fullTarget = NormalizePath(target);
        EnableDpiAwareness();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (var form = new PickerForm(Pack, fullTarget, (icon, index) => SetIcon(fullTarget, icon, index)))
        {
            Application.Run(form);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void ShowError(string message)
    {
        EnableDpiAwareness();
        MessageBox.Show(message, "Folder color");
    }

    [STAThread]
    static int Main(string[] a)
    {
        try
        {
            if (a.Length == 1 && a[0] == "install") Install();
            else if (a.Length == 1 && a[0] == "uninstall") Uninstall();
            else if (a.Length == 2 && a[0] == "icon") RunPicker(a[1]);
            else if (a.Length == 4 && a[0] == "set")
            {
                int index;
                if (!int.TryParse(a[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out index)) return 2;
                SetIcon(a[3], a[1] == "default" ? null : a[1], index);
            }
            else if (a.Length == 2) Apply(a[0], a[1]);
            else return 2;
            return 0;
        }
        catch (Exception e)
        {
            ShowError(e.Message);
            return 1;
        }
    }

    static void Uninstall()
    {
        Registry.CurrentUser.DeleteSubKeyTree(Key, false);
        foreach (var k in IconKeys) Registry.CurrentUser.DeleteSubKeyTree(k, false);
    }

    static void Install()
    {
        Uninstall();
        string exe = ExePath;
        foreach (var k in IconKeys)
            using (var v = Registry.CurrentUser.CreateSubKey(k))
            {
                v.SetValue("MUIVerb", "Change icon...");
                v.SetValue("Icon", Plain("Purple"));
                v.SetValue("MultiSelectModel", "Single");
                using (var c = v.CreateSubKey("command"))
                    c.SetValue("", "\"" + exe + "\" icon \"%1\"");
            }
        using (var menu = Registry.CurrentUser.CreateSubKey(Key))
        {
            menu.SetValue("MUIVerb", "Folder color");
            menu.SetValue("Icon", Plain("Blue"));
            menu.SetValue("SubCommands", "");
            for (int i = 0; i < Colors.Length; i++)
                Verb(menu, i, Colors[i], Colors[i], Plain(Colors[i]), exe);
            Verb(menu, Colors.Length, "Reset to default", "reset", null, exe);
        }
    }

    static void Verb(RegistryKey menu, int order, string label, string arg, string icon, string exe)
    {
        using (var v = menu.CreateSubKey(@"shell\" + order.ToString("00", CultureInfo.InvariantCulture)))
        {
            v.SetValue("MUIVerb", label);
            if (icon != null) v.SetValue("Icon", icon);
            using (var c = v.CreateSubKey("command"))
                c.SetValue("", "\"" + exe + "\" " + arg + " \"%1\"");
        }
    }

    static string Plain(string color) { return Path.Combine(Pack, @"1 Win11 Folders\Plain colors\" + color + ".ico"); }

    static string NormalizePath(string path)
    {
        if (string.IsNullOrEmpty(path)) throw new ArgumentException("Target path is empty.");
        string cleaned = path.Trim().Trim('"');
        if (cleaned.Length == 0) throw new ArgumentException("Target path is empty.");
        if (cleaned.Length == 2 && cleaned[1] == ':') cleaned += "\\";
        string full = Path.GetFullPath(cleaned);
        string root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root)
            && string.Equals(full.TrimEnd(PathSeps), root.TrimEnd(PathSeps), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Drive or share roots are not supported: " + full);
        return full.TrimEnd(PathSeps);
    }

    static bool HasControlLineChars(string value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '\r' || c == '\n' || c == '\0') return true;
        }
        return false;
    }

    static void ValidateIconPath(string icon)
    {
        if (icon != null && HasControlLineChars(icon))
            throw new ArgumentException("Icon path contains invalid control characters.");
    }

    static string SanitizeRecordField(string value, bool stripTab)
    {
        if (string.IsNullOrEmpty(value)) return "";
        StringBuilder sb = null;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '\r' || c == '\n' || c == '\0' || (stripTab && c == '\t'))
            {
                if (sb == null)
                {
                    sb = new StringBuilder(value.Length);
                    sb.Append(value, 0, i);
                }
            }
            else if (sb != null)
            {
                sb.Append(c);
            }
        }
        return sb == null ? value : sb.ToString();
    }

    static bool HasNonAscii(string value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        for (int i = 0; i < value.Length; i++)
            if (value[i] > 127) return true;
        return false;
    }

    static bool TryParseIconSpec(string spec, out string file, out int index)
    {
        file = null;
        index = 0;
        if (string.IsNullOrEmpty(spec)) return false;
        string trimmed = spec.Trim();
        if (trimmed.Length == 0) return false;
        int comma = trimmed.LastIndexOf(',');
        if (comma > 0)
        {
            int parsed;
            if (int.TryParse(trimmed.Substring(comma + 1).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
            {
                string head = trimmed.Substring(0, comma).TrimEnd();
                if (head.Length > 0)
                {
                    file = head;
                    index = parsed;
                    return true;
                }
            }
        }
        file = trimmed;
        return true;
    }

    static void Apply(string color, string folder)
    {
        string fullFolder = NormalizePath(folder);
        FileAttributes folderAttrs;
        if (!TryGetFileAttributes(fullFolder, out folderAttrs) || (folderAttrs & FileAttributes.Directory) == 0)
            throw new DirectoryNotFoundException("Folder not found: " + fullFolder);
        string ini = Path.Combine(fullFolder, "desktop.ini");
        FileAttributes iniAttrs;
        bool iniExists = TryGetIniAttributes(ini, out iniAttrs);

        string icon = null; int index = 0;
        string cachedCurrent = null;
        if (color != "reset")
        {
            if (Array.IndexOf(Colors, color) < 0) throw new ArgumentException("Unknown color: " + color);
            icon = Plain(color);
            bool keptSymbol = false;
            if (iniExists)
            {
                cachedCurrent = CurrentIcon(ini);
                keptSymbol = KeepSymbol(cachedCurrent, color, ref icon, ref index);
            }
            if (!keptSymbol && !File.Exists(icon)) throw new FileNotFoundException("Icon not found: " + icon);
        }
        SetFolderIconCore(fullFolder, ini, icon, index, iniExists, iniAttrs, cachedCurrent);
    }

    // The icon a folder had before the pack first touched it (Documents, Pictures and so on have their own)
    // is kept in desktop.ini, so "reset" can put it back.
    const string Section = "IconPack", OriginalKey = "Original", Missing = "?";

    static bool TryGetFileAttributes(string path, out FileAttributes attrs)
    {
        if (string.IsNullOrEmpty(path))
        {
            attrs = (FileAttributes)0;
            return false;
        }
        uint raw = GetFileAttributes(path);
        if (raw == InvalidFileAttributes)
        {
            attrs = (FileAttributes)0;
            return false;
        }
        attrs = (FileAttributes)raw;
        return true;
    }

    static void EnsureNotReparsePoint(string path, FileAttributes attrs)
    {
        if ((attrs & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Refusing to modify symlink or reparse point: " + path);
    }

    static bool TryGetIniAttributes(string ini, out FileAttributes attrs)
    {
        if (!TryGetFileAttributes(ini, out attrs)) return false;
        EnsureNotReparsePoint(ini, attrs);
        return (attrs & FileAttributes.Directory) == 0;
    }

    static FileAttributes WithoutReadOnly(FileAttributes attrs)
    {
        FileAttributes stripped = attrs & ~FileAttributes.ReadOnly;
        return stripped == 0 ? FileAttributes.Normal : stripped;
    }

    static string DecodeIniBytes(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        return Encoding.Default.GetString(bytes);
    }

    static string Read(string ini, string section, string key)
    {
        int cap = 2048;
        while (true)
        {
            var value = new StringBuilder(cap);
            int ret = GetPrivateProfileString(section, key, Missing, value, cap, ini);
            if (ret < cap - 1 || cap >= 32768) return value.ToString();
            cap *= 2;
        }
    }

    static void WriteIni(string section, string key, string value, string ini)
    {
        if (!WritePrivateProfileString(section, key, value, ini))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    static string CurrentIcon(string ini)
    {
        string resource = Read(ini, ".ShellClassInfo", "IconResource");
        if (resource != Missing) return resource;
        string file = Read(ini, ".ShellClassInfo", "IconFile");
        if (file == Missing) return "";
        string index = Read(ini, ".ShellClassInfo", "IconIndex");
        return file + "," + (index == Missing ? "0" : index);
    }

    // desktop.ini is written in the system code page unless it is already UTF-16 LE.
    static FileAttributes MakeUnicode(string ini, bool iniExists, FileAttributes iniAttrs, bool clearReadOnly = false)
    {
        FileAttributes attributes = FileAttributes.Hidden | FileAttributes.System;
        string text = "[.ShellClassInfo]\r\n";
        if (iniExists)
        {
            EnsureNotReparsePoint(ini, iniAttrs);
            attributes = iniAttrs;
            byte[] bytes = File.ReadAllBytes(ini);
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                if (clearReadOnly && (attributes & FileAttributes.ReadOnly) != 0)
                {
                    FileAttributes cleared = WithoutReadOnly(attributes);
                    File.SetAttributes(ini, cleared);
                    return cleared;
                }
                return attributes;
            }
            text = DecodeIniBytes(bytes);
        }
        FileAttributes targetAttributes = clearReadOnly ? WithoutReadOnly(attributes) : attributes;
        string dir = Path.GetDirectoryName(ini);
        string tmp = Path.Combine(dir, "desktop.ini." + Guid.NewGuid().ToString("N") + ".tmp");
        bool replaced = false;
        bool clearedOriginalAttrs = false;
        try
        {
            File.WriteAllText(tmp, text, Encoding.Unicode);
            if (iniExists)
            {
                File.SetAttributes(ini, FileAttributes.Normal);
                clearedOriginalAttrs = true;
                File.Replace(tmp, ini, null, true);
            }
            else
            {
                File.Move(tmp, ini);
            }
            replaced = true;
        }
        finally
        {
            if (!replaced)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            if (replaced)
            {
                File.SetAttributes(ini, targetAttributes);
            }
            else if (clearedOriginalAttrs)
            {
                try { File.SetAttributes(ini, attributes); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        return targetAttributes;
    }

    static void CleanupEmptyDesktopIni(string folder, string ini)
    {
        FileAttributes iniAttrs;
        if (TryGetIniAttributes(ini, out iniAttrs))
        {
            string text = DecodeIniBytes(File.ReadAllBytes(ini));
            string[] lines = text.Split(LineSeps, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.Length == 0) continue;
                if (trimmed.Equals("[.ShellClassInfo]", StringComparison.OrdinalIgnoreCase)) continue;
                return;
            }

            File.SetAttributes(ini, FileAttributes.Normal);
            File.Delete(ini);
        }

        FileAttributes dirAttrs;
        if (TryGetFileAttributes(folder, out dirAttrs) && (dirAttrs & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(folder, dirAttrs & ~FileAttributes.ReadOnly);

        SHChangeNotify(0x2000, 0x5, folder, IntPtr.Zero);   // SHCNE_UPDATEITEM, SHCNF_PATHW
    }

    static void SetFolderIcon(string folder, string icon, int index)
    {
        string ini = Path.Combine(folder, "desktop.ini");
        FileAttributes iniAttrs;
        bool iniExists = TryGetIniAttributes(ini, out iniAttrs);
        SetFolderIconCore(folder, ini, icon, index, iniExists, iniAttrs, null);
    }

    static void SetFolderIconCore(string folder, string ini, string icon, int index, bool iniExists, FileAttributes iniAttrs, string cachedCurrent)
    {
        ValidateIconPath(icon);
        if (icon == null)
        {
            if (!iniExists) return;
            string saved = Read(ini, Section, OriginalKey);
            string restoredFile;
            int restoredIndex;
            if (saved != Missing && TryParseIconSpec(saved, out restoredFile, out restoredIndex))
            {
                ValidateIconPath(restoredFile);
                icon = restoredFile;
                index = restoredIndex;
                if (HasNonAscii(icon))
                    iniAttrs = MakeUnicode(ini, true, iniAttrs, true);
            }
            Write(folder, ini, icon, index, true, iniAttrs);
            FileAttributes postAttrs;
            if (saved != Missing && TryGetIniAttributes(ini, out postAttrs))
                WriteIni(Section, null, null, ini);
            if (icon == null)
                CleanupEmptyDesktopIni(folder, ini);
            return;
        }

        string savedOriginal = iniExists ? Read(ini, Section, OriginalKey) : Missing;
        string current = iniExists ? (cachedCurrent != null ? cachedCurrent : CurrentIcon(ini)) : "";
        if (savedOriginal != Missing || current.StartsWith(PackPrefix, StringComparison.OrdinalIgnoreCase)) current = null;
        if (HasNonAscii(icon) || HasNonAscii(current))
        {
            iniAttrs = MakeUnicode(ini, iniExists, iniAttrs, true);
            iniExists = true;
        }
        Write(folder, ini, icon, index, iniExists, iniAttrs);
        if (current != null) WriteIni(Section, OriginalKey, current, ini);
    }

    static void Write(string folder, string ini, string icon, int index, bool iniExists, FileAttributes iniAttrs)
    {
        var s = new Settings { dwMask = 0x10, pszIconFile = icon, iIconIndex = index };
        s.dwSize = (uint)Marshal.SizeOf(typeof(Settings));
        // A read-only desktop.ini makes the call report success without writing.
        if (iniExists)
        {
            EnsureNotReparsePoint(ini, iniAttrs);
            if ((iniAttrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(ini, WithoutReadOnly(iniAttrs));
        }
        Marshal.ThrowExceptionForHR(SHGetSetFolderCustomSettings(ref s, folder, 0x2));
    }

    // icon == null restores the target's default.
    static void SetIcon(string target, string icon, int index)
    {
        ValidateIconPath(icon);
        string fullTarget = NormalizePath(target);
        FileAttributes targetAttrs;
        if (!TryGetFileAttributes(fullTarget, out targetAttrs))
            throw new FileNotFoundException("Target not found: " + fullTarget);
        if ((targetAttrs & FileAttributes.Directory) != 0)
        {
            SetFolderIcon(fullTarget, icon, index);
            return;
        }
        if (!fullTarget.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Only folders and .lnk shortcuts are supported: " + fullTarget);
        SetShortcutIcon(fullTarget, icon, index);
    }

    static string OriginalsMutexName()
    {
        string norm = Pack.ToUpperInvariant();
        ulong hash = 14695981039346656037UL;
        for (int i = 0; i < norm.Length; i++)
        {
            hash ^= norm[i];
            hash *= 1099511628211UL;
        }
        return "Local\\WinIconPack_Originals_" + hash.ToString("x16", CultureInfo.InvariantCulture);
    }

    static void SetShortcutIcon(string target, string icon, int index)
    {
        using (var mutex = new Mutex(false, OriginalsMutexName()))
        {
            bool locked = false;
            try
            {
                try { locked = mutex.WaitOne(5000); }
                catch (AbandonedMutexException) { locked = true; }
                if (!locked) throw new IOException("Timed out waiting for shortcut originals lock.");

                Dictionary<string, string> originals = LoadShortcutOriginals();
                bool dirty = false;
                IShellLinkW link = null;
                try
                {
                    link = (IShellLinkW)new ShellLink();
                    IPersistFile persist = (IPersistFile)link;
                    persist.Load(target, 0);   // STGM_READ

                    if (icon == null)
                    {
                        string restoreIcon = "";
                        int restoreIndex = 0;
                        string saved;
                        if (originals.TryGetValue(target, out saved))
                        {
                            string parsedFile;
                            int parsedIndex;
                            if (TryParseIconSpec(saved, out parsedFile, out parsedIndex))
                            {
                                restoreIcon = SanitizeRecordField(parsedFile, false);
                                restoreIndex = parsedIndex;
                            }
                            originals.Remove(target);
                            dirty = true;
                        }
                        link.SetIconLocation(restoreIcon, restoreIndex);
                    }
                    else
                    {
                        if (!originals.ContainsKey(target))
                        {
                            var currentPath = new StringBuilder(1024);
                            int currentIndex;
                            link.GetIconLocation(currentPath, currentPath.Capacity, out currentIndex);
                            string curFile = SanitizeRecordField(currentPath.ToString(), false);
                            if (!curFile.StartsWith(PackPrefix, StringComparison.OrdinalIgnoreCase))
                            {
                                string spec = curFile.Length == 0
                                    ? ""
                                    : curFile + "," + currentIndex.ToString(CultureInfo.InvariantCulture);
                                if (!HasControlLineChars(target) && target.IndexOf('\t') < 0)
                                {
                                    originals[target] = spec;
                                    dirty = true;
                                }
                            }
                        }
                        link.SetIconLocation(icon, index);
                    }

                    persist.Save(target, true);
                }
                finally
                {
                    if (link != null) Marshal.FinalReleaseComObject(link);
                }

                if (dirty) SaveShortcutOriginals(originals, icon == null);
            }
            finally
            {
                if (locked) mutex.ReleaseMutex();
            }
        }
        SHChangeNotify(0x2000, 0x5, target, IntPtr.Zero);   // SHCNE_UPDATEITEM, SHCNF_PATHW
    }

    static bool IsNetworkPath(string path, Dictionary<string, bool> rootCache)
    {
        if (string.IsNullOrEmpty(path)) return false;
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
            return true;
        try
        {
            string root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root)) return false;
            bool cached;
            if (rootCache != null && rootCache.TryGetValue(root, out cached)) return cached;
            bool isNet = new DriveInfo(root).DriveType == DriveType.Network;
            if (rootCache != null) rootCache[root] = isNet;
            return isNet;
        }
        catch (ArgumentException) { return false; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (NotSupportedException) { return false; }
    }

    static Dictionary<string, string> LoadShortcutOriginals()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string file = ShortcutOriginalsFile;
        try
        {
            if (!File.Exists(file)) return map;
            string[] lines = File.ReadAllLines(file, Encoding.UTF8);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (string.IsNullOrEmpty(line)) continue;
                int tab = line.IndexOf('\t');
                if (tab <= 0) continue;
                string path = line.Substring(0, tab);
                string spec = line.Substring(tab + 1);
                map[path] = spec;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return map;
    }

    static void SaveShortcutOriginals(Dictionary<string, string> map, bool prune)
    {
        string file = ShortcutOriginalsFile;
        string dir = Path.GetDirectoryName(file);
        bool shouldPrune = prune || map.Count >= 64;
        var rootCache = shouldPrune ? new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) : null;
        var lines = new List<string>(map.Count);
        foreach (KeyValuePair<string, string> kv in map)
        {
            string key = kv.Key;
            if (string.IsNullOrEmpty(key) || HasControlLineChars(key) || key.IndexOf('\t') >= 0) continue;
            if (shouldPrune && !IsNetworkPath(key, rootCache) && !File.Exists(key)) continue;
            lines.Add(key + "\t" + SanitizeRecordField(kv.Value, false));
        }
        lines.Sort(StringComparer.OrdinalIgnoreCase);

        string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            File.WriteAllLines(tmp, lines, Utf8NoBom);
            if (File.Exists(file))
                File.Replace(tmp, file, null, true);
            else
                File.Move(tmp, file);
        }
        catch (IOException)
        {
            try { File.WriteAllLines(file, lines, Utf8NoBom); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        catch (UnauthorizedAccessException) { }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // A folder that already has a pack symbol keeps it and only changes color.
    static bool KeepSymbol(string resource, string color, ref string icon, ref int index)
    {
        string old;
        int oldIndex;
        if (string.IsNullOrEmpty(resource) || resource == Missing || !TryParseIconSpec(resource, out old, out oldIndex)) return false;
        if (!old.StartsWith(PackPrefix, StringComparison.OrdinalIgnoreCase)) return false;
        string rel = old.Substring(PackPrefix.Length);

        const string foldersPrefix = @"1 Win11 Folders\";
        if (rel.StartsWith(foldersPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string rest = rel.Substring(foldersPrefix.Length);
            int sep = rest.IndexOfAny(PathSeps);
            if (sep > 0)
            {
                string sub = rest.Substring(0, sep);
                string file = rest.Substring(sep + 1);
                if (!sub.Equals("Plain colors", StringComparison.OrdinalIgnoreCase)
                    && file.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)
                    && file.IndexOfAny(PathSeps) < 0)
                {
                    string candidate = Path.Combine(PackPrefix, foldersPrefix + color + @"\" + file);
                    if (File.Exists(candidate))
                    {
                        icon = candidate;
                        return true;
                    }
                }
            }
            return false;
        }

        const string libPrefix = @"Libraries\Folders - ";
        if (rel.StartsWith(libPrefix, StringComparison.OrdinalIgnoreCase)
            && rel.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            string name = rel.Substring(libPrefix.Length, rel.Length - libPrefix.Length - 4);
            if (name.Length > 0 && !name.Equals("Plain colors", StringComparison.OrdinalIgnoreCase) && IsWord(name))
            {
                string candidate = Path.Combine(PackPrefix, libPrefix + color + ".dll");
                if (File.Exists(candidate))
                {
                    icon = candidate;
                    index = oldIndex;
                    return true;
                }
            }
        }
        return false;
    }

    static bool IsWord(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (!char.IsLetterOrDigit(c) && c != '_') return false;
        }
        return true;
    }
}
