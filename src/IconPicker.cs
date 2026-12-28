// The "Change icon..." window: browse the Icon Pack by category, search, apply.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

class Theme
{
    public Color Back, Panel, Card, Hover, Text, Dim, Accent;
    public bool Dark;
    public static Theme Current()
    {
        var v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
        bool dark = v is int && (int)v == 0;
        return dark
            ? new Theme { Dark = true, Back = Rgb(32,32,32), Panel = Rgb(39,39,39), Card = Rgb(48,48,48), Hover = Rgb(58,58,58),
                          Text = Rgb(243,243,243), Dim = Rgb(160,160,160), Accent = Rgb(76,194,255) }
            : new Theme { Back = Rgb(249,249,249), Panel = Rgb(240,240,240), Card = Rgb(255,255,255), Hover = Rgb(229,229,229),
                          Text = Rgb(26,26,26), Dim = Rgb(100,100,100), Accent = Rgb(0,95,184) };
    }
    static Color Rgb(int r, int g, int b) { return Color.FromArgb(r, g, b); }
}

class Item
{
    public string Name, File, Category;
}

// Draws only the visible cells, so thousands of icons stay fast.
class IconGrid : ScrollableControl
{
    public List<Item> Items = new List<Item>();
    public event Action<Item> Chosen;
    public event Action SelectionChanged;
    readonly Theme theme;
    readonly float scale;
    readonly Dictionary<string, Bitmap> thumbs = new Dictionary<string, Bitmap>();
    int selected = -1, hover = -1;

    public IconGrid(Theme t, float s)
    {
        theme = t; scale = s; BackColor = t.Back; DoubleBuffered = true; AutoScroll = true;
        SetStyle(ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
    }

    int Px(int v) { return (int)(v * scale); }
    int Cell { get { return Px(104); } }
    int Columns { get { return Math.Max(1, ClientSize.Width / Cell); } }
    public Item Selected { get { return selected >= 0 && selected < Items.Count ? Items[selected] : null; } }

    public void Show(List<Item> items)
    {
        Items = items; selected = hover = -1;
        AutoScrollPosition = new Point(0, 0);
        Layout_(); Invalidate(); Changed();
    }

    void Layout_() { AutoScrollMinSize = new Size(0, (Items.Count + Columns - 1) / Columns * Cell + Px(8)); }
    void Changed() { if (SelectionChanged != null) SelectionChanged(); }

    Rectangle CellRect(int i)
    {
        return new Rectangle(i % Columns * Cell + Px(4), i / Columns * Cell + Px(4) + AutoScrollPosition.Y, Cell - Px(8), Cell - Px(8));
    }

    int HitTest(Point p)
    {
        int col = p.X / Cell, i = (p.Y - AutoScrollPosition.Y) / Cell * Columns + col;
        return col < Columns && i >= 0 && i < Items.Count ? i : -1;
    }

    Bitmap Thumb(string file)
    {
        Bitmap b;
        if (thumbs.TryGetValue(file, out b)) return b;
        try
        {
            b = Load(file, Px(48));
            if (b.Width > Px(48))
            {
                var small = new Bitmap(Px(48), Px(48));
                using (var g = Graphics.FromImage(small))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(b, 0, 0, small.Width, small.Height);
                }
                b.Dispose(); b = small;
            }
        }
        catch { b = null; }
        thumbs[file] = b;
        return b;
    }

    // Smallest frame that is at least the wanted size; PNG frames are decoded directly to keep alpha.
    static Bitmap Load(string file, int want)
    {
        var data = System.IO.File.ReadAllBytes(file);
        int count = BitConverter.ToUInt16(data, 4), best = -1, bestSize = 0;
        for (int i = 0; i < count; i++)
        {
            int size = data[6 + 16 * i] == 0 ? 256 : data[6 + 16 * i];
            bool better = best < 0 || (bestSize < want ? size > bestSize : size >= want && size < bestSize);
            if (better) { best = i; bestSize = size; }
        }
        int length = BitConverter.ToInt32(data, 6 + 16 * best + 8), offset = BitConverter.ToInt32(data, 6 + 16 * best + 12);
        if (data[offset] == 0x89)
            using (var ms = new MemoryStream(data, offset, length))
            using (var img = new Bitmap(ms)) return new Bitmap(img);
        using (var icon = new Icon(file, bestSize, bestSize)) return icon.ToBitmap();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        if (Items.Count == 0)
        {
            TextRenderer.DrawText(g, "No icons match your search", Font, ClientRectangle, theme.Dim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        int first = Math.Max(0, -AutoScrollPosition.Y / Cell * Columns);
        int last = Math.Min(Items.Count, first + (ClientSize.Height / Cell + 2) * Columns);
        for (int i = first; i < last; i++)
        {
            var r = CellRect(i);
            if (i == selected || i == hover)
                using (var path = Round(r, Px(6)))
                using (var fill = new SolidBrush(i == selected ? theme.Card : theme.Hover))
                {
                    g.FillPath(fill, path);
                    if (i == selected) using (var pen = new Pen(theme.Accent, Px(2))) g.DrawPath(pen, path);
                }
            var img = Thumb(Items[i].File);
            if (img != null) g.DrawImage(img, new Rectangle(r.X + (r.Width - Px(48)) / 2, r.Y + Px(10), Px(48), Px(48)));
            TextRenderer.DrawText(g, Items[i].Name, Font, new Rectangle(r.X + Px(2), r.Y + Px(64), r.Width - Px(4), Px(30)), theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    public static GraphicsPath Round(Rectangle r, int radius)
    {
        var p = new GraphicsPath(); int d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Layout_(); }
    protected override void OnScroll(ScrollEventArgs e) { base.OnScroll(e); Invalidate(); }
    protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = HitTest(e.Location);
        if (h != hover) { hover = h; Invalidate(); }
        base.OnMouseMove(e);
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        int h = HitTest(e.Location);
        if (h >= 0) { selected = h; Invalidate(); Changed(); }
        base.OnMouseDown(e);
    }
    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && HitTest(e.Location) >= 0 && Chosen != null) Chosen(Selected);
        base.OnMouseDoubleClick(e);
    }
    protected override bool IsInputKey(Keys k)
    {
        return k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || k == Keys.Home || k == Keys.End
            || k == Keys.PageUp || k == Keys.PageDown || base.IsInputKey(k);
    }
    public void SelectFirst() { if (selected < 0 && Items.Count > 0) { selected = 0; Invalidate(); Changed(); } }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        int page = Math.Max(1, ClientSize.Height / Cell) * Columns;
        int step = e.KeyCode == Keys.Left ? -1 : e.KeyCode == Keys.Right ? 1 : e.KeyCode == Keys.Up ? -Columns : e.KeyCode == Keys.Down ? Columns
            : e.KeyCode == Keys.PageUp ? -page : e.KeyCode == Keys.PageDown ? page
            : e.KeyCode == Keys.Home ? -Items.Count : e.KeyCode == Keys.End ? Items.Count : 0;
        if (step != 0 && Items.Count > 0)
        {
            selected = selected < 0 && e.KeyCode != Keys.End ? 0 : Math.Max(0, Math.Min(Items.Count - 1, selected + step));
            int top = selected / Columns * Cell, view = -AutoScrollPosition.Y;
            if (top < view) AutoScrollPosition = new Point(0, top);
            else if (top + Cell > view + ClientSize.Height) AutoScrollPosition = new Point(0, top + Cell - ClientSize.Height);
            Invalidate(); Changed(); e.Handled = true;
        }
        base.OnKeyDown(e);
    }
}

class PickerForm : Form
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr h, string app, string ids);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);

    const string RecentName = "Recently used";
    readonly Theme theme = Theme.Current();
    readonly string pack, target;
    readonly Action<string, int> apply;
    readonly List<Item> all = new List<Item>();
    readonly Dictionary<string, List<Item>> categories = new Dictionary<string, List<Item>>();
    readonly ListBox sidebar = new ListBox();
    readonly TextBox search = new TextBox();
    readonly Label status = new Label();
    readonly Button applyButton;
    readonly IconGrid grid;
    readonly float scale;

    int Px(int v) { return (int)(v * scale); }
    string RecentFile { get { return Path.Combine(pack, @"Folder color menu\recent.txt"); } }

    public PickerForm(string pack, string target, Action<string, int> apply)
    {
        this.pack = pack; this.target = target; this.apply = apply;
        using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
        Text = "Change icon \u2013 " + (Directory.Exists(target) ? Path.GetFileName(target.TrimEnd('\\')) : Path.GetFileNameWithoutExtension(target));
        Font = new Font("Segoe UI", 9f);
        BackColor = theme.Back; ForeColor = theme.Text;
        ClientSize = new Size(Px(860), Px(580)); MinimumSize = new Size(Px(600), Px(400));
        StartPosition = FormStartPosition.CenterScreen; KeyPreview = true;
        try { Icon = new Icon(Path.Combine(pack, @"1 Win11 Folders\Plain colors\Purple.ico")); } catch { }

        grid = new IconGrid(theme, scale) { Dock = DockStyle.Fill, Font = Font };
        grid.Chosen += i => Use(i.File, 0, true);
        grid.SelectionChanged += () =>
        {
            var i = grid.Selected;
            applyButton.Enabled = i != null;
            status.Text = i != null ? i.Name + "  \u00b7  " + i.Category : grid.Items.Count + (grid.Items.Count == 1 ? " icon" : " icons");
            applyButton.BackColor = i != null ? theme.Accent : theme.Card;
        };

        var top = new Panel { Dock = DockStyle.Top, Height = Px(52), Padding = new Padding(Px(12), Px(12), Px(12), 0), BackColor = theme.Back };
        search.Dock = DockStyle.Top; search.BorderStyle = BorderStyle.FixedSingle; search.Font = new Font("Segoe UI", 11f);
        search.BackColor = theme.Card; search.ForeColor = theme.Text;
        search.TextChanged += (s, e) => Filter();
        top.Controls.Add(search);

        sidebar.Dock = DockStyle.Left; sidebar.Width = Px(210); sidebar.BorderStyle = BorderStyle.None;
        sidebar.BackColor = theme.Panel; sidebar.DrawMode = DrawMode.OwnerDrawFixed; sidebar.ItemHeight = Px(30);
        sidebar.IntegralHeight = false;
        sidebar.DrawItem += DrawCategory;
        sidebar.SelectedIndexChanged += (s, e) => { if (search.Text.Length > 0) search.Clear(); else Filter(); };

        sidebar.Click += (s, e) => { if (search.Text.Length > 0) search.Clear(); };

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = Px(56), Padding = new Padding(Px(12)), BackColor = theme.Panel };
        status.Dock = DockStyle.Fill; status.TextAlign = ContentAlignment.MiddleLeft; status.ForeColor = theme.Dim; status.UseMnemonic = false;
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, BackColor = theme.Panel };
        applyButton = MakeButton("Apply", () => { if (grid.Selected != null) Use(grid.Selected.File, 0, true); });
        applyButton.EnabledChanged += (s, e) => applyButton.ForeColor = applyButton.Enabled ? (theme.Dark ? Color.Black : Color.White) : theme.Dim; applyButton.Enabled = false;
        buttons.Controls.Add(MakeButton("Browse\u2026", Browse));
        buttons.Controls.Add(MakeButton("Default icon", () => Use(null, 0, false)));
        buttons.Controls.Add(MakeButton("Cancel", Close));
        buttons.Controls.Add(applyButton);
        bottom.Controls.Add(status); bottom.Controls.Add(buttons);

        Controls.Add(grid); Controls.Add(sidebar); Controls.Add(top); Controls.Add(bottom);

        Scan();
        foreach (var name in categories.Keys) sidebar.Items.Add(name);
        if (sidebar.Items.Count > 0)
            sidebar.SelectedIndex = categories[RecentName].Count > 0 ? 0 : Math.Max(0, sidebar.Items.IndexOf("Folders: Yellow"));
    }

    Button MakeButton(string text, Action click)
    {
        var b = new Button { Text = text, AutoSize = true, Height = Px(32), MinimumSize = new Size(Px(88), Px(32)),
                             FlatStyle = FlatStyle.Flat, BackColor = theme.Card, ForeColor = theme.Text, Margin = new Padding(Px(4), 0, 0, 0) };
        b.FlatAppearance.BorderSize = 0;
        b.Click += (s, e) => click();
        return b;
    }

    void Scan()
    {
        var recent = new List<Item>();
        categories[RecentName] = recent;
        var folders = Path.Combine(pack, "1 Win11 Folders");
        var colors = new[] { "Plain colors", "Yellow", "Orange", "Red", "Pink", "Purple", "Blue", "Teal", "Green", "Brown", "Gray", "White", "Black" };
        foreach (var c in colors) Add(c == "Plain colors" ? "Folders: Plain" : "Folders: " + c, Path.Combine(folders, c));
        foreach (var root in new[] { "2 Colorful 3D", "3 Windows Native" })
        {
            var dir = Path.Combine(pack, root);
            if (!Directory.Exists(dir)) continue;
            foreach (var d in Directory.GetDirectories(dir))
                Add((root.StartsWith("2") ? "3D: " : "Windows: ") + Path.GetFileName(d), d);
        }
        if (System.IO.File.Exists(RecentFile))
            foreach (var f in System.IO.File.ReadAllLines(RecentFile).Where(f => !IsNetwork(f) && System.IO.File.Exists(f)))
                recent.Add(new Item { Name = Path.GetFileNameWithoutExtension(f), File = f, Category = RecentName });
    }

    // An offline server would stall every later launch.
    static bool IsNetwork(string path)
    {
        if (path.StartsWith(@"\\")) return true;
        try { return new DriveInfo(Path.GetPathRoot(path)).DriveType == DriveType.Network; }
        catch (ArgumentException) { return false; }
    }

    void Add(string category, string dir)
    {
        if (!Directory.Exists(dir)) return;
        var items = Directory.GetFiles(dir, "*.ico").OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .Select(f => new Item { Name = Path.GetFileNameWithoutExtension(f), File = f, Category = category }).ToList();
        categories[category] = items; all.AddRange(items);
    }

    // Every typed word must appear in the name or category. A search without a color shows yellow folders only,
    // otherwise each symbol would be listed twelve times.
    void Filter()
    {
        var words = search.Text.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            var key = sidebar.SelectedItem as string;
            grid.Show(key == null ? new List<Item>() : categories[key]);
            return;
        }
        bool hasColor = words.Any(w => categories.Keys.Any(k => k.StartsWith("Folders: ") && k.Substring(9).ToLowerInvariant() == w));
        grid.Show(all.Where(i => (hasColor || !i.Category.StartsWith("Folders: ") || i.Category == "Folders: Yellow" || i.Category == "Folders: Plain")
            && words.All(w => (i.Name + " " + i.Category).ToLowerInvariant().Contains(w))).ToList());
    }

    void DrawCategory(object sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        bool on = (e.State & DrawItemState.Selected) != 0;
        using (var b = new SolidBrush(on ? theme.Hover : theme.Panel)) e.Graphics.FillRectangle(b, e.Bounds);
        if (on) using (var b = new SolidBrush(theme.Accent))
            e.Graphics.FillRectangle(b, e.Bounds.X, e.Bounds.Y + Px(7), Px(3), e.Bounds.Height - Px(14));
        TextRenderer.DrawText(e.Graphics, (string)sidebar.Items[e.Index], Font,
            new Rectangle(e.Bounds.X + Px(12), e.Bounds.Y, e.Bounds.Width - Px(14), e.Bounds.Height), theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
    }

    void Browse()
    {
        using (var d = new OpenFileDialog { Filter = "Icons (*.ico;*.dll;*.exe)|*.ico;*.dll;*.exe", InitialDirectory = pack })
        {
            if (d.ShowDialog(this) != DialogResult.OK) return;
            if (d.FileName.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)) { Use(d.FileName, 0, true); return; }
            var path = new System.Text.StringBuilder(d.FileName, 1024);
            int index = 0;
            if (FolderColor.PickIconDlg(Handle, path, (uint)path.Capacity, ref index) != 0) Use(path.ToString(), index, false);
        }
    }

    void Use(string file, int index, bool remember)
    {
        try
        {
            apply(file, index);
            if (remember && !IsNetwork(file)) Remember(file);
            Close();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Change icon"); }
    }

    // The icon is already applied by now, so a failure here is not worth an error.
    void Remember(string file)
    {
        try
        {
                var old = System.IO.File.Exists(RecentFile) ? System.IO.File.ReadAllLines(RecentFile) : new string[0];
                System.IO.File.WriteAllLines(RecentFile, new[] { file }.Concat(old.Where(o => o != file)).Take(36));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int on = theme.Dark ? 1 : 0;
        DwmSetWindowAttribute(Handle, 20, ref on, 4);
        if (theme.Dark)
        {
            SetWindowTheme(grid.Handle, "DarkMode_Explorer", null);
            SetWindowTheme(sidebar.Handle, "DarkMode_Explorer", null);
        }
        SendMessage(search.Handle, 0x1501, (IntPtr)1, "Search all icons (try \"blue code\" or \"rocket\")");
    }

    protected override void OnShown(EventArgs e) { base.OnShown(e); Activate(); search.Focus(); }

    protected override bool ProcessCmdKey(ref Message m, Keys key)
    {
        if (key == Keys.Escape) { if (search.Text.Length > 0) search.Clear(); else Close(); return true; }
        if (key == Keys.Enter && !(ActiveControl is Button))
        {
            var i = grid.Selected ?? (search.Text.Length > 0 ? grid.Items.FirstOrDefault() : null);
            if (i != null) Use(i.File, 0, true);
            return true;
        }
        if (key == Keys.Down && search.Focused) { grid.Focus(); grid.SelectFirst(); return true; }
        return base.ProcessCmdKey(ref m, key);
    }
}
