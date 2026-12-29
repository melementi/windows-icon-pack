// The "Change icon..." window: browse the Icon Pack by category, search, apply.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

sealed class Theme
{
    public Color Back, Panel, Card, Hover, Border, Placeholder, Text, Dim, Accent, AccentHover, AccentText;
    public bool Dark;

    public static Theme Current()
    {
        object v = null;
        try
        {
            v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
        }
        catch { }
        bool dark = v is int && (int)v == 0;
        return dark
            ? new Theme
            {
                Dark = true,
                Back = Rgb(32, 32, 32),
                Panel = Rgb(39, 39, 39),
                Card = Rgb(48, 48, 48),
                Hover = Rgb(58, 58, 58),
                Border = Rgb(66, 66, 66),
                Placeholder = Rgb(44, 44, 44),
                Text = Rgb(243, 243, 243),
                Dim = Rgb(160, 160, 160),
                Accent = Rgb(76, 194, 255),
                AccentHover = Rgb(96, 205, 255),
                AccentText = Rgb(16, 16, 16)
            }
            : new Theme
            {
                Back = Rgb(249, 249, 249),
                Panel = Rgb(240, 240, 240),
                Card = Rgb(255, 255, 255),
                Hover = Rgb(229, 229, 229),
                Border = Rgb(218, 218, 218),
                Placeholder = Rgb(236, 236, 236),
                Text = Rgb(26, 26, 26),
                Dim = Rgb(100, 100, 100),
                Accent = Rgb(0, 95, 184),
                AccentHover = Rgb(0, 82, 160),
                AccentText = Color.White
            };
    }

    static Color Rgb(int r, int g, int b) { return Color.FromArgb(r, g, b); }
}

sealed class Item
{
    public string Name;
    public string File;
    public string Category;
    public string SearchKey;
    public bool IsExtraColorFolder;
}

// Fast, leak-free ICO thumbnail decoder. Reads only the ICO header and chosen frame for PNG entries,
// and uses PrivateExtractIcons with explicit DestroyIcon cleanup for legacy BMP/DIB frames.
static class IconLoader
{
    const int MaxIconFileBytes = 16 * 1024 * 1024;
    const int MaxPngDimension = 4096;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint PrivateExtractIcons(string lpszFile, int nIconIndex, int cxIcon, int cyIcon,
        IntPtr[] phicon, uint[] piconid, uint nIcons, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DestroyIcon(IntPtr hIcon);

    public static Bitmap LoadThumbnail(string file, int targetSize)
    {
        if (string.IsNullOrEmpty(file) || targetSize <= 0) return null;
        try
        {
            int bestSize = targetSize;
            bool rejected;
            byte[] pngBytes = TryReadBestPngFrame(file, targetSize, out bestSize, out rejected);
            if (rejected) return null;
            if (pngBytes != null)
            {
                using (var ms = new MemoryStream(pngBytes, 0, pngBytes.Length, false))
                using (var src = Image.FromStream(ms, false, false))
                    return ResizeToPArgb(src, targetSize);
            }

            long fileLen = new FileInfo(file).Length;
            if (fileLen <= 0 || fileLen > MaxIconFileBytes) return null;

            // Legacy BMP/DIB frame or non-standard .ico: extract at exact DPI-scaled size via Win32.
            var hIcons = new IntPtr[1];
            var iconIds = new uint[1];
            uint extracted = PrivateExtractIcons(file, 0, targetSize, targetSize, hIcons, iconIds, 1, 0);
            if (extracted > 0 && extracted != 0xFFFFFFFF && hIcons[0] != IntPtr.Zero)
            {
                try
                {
                    using (var ic = Icon.FromHandle(hIcons[0]))
                    using (var raw = ic.ToBitmap())
                        return ResizeToPArgb(raw, targetSize);
                }
                finally
                {
                    DestroyIcon(hIcons[0]);
                }
            }

            using (var fallback = new Icon(file, bestSize, bestSize))
            using (var raw = fallback.ToBitmap())
                return ResizeToPArgb(raw, targetSize);
        }
        catch
        {
            return null;
        }
    }

    static byte[] TryReadBestPngFrame(string file, int want, out int bestSize, out bool rejected)
    {
        bestSize = want;
        rejected = false;
        using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096))
        {
            long fileLen = fs.Length;
            if (fileLen > MaxIconFileBytes)
            {
                rejected = true;
                return null;
            }
            if (fileLen < 22) return null;

            var header = new byte[6];
            if (!ReadExact(fs, header, 0, 6)) return null;
            int reserved = header[0] | (header[1] << 8);
            int type = header[2] | (header[3] << 8);
            int count = header[4] | (header[5] << 8);
            if (reserved != 0 || (type != 1 && type != 2) || count <= 0 || count > 256) return null;

            int dirBytes = count * 16;
            if (6 + dirBytes > fileLen) return null;

            var dir = new byte[dirBytes];
            if (!ReadExact(fs, dir, 0, dirBytes)) return null;

            int best = -1;
            int chosenSize = 0;
            int chosenBpp = -1;
            for (int i = 0; i < count; i++)
            {
                int pos = i * 16;
                int w = dir[pos] == 0 ? 256 : dir[pos];
                int h = dir[pos + 1] == 0 ? 256 : dir[pos + 1];
                int size = w > h ? w : h;
                int bpp = dir[pos + 6] | (dir[pos + 7] << 8);
                bool better;
                if (best < 0) better = true;
                else if (chosenSize < want) better = size > chosenSize || (size == chosenSize && bpp > chosenBpp);
                else better = (size >= want && size < chosenSize) || (size == chosenSize && bpp > chosenBpp);

                if (better)
                {
                    best = i;
                    chosenSize = size;
                    chosenBpp = bpp;
                }
            }

            if (best < 0) return null;
            bestSize = chosenSize;

            int entryPos = best * 16;
            int length = BitConverter.ToInt32(dir, entryPos + 8);
            int offset = BitConverter.ToInt32(dir, entryPos + 12);
            if (length < 24 || length > MaxIconFileBytes || offset < 6 + dirBytes || (long)offset + length > fileLen)
                return null;

            fs.Position = offset;
            var buf = new byte[length];
            if (!ReadExact(fs, buf, 0, length)) return null;

            // PNG magic: 89 50 4E 47
            if (buf[0] != 0x89 || buf[1] != 0x50 || buf[2] != 0x4E || buf[3] != 0x47)
                return null;

            // Validate full PNG signature + IHDR chunk header and dimensions before GDI+ decode.
            if (buf.Length < 24
                || buf[4] != 0x0D || buf[5] != 0x0A || buf[6] != 0x1A || buf[7] != 0x0A
                || buf[12] != (byte)'I' || buf[13] != (byte)'H' || buf[14] != (byte)'D' || buf[15] != (byte)'R')
            {
                rejected = true;
                return null;
            }

            uint pngW = ((uint)buf[16] << 24) | ((uint)buf[17] << 16) | ((uint)buf[18] << 8) | buf[19];
            uint pngH = ((uint)buf[20] << 24) | ((uint)buf[21] << 16) | ((uint)buf[22] << 8) | buf[23];
            if (pngW == 0 || pngH == 0 || pngW > MaxPngDimension || pngH > MaxPngDimension)
            {
                rejected = true;
                return null;
            }

            return buf;
        }
    }

    static bool ReadExact(Stream s, byte[] buf, int offset, int count)
    {
        int readTotal = 0;
        while (readTotal < count)
        {
            int n = s.Read(buf, offset + readTotal, count - readTotal);
            if (n <= 0) return false;
            readTotal += n;
        }
        return true;
    }

    static Bitmap ResizeToPArgb(Image src, int size)
    {
        var dst = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        try
        {
            using (var g = Graphics.FromImage(dst))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                int w = src.Width;
                int h = src.Height;

                if (w == size && h == size)
                {
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    if (Math.Abs(src.HorizontalResolution - dst.HorizontalResolution) < 0.01f
                        && Math.Abs(src.VerticalResolution - dst.VerticalResolution) < 0.01f)
                    {
                        g.DrawImageUnscaled(src, 0, 0);
                    }
                    else
                    {
                        g.DrawImage(src, new Rectangle(0, 0, size, size), 0, 0, w, h, GraphicsUnit.Pixel);
                    }
                }
                else
                {
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;

                    int dw = size, dh = size, dx = 0, dy = 0;
                    if (w > 0 && h > 0 && w != h)
                    {
                        if (w > h)
                        {
                            dh = Math.Max(1, (int)Math.Round(size * (double)h / w));
                            dy = (size - dh) / 2;
                        }
                        else
                        {
                            dw = Math.Max(1, (int)Math.Round(size * (double)w / h));
                            dx = (size - dw) / 2;
                        }
                    }

                    using (var attrs = new ImageAttributes())
                    {
                        attrs.SetWrapMode(WrapMode.TileFlipXY);
                        g.DrawImage(src, new Rectangle(dx, dy, dw, dh), 0, 0, w, h, GraphicsUnit.Pixel, attrs);
                    }
                }
            }
            return dst;
        }
        catch
        {
            dst.Dispose();
            throw;
        }
    }
}

// Byte-budgeted UI-thread LRU cache of premultiplied Bitmaps; evictions dispose immediately.
sealed class ThumbCache : IDisposable
{
    sealed class Entry
    {
        public string Key;
        public Bitmap Value;
        public long Bytes;
    }

    readonly long maxBytes;
    readonly int minItems;
    readonly Dictionary<string, LinkedListNode<Entry>> map = new Dictionary<string, LinkedListNode<Entry>>(StringComparer.OrdinalIgnoreCase);
    readonly LinkedList<Entry> lru = new LinkedList<Entry>();
    long currentBytes;

    public ThumbCache(long maxBytes, int minItems)
    {
        this.maxBytes = maxBytes;
        this.minItems = minItems;
    }

    static long EstimateBytes(Bitmap bmp)
    {
        return bmp == null ? 0L : (long)bmp.Width * bmp.Height * 4L;
    }

    public bool TryGet(string key, out Bitmap value)
    {
        LinkedListNode<Entry> node;
        if (map.TryGetValue(key, out node))
        {
            if (node != lru.First)
            {
                lru.Remove(node);
                lru.AddFirst(node);
            }
            value = node.Value.Value;
            return true;
        }
        value = null;
        return false;
    }

    public void Put(string key, Bitmap value)
    {
        long bytes = EstimateBytes(value);
        LinkedListNode<Entry> existing;
        if (map.TryGetValue(key, out existing))
        {
            currentBytes -= existing.Value.Bytes;
            if (existing.Value.Value != null && !ReferenceEquals(existing.Value.Value, value))
                existing.Value.Value.Dispose();
            existing.Value.Value = value;
            existing.Value.Bytes = bytes;
            currentBytes += bytes;
            if (existing != lru.First)
            {
                lru.Remove(existing);
                lru.AddFirst(existing);
            }
        }
        else
        {
            var node = new LinkedListNode<Entry>(new Entry { Key = key, Value = value, Bytes = bytes });
            lru.AddFirst(node);
            map[key] = node;
            currentBytes += bytes;
        }

        while (lru.Count > minItems && currentBytes > maxBytes)
        {
            var last = lru.Last;
            lru.RemoveLast();
            map.Remove(last.Value.Key);
            currentBytes -= last.Value.Bytes;
            if (last.Value.Value != null)
                last.Value.Value.Dispose();
        }
    }

    public void Clear()
    {
        for (var node = lru.First; node != null; node = node.Next)
        {
            if (node.Value.Value != null)
                node.Value.Value.Dispose();
        }
        lru.Clear();
        map.Clear();
        currentBytes = 0;
    }

    public void Dispose()
    {
        Clear();
    }
}

struct DecodedThumb
{
    public string File;
    public Bitmap Bitmap;
}

// Multi-worker background decoder with generation-based cancellation and coalesced UI notifications.
sealed class ThumbLoader : IDisposable
{
    const int MaxQueue = 320;
    readonly object gate = new object();
    readonly LinkedList<string> queue = new LinkedList<string>();
    readonly HashSet<string> queued = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> inFlight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly Queue<DecodedThumb> ready = new Queue<DecodedThumb>();
    readonly Thread[] workers;
    readonly Action onReady;
    int generation;
    int targetSize;
    bool disposed;
    int notifyScheduled;

    public ThumbLoader(int initialTargetSize, Action onReady)
    {
        targetSize = Math.Max(16, initialTargetSize);
        this.onReady = onReady;
        int workerCount = Math.Max(2, Math.Min(4, Environment.ProcessorCount / 2));
        workers = new Thread[workerCount];
        for (int i = 0; i < workerCount; i++)
        {
            var worker = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = "IconThumbLoader-" + i,
                Priority = ThreadPriority.Normal
            };
            workers[i] = worker;
            worker.Start();
        }
    }

    public void Request(string file)
    {
        if (string.IsNullOrEmpty(file)) return;
        lock (gate)
        {
            if (disposed || inFlight.Contains(file) || !queued.Add(file)) return;
            queue.AddLast(file);
            while (queue.Count > MaxQueue)
            {
                string dropped = queue.First.Value;
                queue.RemoveFirst();
                queued.Remove(dropped);
            }
            Monitor.Pulse(gate);
        }
    }

    public void Reset(int newTargetSize)
    {
        lock (gate)
        {
            if (disposed) return;
            generation++;
            targetSize = Math.Max(16, newTargetSize);
            queue.Clear();
            queued.Clear();
            inFlight.Clear();
            DisposeReadyLocked();
            Interlocked.Exchange(ref notifyScheduled, 0);
        }
    }

    public void DrainReady(List<DecodedThumb> dest)
    {
        Interlocked.Exchange(ref notifyScheduled, 0);
        lock (gate)
        {
            while (ready.Count > 0)
                dest.Add(ready.Dequeue());
        }
    }

    public void CancelNotifyFlag()
    {
        Interlocked.Exchange(ref notifyScheduled, 0);
    }

    void DisposeReadyLocked()
    {
        while (ready.Count > 0)
        {
            var item = ready.Dequeue();
            if (item.Bitmap != null) item.Bitmap.Dispose();
        }
    }

    void WorkerLoop()
    {
        while (true)
        {
            string file;
            int gen;
            int size;
            lock (gate)
            {
                while (!disposed && queue.Count == 0)
                    Monitor.Wait(gate);
                if (disposed) return;
                file = queue.First.Value;
                queue.RemoveFirst();
                queued.Remove(file);
                inFlight.Add(file);
                gen = generation;
                size = targetSize;
            }

            Bitmap bmp = IconLoader.LoadThumbnail(file, size);

            bool shouldNotify = false;
            lock (gate)
            {
                if (gen == generation)
                    inFlight.Remove(file);
                if (disposed || gen != generation)
                {
                    if (bmp != null) bmp.Dispose();
                    if (disposed) return;
                    continue;
                }
                ready.Enqueue(new DecodedThumb { File = file, Bitmap = bmp });
                if (Interlocked.CompareExchange(ref notifyScheduled, 1, 0) == 0)
                    shouldNotify = true;
            }

            if (shouldNotify)
            {
                try { onReady(); }
                catch { Interlocked.Exchange(ref notifyScheduled, 0); }
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            generation++;
            queue.Clear();
            queued.Clear();
            inFlight.Clear();
            DisposeReadyLocked();
            Monitor.PulseAll(gate);
        }
        for (int i = 0; i < workers.Length; i++)
        {
            try { workers[i].Join(250); }
            catch { }
        }
    }
}

// Draws only the visible cells, with bounded LRU caching and async thumbnail decoding.
sealed class IconGrid : ScrollableControl
{
    public List<Item> Items = new List<Item>();
    public string EmptyMessage = "No icons match your search";
    public event Action<Item> Chosen;
    public event Action SelectionChanged;
    public event Action ThumbsUpdated;
    public event Action<int> ZoomRequested;

    static readonly int[] ZoomIconSizes = { 40, 56, 76 };
    static readonly int[] ZoomCellSizes = { 88, 112, 138 };
    static readonly int[] ZoomIconTops = { 8, 10, 10 };
    static readonly int[] ZoomTextTops = { 54, 72, 92 };
    static readonly int[] ZoomTextHeights = { 28, 30, 34 };

    readonly Theme theme;
    readonly ThumbCache cache = new ThumbCache(24L * 1024 * 1024, 120);
    readonly ThumbLoader loader;
    readonly List<DecodedThumb> drainBuffer = new List<DecodedThumb>(32);
    readonly HashSet<string> updatedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly System.Windows.Forms.Timer repaintTimer = new System.Windows.Forms.Timer();
    readonly ToolTip tip = new ToolTip();

    float scale;
    int zoomLevel = 1; // 0 = S, 1 = M (default), 2 = L
    int selected = -1;
    int hover = -1;
    int lastTipIndex = -1;

    SolidBrush cardBrush;
    SolidBrush hoverBrush;
    SolidBrush placeholderBrush;
    Pen accentPen;
    Pen unfocusedAccentPen;
    Bitmap placeholderBmp;

    public IconGrid(Theme t, float s)
    {
        theme = t;
        scale = s;
        BackColor = t.Back;
        AutoScroll = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);

        tip.InitialDelay = 450;
        tip.ReshowDelay = 200;
        tip.AutoPopDelay = 4000;

        repaintTimer.Interval = 22;
        repaintTimer.Tick += (sender, args) =>
        {
            repaintTimer.Stop();
            OnThumbsReady();
        };

        RebuildGdiResources();
        loader = new ThumbLoader(IconPx, NotifyThumbsReady);
    }

    int Px(int v) { return Math.Max(1, (int)Math.Round(v * scale)); }
    int Pad { get { return Px(8); } }
    int Cell { get { return Px(ZoomCellSizes[zoomLevel]); } }
    int IconPx { get { return Px(ZoomIconSizes[zoomLevel]); } }
    int Columns { get { return Math.Max(1, (ClientSize.Width - Pad * 2) / Cell); } }
    int TotalHeight { get { return Items.Count == 0 ? 0 : (Items.Count + Columns - 1) / Columns * Cell + Pad * 2; } }
    int MaxScrollY { get { return Math.Max(0, TotalHeight - ClientSize.Height); } }

    public int ZoomLevel { get { return zoomLevel; } }
    public Item Selected { get { return selected >= 0 && selected < Items.Count ? Items[selected] : null; } }

    void RebuildGdiResources()
    {
        DisposeGdiResources();
        cardBrush = new SolidBrush(theme.Card);
        hoverBrush = new SolidBrush(theme.Hover);
        placeholderBrush = new SolidBrush(theme.Placeholder);
        accentPen = new Pen(theme.Accent, Math.Max(2f, 2f * scale));
        unfocusedAccentPen = new Pen(theme.Border, Math.Max(1f, scale));
        RebuildPlaceholder();
    }

    void RebuildPlaceholder()
    {
        if (placeholderBmp != null) { placeholderBmp.Dispose(); placeholderBmp = null; }
        int iconSize = IconPx;
        int margin = Px(4);
        int inner = Math.Max(4, iconSize - margin * 2);
        var bmp = new Bitmap(iconSize, iconSize, PixelFormat.Format32bppPArgb);
        try
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var ph = Round(new Rectangle(margin, margin, inner, inner), Px(6)))
                    g.FillPath(placeholderBrush, ph);
            }
            placeholderBmp = bmp;
        }
        catch
        {
            bmp.Dispose();
            throw;
        }
    }

    void DisposeGdiResources()
    {
        if (cardBrush != null) { cardBrush.Dispose(); cardBrush = null; }
        if (hoverBrush != null) { hoverBrush.Dispose(); hoverBrush = null; }
        if (placeholderBrush != null) { placeholderBrush.Dispose(); placeholderBrush = null; }
        if (accentPen != null) { accentPen.Dispose(); accentPen = null; }
        if (unfocusedAccentPen != null) { unfocusedAccentPen.Dispose(); unfocusedAccentPen = null; }
        if (placeholderBmp != null) { placeholderBmp.Dispose(); placeholderBmp = null; }
    }

    public void SetScale(float newScale)
    {
        if (Math.Abs(scale - newScale) < 0.01f) return;
        scale = newScale;
        repaintTimer.Stop();
        RebuildGdiResources();
        cache.Clear();
        loader.Reset(IconPx);
        Layout_();
        EnsureVisible(selected);
        Invalidate();
    }

    public void SetZoom(int level)
    {
        int clamped = Math.Max(0, Math.Min(ZoomIconSizes.Length - 1, level));
        if (clamped == zoomLevel) return;
        zoomLevel = clamped;
        hover = -1;
        lastTipIndex = -1;
        tip.SetToolTip(this, string.Empty);
        repaintTimer.Stop();
        RebuildPlaceholder();
        cache.Clear();
        loader.Reset(IconPx);
        Layout_();
        if (selected >= 0 && selected < Items.Count)
            EnsureVisible(selected);
        else
            AutoScrollPosition = new Point(0, Math.Min(MaxScrollY, -AutoScrollPosition.Y));
        Invalidate();
    }

    public void CancelLoading()
    {
        repaintTimer.Stop();
        loader.Reset(IconPx);
    }

    public Bitmap GetCachedThumb(string file)
    {
        if (string.IsNullOrEmpty(file)) return null;
        Bitmap bmp;
        if (cache.TryGet(file, out bmp)) return bmp;
        loader.Request(file);
        return null;
    }

    public void Show(List<Item> items, string emptyMessage)
    {
        Items = items ?? new List<Item>();
        EmptyMessage = emptyMessage;
        selected = -1;
        hover = -1;
        lastTipIndex = -1;
        tip.SetToolTip(this, string.Empty);
        AutoScrollPosition = new Point(0, 0);
        repaintTimer.Stop();
        loader.Reset(IconPx);
        Layout_();
        Invalidate();
        Changed();
    }

    void Layout_()
    {
        AutoScrollMinSize = new Size(0, TotalHeight);
    }

    void Changed()
    {
        if (SelectionChanged != null) SelectionChanged();
    }

    void NotifyThumbsReady()
    {
        if (IsDisposed || !IsHandleCreated)
        {
            loader.CancelNotifyFlag();
            return;
        }
        try
        {
            BeginInvoke((Action)ScheduleRepaint);
        }
        catch (ObjectDisposedException) { loader.CancelNotifyFlag(); }
        catch (InvalidOperationException) { loader.CancelNotifyFlag(); }
    }

    void ScheduleRepaint()
    {
        if (IsDisposed)
        {
            loader.CancelNotifyFlag();
            return;
        }
        if (!repaintTimer.Enabled)
            repaintTimer.Start();
    }

    void OnThumbsReady()
    {
        if (IsDisposed) return;
        drainBuffer.Clear();
        loader.DrainReady(drainBuffer);
        if (drainBuffer.Count == 0) return;

        updatedFiles.Clear();
        for (int i = 0; i < drainBuffer.Count; i++)
        {
            var entry = drainBuffer[i];
            cache.Put(entry.File, entry.Bitmap);
            updatedFiles.Add(entry.File);
        }
        drainBuffer.Clear();

        if (Items.Count > 0)
        {
            int cols = Columns;
            int cell = Cell;
            int pad = Pad;
            int scrollY = -AutoScrollPosition.Y;
            int firstRow = Math.Max(0, (scrollY - pad) / cell);
            int lastRow = Math.Max(firstRow, (scrollY + ClientSize.Height - pad) / cell + 1);
            int first = Math.Min(Items.Count, firstRow * cols);
            int last = Math.Min(Items.Count, (lastRow + 1) * cols);

            for (int i = first; i < last; i++)
            {
                if (updatedFiles.Contains(Items[i].File))
                    InvalidateCell(i);
            }
        }
        updatedFiles.Clear();

        if (ThumbsUpdated != null) ThumbsUpdated();
    }

    Rectangle CellRect(int i)
    {
        int col = i % Columns;
        int row = i / Columns;
        int inset = Px(4);
        return new Rectangle(
            Pad + col * Cell + inset,
            Pad + row * Cell + inset + AutoScrollPosition.Y,
            Cell - inset * 2,
            Cell - inset * 2);
    }

    void InvalidateCell(int i)
    {
        if (i < 0 || i >= Items.Count) return;
        var r = CellRect(i);
        int inflate = Px(3);
        r.Inflate(inflate, inflate);
        if (r.IntersectsWith(ClientRectangle))
            Invalidate(r);
    }

    int HitTest(Point p)
    {
        int x = p.X - Pad;
        int y = p.Y - Pad - AutoScrollPosition.Y;
        if (x < 0 || y < 0) return -1;
        int col = x / Cell;
        if (col >= Columns) return -1;
        int i = (y / Cell) * Columns + col;
        return i >= 0 && i < Items.Count ? i : -1;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;

        if (Items.Count == 0)
        {
            TextRenderer.DrawText(g, EmptyMessage, Font, ClientRectangle, theme.Dim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            return;
        }

        int cols = Columns;
        int cell = Cell;
        int pad = Pad;
        int inset = Px(4);
        int cellInner = cell - inset * 2;
        int iconSize = IconPx;
        int scrollOffset = AutoScrollPosition.Y;
        int scrollY = -scrollOffset;
        int clipTop = e.ClipRectangle.Top + scrollY - pad;
        int clipBottom = e.ClipRectangle.Bottom + scrollY - pad;

        int firstRow = Math.Max(0, clipTop / cell);
        int lastRow = Math.Max(firstRow, clipBottom / cell + 1);
        int first = Math.Min(Items.Count, firstRow * cols);
        int last = Math.Min(Items.Count, (lastRow + 1) * cols);

        int radius = Px(6);
        int iconTop = Px(ZoomIconTops[zoomLevel]);
        int textTop = Px(ZoomTextTops[zoomLevel]);
        int textHeight = Px(ZoomTextHeights[zoomLevel]);
        int textPad = Px(3);

        for (int i = first; i < last; i++)
        {
            int col = i % cols;
            int row = i / cols;
            var r = new Rectangle(
                pad + col * cell + inset,
                pad + row * cell + inset + scrollOffset,
                cellInner,
                cellInner);
            if (!r.IntersectsWith(e.ClipRectangle)) continue;

            if (i == selected || i == hover)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = Round(r, radius))
                {
                    g.FillPath(i == selected ? cardBrush : hoverBrush, path);
                    if (i == selected)
                        g.DrawPath(Focused ? accentPen : unfocusedAccentPen, path);
                }
                g.SmoothingMode = SmoothingMode.Default;
            }

            var item = Items[i];
            int iconX = r.X + (r.Width - iconSize) / 2;
            int iconY = r.Y + iconTop;

            Bitmap img;
            if (cache.TryGet(item.File, out img))
            {
                if (img != null)
                {
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.DrawImageUnscaled(img, iconX, iconY);
                }
            }
            else
            {
                if (placeholderBmp != null)
                    g.DrawImageUnscaled(placeholderBmp, iconX, iconY);
                loader.Request(item.File);
            }

            TextRenderer.DrawText(g, item.Name, Font,
                new Rectangle(r.X + textPad, r.Y + textTop, r.Width - textPad * 2, textHeight),
                theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    public static GraphicsPath Round(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0)
        {
            p.AddRectangle(r);
            return p;
        }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Layout_();
    }

    protected override void OnScroll(ScrollEventArgs e)
    {
        base.OnScroll(e);
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if ((Control.ModifierKeys & Keys.Control) != 0)
        {
            if (e.Delta != 0 && ZoomRequested != null)
                ZoomRequested(e.Delta > 0 ? 1 : -1);
            return;
        }
        if (MaxScrollY <= 0) return;
        int step = Math.Max(Px(28), (Cell * 2) / 3);
        int deltaY = (int)Math.Round(e.Delta * (double)step / 120.0);
        int currentY = -AutoScrollPosition.Y;
        int nextY = Math.Max(0, Math.Min(MaxScrollY, currentY - deltaY));
        if (nextY != currentY)
        {
            AutoScrollPosition = new Point(0, nextY);
            hover = HitTest(e.Location);
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (hover >= 0)
        {
            int prev = hover;
            hover = -1;
            InvalidateCell(prev);
        }
        lastTipIndex = -1;
        tip.SetToolTip(this, string.Empty);
        base.OnMouseLeave(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = HitTest(e.Location);
        if (h != hover)
        {
            int prev = hover;
            hover = h;
            InvalidateCell(prev);
            InvalidateCell(hover);
            if (hover >= 0 && hover != lastTipIndex)
            {
                lastTipIndex = hover;
                var it = Items[hover];
                tip.SetToolTip(this, it.Name + "\r\n" + it.Category);
            }
            else if (hover < 0)
            {
                lastTipIndex = -1;
                tip.SetToolTip(this, string.Empty);
            }
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        int h = HitTest(e.Location);
        if (h >= 0 && h != selected)
        {
            int prev = selected;
            selected = h;
            InvalidateCell(prev);
            InvalidateCell(selected);
            Changed();
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            int h = HitTest(e.Location);
            if (h >= 0)
            {
                selected = h;
                if (Chosen != null) Chosen(Items[h]);
            }
        }
        base.OnMouseDoubleClick(e);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        InvalidateCell(selected);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        InvalidateCell(selected);
    }

    protected override bool IsInputKey(Keys k)
    {
        return k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down
            || k == Keys.Home || k == Keys.End || k == Keys.PageUp || k == Keys.PageDown
            || base.IsInputKey(k);
    }

    public void SelectFirst()
    {
        if (Items.Count == 0) return;
        if (selected < 0)
        {
            selected = 0;
            EnsureVisible(selected);
            InvalidateCell(selected);
            Changed();
        }
        else
        {
            EnsureVisible(selected);
            InvalidateCell(selected);
        }
    }

    void EnsureVisible(int index)
    {
        if (index < 0 || index >= Items.Count) return;
        int top = Pad + (index / Columns) * Cell;
        int bottom = top + Cell;
        int viewTop = -AutoScrollPosition.Y;
        int viewBottom = viewTop + ClientSize.Height;
        if (top < viewTop)
        {
            AutoScrollPosition = new Point(0, Math.Max(0, top - Pad));
            Invalidate();
        }
        else if (bottom > viewBottom)
        {
            AutoScrollPosition = new Point(0, Math.Min(MaxScrollY, bottom - ClientSize.Height + Pad));
            Invalidate();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        int cols = Columns;
        int page = Math.Max(1, ClientSize.Height / Cell) * cols;
        int step = e.KeyCode == Keys.Left ? -1
            : e.KeyCode == Keys.Right ? 1
            : e.KeyCode == Keys.Up ? -cols
            : e.KeyCode == Keys.Down ? cols
            : e.KeyCode == Keys.PageUp ? -page
            : e.KeyCode == Keys.PageDown ? page
            : e.KeyCode == Keys.Home ? -Items.Count
            : e.KeyCode == Keys.End ? Items.Count
            : 0;

        if (step != 0 && Items.Count > 0)
        {
            int prev = selected;
            selected = selected < 0 && e.KeyCode != Keys.End
                ? 0
                : Math.Max(0, Math.Min(Items.Count - 1, (selected < 0 ? 0 : selected) + step));
            EnsureVisible(selected);
            if (prev != selected)
            {
                InvalidateCell(prev);
                InvalidateCell(selected);
                Changed();
            }
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            repaintTimer.Stop();
            repaintTimer.Dispose();
            loader.Dispose();
            cache.Dispose();
            tip.Dispose();
            DisposeGdiResources();
        }
        base.Dispose(disposing);
    }
}

// Double-buffered category sidebar with hover tracking.
sealed class CategoryListBox : ListBox
{
    public int HoverIndex = -1;

    public CategoryListBox()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int idx = IndexFromPoint(e.Location);
        if (idx != HoverIndex)
        {
            int prev = HoverIndex;
            HoverIndex = idx;
            InvalidateItem(prev);
            InvalidateItem(HoverIndex);
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (HoverIndex >= 0)
        {
            int prev = HoverIndex;
            HoverIndex = -1;
            InvalidateItem(prev);
        }
        base.OnMouseLeave(e);
    }

    void InvalidateItem(int idx)
    {
        if (idx >= 0 && idx < Items.Count)
            Invalidate(GetItemRectangle(idx));
    }
}

// Small double-buffered preview box in the footer showing the selected icon.
// Looks up the thumbnail live on paint so it can never reference an evicted/disposed Bitmap.
sealed class PreviewBox : Control
{
    readonly Func<string, Bitmap> getThumb;
    string currentFile;

    public PreviewBox(Func<string, Bitmap> getThumb)
    {
        this.getThumb = getThumb;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        TabStop = false;
    }

    public void SetFile(string file)
    {
        if (string.Equals(currentFile, file, StringComparison.OrdinalIgnoreCase)) return;
        currentFile = file;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (string.IsNullOrEmpty(currentFile)) return;
        Bitmap bmp = getThumb(currentFile);
        if (bmp == null) return;
        var g = e.Graphics;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        int s = Math.Min(ClientSize.Width, ClientSize.Height);
        int x = (ClientSize.Width - s) / 2;
        int y = (ClientSize.Height - s) / 2;
        g.DrawImage(bmp, x, y, s, s);
    }
}

class PickerForm : Form
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr h, string app, string ids);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    const int WM_DPICHANGED = 0x02E0;
    const string RecentName = "Recently used";
    static readonly char[] SearchSep = { ' ' };
    static readonly char[] InvalidRecentChars = { '\r', '\n', '\0' };
    static readonly string[] FolderColors = { "Plain colors", "Yellow", "Orange", "Red", "Pink", "Purple", "Blue", "Teal", "Green", "Brown", "Gray", "White", "Black" };
    static readonly object DriveTypeGate = new object();
    static readonly Dictionary<string, bool> DriveNetworkCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

    readonly Theme theme = Theme.Current();
    readonly string pack, target;
    readonly Action<string, int> apply;
    readonly List<Item> all = new List<Item>(3200);
    readonly Dictionary<string, List<Item>> categories = new Dictionary<string, List<Item>>();
    readonly HashSet<string> colorWords = new HashSet<string>(StringComparer.Ordinal);
    readonly object scanGate = new object();
    List<KeyValuePair<string, List<Item>>> pendingScanResults;
    bool bgScanApplied;
    volatile bool scanCancelled;
    bool updatingSidebar;

    readonly SolidBrush sbHoverBrush;
    readonly SolidBrush sbCardBrush;
    readonly SolidBrush sbPanelBrush;
    readonly SolidBrush sbAccentBrush;

    readonly Panel topPanel = new Panel();
    readonly Panel searchBoxWrap = new Panel();
    readonly TextBox search = new TextBox();
    readonly Button clearSearchBtn = new Button();
    readonly FlowLayoutPanel topRightPanel = new FlowLayoutPanel();
    readonly Button clearRecentBtn = new Button();
    readonly Button[] zoomButtons = new Button[3];
    readonly CategoryListBox sidebar = new CategoryListBox();
    readonly ContextMenuStrip recentMenu = new ContextMenuStrip();
    readonly ToolStripMenuItem clearRecentMenuItem = new ToolStripMenuItem("Clear recently used");
    readonly ToolTip uiTip = new ToolTip();
    readonly Panel bottomPanel = new Panel();
    readonly PreviewBox preview;
    readonly Label status = new Label();
    readonly FlowLayoutPanel buttons = new FlowLayoutPanel();
    readonly Button browseButton;
    readonly Button defaultButton;
    readonly Button cancelButton;
    readonly Button applyButton;
    readonly IconGrid grid;
    readonly System.Windows.Forms.Timer filterTimer = new System.Windows.Forms.Timer();

    Font uiFont;
    Font searchFont;
    Font countFont;
    Icon ownedIcon;
    float scale;
    bool filterPending;

    int Px(int v) { return Math.Max(1, (int)Math.Round(v * scale)); }
    string RecentFile { get { return Path.Combine(pack, @"Folder color menu\recent.txt"); } }

    public PickerForm(string pack, string target, Action<string, int> apply)
    {
        this.pack = pack;
        this.target = target;
        this.apply = apply;
        scale = ReadInitialScale();

        string targetLabel = Directory.Exists(target)
            ? Path.GetFileName(target.TrimEnd('\\'))
            : Path.GetFileNameWithoutExtension(target);
        Text = "Change icon \u2013 " + (string.IsNullOrEmpty(targetLabel) ? target : targetLabel);

        uiFont = new Font("Segoe UI", 9f);
        searchFont = new Font("Segoe UI", 10.5f);
        countFont = new Font("Segoe UI", 8.25f);
        sbHoverBrush = new SolidBrush(theme.Hover);
        sbCardBrush = new SolidBrush(theme.Card);
        sbPanelBrush = new SolidBrush(theme.Panel);
        sbAccentBrush = new SolidBrush(theme.Accent);

        Font = uiFont;
        BackColor = theme.Back;
        ForeColor = theme.Text;
        ClientSize = new Size(Px(880), Px(590));
        MinimumSize = new Size(Px(620), Px(420));
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;

        try
        {
            string iconPath = Path.Combine(pack, @"1 Win11 Folders\Plain colors\Purple.ico");
            if (File.Exists(iconPath))
            {
                ownedIcon = new Icon(iconPath);
                Icon = ownedIcon;
            }
        }
        catch { }

        filterTimer.Interval = 90;
        filterTimer.Tick += (s, e) => { filterTimer.Stop(); filterPending = false; Filter(); };

        grid = new IconGrid(theme, scale) { Dock = DockStyle.Fill, Font = uiFont, TabIndex = 2 };
        preview = new PreviewBox(grid.GetCachedThumb);
        grid.Chosen += i => Use(i.File, 0, true);
        grid.SelectionChanged += UpdateSelectionUi;
        grid.ThumbsUpdated += () => { if (preview.Visible) preview.Invalidate(); };
        grid.ZoomRequested += delta => SetZoomLevel(grid.ZoomLevel + delta);

        uiTip.InitialDelay = 400;
        uiTip.ReshowDelay = 200;
        uiTip.AutoPopDelay = 4000;

        // Top search bar with clean focus border, clear button, optional Clear recent, and S/M/L zoom.
        topPanel.Dock = DockStyle.Top;
        topPanel.BackColor = theme.Back;

        searchBoxWrap.Dock = DockStyle.Fill;
        searchBoxWrap.BackColor = theme.Card;
        searchBoxWrap.Paint += (s, e) =>
        {
            var r = new Rectangle(0, 0, searchBoxWrap.Width - 1, searchBoxWrap.Height - 1);
            using (var pen = new Pen(search.Focused ? theme.Accent : theme.Border, 1f))
                e.Graphics.DrawRectangle(pen, r);
        };

        search.BorderStyle = BorderStyle.None;
        search.Font = searchFont;
        search.BackColor = theme.Card;
        search.ForeColor = theme.Text;
        search.Dock = DockStyle.Fill;
        search.TabIndex = 0;
        search.GotFocus += (s, e) => searchBoxWrap.Invalidate();
        search.LostFocus += (s, e) => searchBoxWrap.Invalidate();
        search.TextChanged += OnSearchTextChanged;

        clearSearchBtn.Text = "\u2715";
        clearSearchBtn.Dock = DockStyle.Right;
        clearSearchBtn.FlatStyle = FlatStyle.Flat;
        clearSearchBtn.FlatAppearance.BorderSize = 0;
        clearSearchBtn.FlatAppearance.MouseOverBackColor = theme.Hover;
        clearSearchBtn.FlatAppearance.MouseDownBackColor = theme.Hover;
        clearSearchBtn.BackColor = theme.Card;
        clearSearchBtn.ForeColor = theme.Dim;
        clearSearchBtn.TabStop = false;
        clearSearchBtn.Visible = false;
        clearSearchBtn.Cursor = Cursors.Hand;
        clearSearchBtn.Click += (s, e) => { search.Clear(); search.Focus(); };

        searchBoxWrap.Controls.Add(search);
        searchBoxWrap.Controls.Add(clearSearchBtn);

        topRightPanel.Dock = DockStyle.Right;
        topRightPanel.AutoSize = true;
        topRightPanel.WrapContents = false;
        topRightPanel.BackColor = theme.Back;

        clearRecentBtn.Text = "Clear recent";
        clearRecentBtn.AutoSize = true;
        clearRecentBtn.FlatStyle = FlatStyle.Flat;
        clearRecentBtn.FlatAppearance.BorderSize = 1;
        clearRecentBtn.FlatAppearance.BorderColor = theme.Border;
        clearRecentBtn.FlatAppearance.MouseOverBackColor = theme.Hover;
        clearRecentBtn.FlatAppearance.MouseDownBackColor = theme.Hover;
        clearRecentBtn.BackColor = theme.Card;
        clearRecentBtn.ForeColor = theme.Text;
        clearRecentBtn.TabStop = false;
        clearRecentBtn.Visible = false;
        clearRecentBtn.Cursor = Cursors.Hand;
        clearRecentBtn.Click += (s, e) => ClearRecent();
        uiTip.SetToolTip(clearRecentBtn, "Clear recently used icons");
        topRightPanel.Controls.Add(clearRecentBtn);

        string[] zoomLabels = { "S", "M", "L" };
        string[] zoomTips = { "Small icons (Ctrl+-)", "Medium icons (Ctrl+0)", "Large icons (Ctrl++)" };
        for (int z = 0; z < 3; z++)
        {
            int level = z;
            var zb = new Button
            {
                Text = zoomLabels[z],
                FlatStyle = FlatStyle.Flat,
                TabStop = false,
                Cursor = Cursors.Hand
            };
            zb.FlatAppearance.BorderSize = 1;
            zb.Click += (s, e) => SetZoomLevel(level);
            uiTip.SetToolTip(zb, zoomTips[z]);
            zoomButtons[z] = zb;
            topRightPanel.Controls.Add(zb);
        }
        StyleZoomButtons();

        topPanel.Controls.Add(searchBoxWrap);
        topPanel.Controls.Add(topRightPanel);

        // Sidebar + right-click context menu on "Recently used".
        clearRecentMenuItem.Click += (s, e) => ClearRecent();
        recentMenu.Items.Add(clearRecentMenuItem);
        if (theme.Dark)
        {
            recentMenu.BackColor = theme.Card;
            recentMenu.ForeColor = theme.Text;
        }

        sidebar.Dock = DockStyle.Left;
        sidebar.BorderStyle = BorderStyle.None;
        sidebar.BackColor = theme.Panel;
        sidebar.DrawMode = DrawMode.OwnerDrawFixed;
        sidebar.IntegralHeight = false;
        sidebar.TabIndex = 1;
        sidebar.DrawItem += DrawCategory;
        sidebar.SelectedIndexChanged += (s, e) =>
        {
            if (updatingSidebar) return;
            if (search.Text.Length > 0) search.Clear();
            else Filter();
        };
        sidebar.Click += (s, e) => { if (search.Text.Length > 0) search.Clear(); };
        sidebar.MouseUp += (s, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            int idx = sidebar.IndexFromPoint(e.Location);
            if (idx >= 0 && idx < sidebar.Items.Count && string.Equals(sidebar.Items[idx] as string, RecentName, StringComparison.Ordinal))
            {
                List<Item> rec;
                clearRecentMenuItem.Enabled = categories.TryGetValue(RecentName, out rec) && rec.Count > 0;
                recentMenu.Show(sidebar, e.Location);
            }
        };

        // Bottom footer bar with preview, status, and action buttons.
        bottomPanel.Dock = DockStyle.Bottom;
        bottomPanel.BackColor = theme.Panel;
        bottomPanel.Paint += (s, e) =>
        {
            using (var pen = new Pen(theme.Border, 1f))
                e.Graphics.DrawLine(pen, 0, 0, bottomPanel.Width, 0);
        };

        preview.Dock = DockStyle.Left;
        preview.BackColor = theme.Panel;

        status.Dock = DockStyle.Fill;
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.ForeColor = theme.Dim;
        status.UseMnemonic = false;
        status.AutoEllipsis = true;

        buttons.Dock = DockStyle.Right;
        buttons.AutoSize = true;
        buttons.WrapContents = false;
        buttons.BackColor = theme.Panel;

        browseButton = MakeButton("Browse\u2026", Browse, 3);
        defaultButton = MakeButton("Default icon", () => Use(null, 0, false), 4);
        cancelButton = MakeButton("Cancel", Close, 5);
        applyButton = MakeButton("Apply", () => { if (grid.Selected != null) Use(grid.Selected.File, 0, true); }, 6);
        applyButton.EnabledChanged += (s, e) => StyleApplyButton();
        applyButton.Enabled = false;
        StyleApplyButton();

        buttons.Controls.Add(browseButton);
        buttons.Controls.Add(defaultButton);
        buttons.Controls.Add(cancelButton);
        buttons.Controls.Add(applyButton);

        bottomPanel.Controls.Add(status);
        bottomPanel.Controls.Add(preview);
        bottomPanel.Controls.Add(buttons);

        Controls.Add(grid);
        Controls.Add(sidebar);
        Controls.Add(topPanel);
        Controls.Add(bottomPanel);

        ApplyLayoutMetrics();

        string initialCategory = ScanInitial();
        foreach (var name in categories.Keys) sidebar.Items.Add(name);
        if (sidebar.Items.Count > 0)
            sidebar.SelectedIndex = categories[RecentName].Count > 0 ? 0 : Math.Max(0, sidebar.Items.IndexOf(initialCategory));
        StartBackgroundScan(initialCategory);
    }

    static float ReadInitialScale()
    {
        using (var g = Graphics.FromHwnd(IntPtr.Zero))
            return g.DpiX / 96f;
    }

    void ApplyLayoutMetrics()
    {
        topPanel.Height = Px(54);
        topPanel.Padding = new Padding(Px(12), Px(12), Px(12), Px(8));
        searchBoxWrap.Padding = new Padding(Px(10), Px(6), Px(4), Px(4));
        clearSearchBtn.Width = Px(28);
        topRightPanel.Padding = new Padding(Px(8), 0, 0, 0);

        int barHeight = Px(34);
        clearRecentBtn.Height = barHeight;
        clearRecentBtn.MinimumSize = new Size(Px(82), barHeight);
        clearRecentBtn.Margin = new Padding(0, 0, Px(8), 0);

        int zbW = Px(30);
        for (int z = 0; z < zoomButtons.Length; z++)
        {
            zoomButtons[z].Size = new Size(zbW, barHeight);
            zoomButtons[z].Margin = new Padding(z == 0 ? 0 : Px(2), 0, 0, 0);
        }

        sidebar.Width = Px(220);
        sidebar.ItemHeight = Px(30);

        bottomPanel.Height = Px(56);
        bottomPanel.Padding = new Padding(Px(12), Px(11), Px(12), Px(11));
        preview.Width = Px(36);
        preview.Margin = new Padding(0, 0, Px(8), 0);
        status.Padding = new Padding(Px(8), 0, Px(8), 0);

        ApplyButtonMetrics(browseButton);
        ApplyButtonMetrics(defaultButton);
        ApplyButtonMetrics(cancelButton);
        ApplyButtonMetrics(applyButton);
    }

    void ApplyButtonMetrics(Button b)
    {
        b.Height = Px(32);
        b.MinimumSize = new Size(Px(88), Px(32));
        b.Margin = new Padding(Px(6), 0, 0, 0);
    }

    Button MakeButton(string text, Action click, int tabIndex)
    {
        var b = new Button
        {
            Text = text,
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            BackColor = theme.Card,
            ForeColor = theme.Text,
            TabIndex = tabIndex,
            Cursor = Cursors.Hand
        };
        b.FlatAppearance.BorderSize = 1;
        b.FlatAppearance.BorderColor = theme.Border;
        b.FlatAppearance.MouseOverBackColor = theme.Hover;
        b.FlatAppearance.MouseDownBackColor = theme.Hover;
        b.Click += (s, e) => click();
        return b;
    }

    void SetZoomLevel(int level)
    {
        int clamped = Math.Max(0, Math.Min(2, level));
        if (clamped == grid.ZoomLevel) return;
        grid.SetZoom(clamped);
        StyleZoomButtons();
        if (preview.Visible) preview.Invalidate();
    }

    void StyleZoomButtons()
    {
        int cur = grid.ZoomLevel;
        for (int z = 0; z < zoomButtons.Length; z++)
        {
            var b = zoomButtons[z];
            bool active = z == cur;
            b.BackColor = active ? theme.Accent : theme.Card;
            b.ForeColor = active ? theme.AccentText : theme.Dim;
            b.FlatAppearance.BorderColor = active ? theme.Accent : theme.Border;
            b.FlatAppearance.MouseOverBackColor = active ? theme.AccentHover : theme.Hover;
            b.FlatAppearance.MouseDownBackColor = active ? theme.AccentHover : theme.Hover;
        }
    }

    void UpdateClearRecentVisibility()
    {
        List<Item> rec;
        bool hasRecent = categories.TryGetValue(RecentName, out rec) && rec.Count > 0;
        bool viewingRecent = search.Text.Trim().Length == 0
            && string.Equals(sidebar.SelectedItem as string, RecentName, StringComparison.Ordinal);
        clearRecentBtn.Visible = hasRecent && viewingRecent;
    }

    void ClearRecent()
    {
        List<Item> rec;
        if (!categories.TryGetValue(RecentName, out rec) || rec.Count == 0) return;

        WithRecentMutex(() =>
        {
            string temp = RecentFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                if (File.Exists(RecentFile))
                {
                    File.WriteAllLines(temp, new string[0]);
                    try { File.Replace(temp, RecentFile, null, true); }
                    catch (IOException) { File.Copy(temp, RecentFile, true); TryCleanupTemp(temp); }
                }
            }
            catch (IOException) { TryCleanupTemp(temp); }
            catch (UnauthorizedAccessException) { TryCleanupTemp(temp); }
        });

        rec.Clear();
        sidebar.Invalidate();
        UpdateClearRecentVisibility();
        if (search.Text.Trim().Length == 0
            && string.Equals(sidebar.SelectedItem as string, RecentName, StringComparison.Ordinal))
        {
            Filter();
        }
    }

    void StyleApplyButton()
    {
        if (applyButton.Enabled)
        {
            applyButton.BackColor = theme.Accent;
            applyButton.ForeColor = theme.AccentText;
            applyButton.FlatAppearance.BorderColor = theme.Accent;
            applyButton.FlatAppearance.MouseOverBackColor = theme.AccentHover;
            applyButton.FlatAppearance.MouseDownBackColor = theme.AccentHover;
        }
        else
        {
            applyButton.BackColor = theme.Card;
            applyButton.ForeColor = theme.Dim;
            applyButton.FlatAppearance.BorderColor = theme.Border;
            applyButton.FlatAppearance.MouseOverBackColor = theme.Card;
            applyButton.FlatAppearance.MouseDownBackColor = theme.Card;
        }
    }

    void UpdateSelectionUi()
    {
        var i = grid.Selected;
        applyButton.Enabled = i != null;
        if (i != null)
        {
            status.Text = i.Name + "  \u00b7  " + i.Category;
            preview.Visible = true;
            preview.SetFile(i.File);
        }
        else
        {
            int n = grid.Items.Count;
            status.Text = search.Text.Trim().Length > 0
                ? n + (n == 1 ? " match" : " matches")
                : n + (n == 1 ? " icon" : " icons");
            preview.SetFile(null);
            preview.Visible = false;
        }
    }

    void OnSearchTextChanged(object sender, EventArgs e)
    {
        clearSearchBtn.Visible = search.Text.Length > 0;
        filterTimer.Stop();
        if (search.Text.Length == 0)
        {
            filterPending = false;
            Filter();
        }
        else
        {
            filterPending = true;
            filterTimer.Start();
        }
    }

    void FlushPendingFilter()
    {
        if (!filterPending) return;
        filterTimer.Stop();
        filterPending = false;
        Filter();
    }

    static string FolderCategoryName(string folderColor)
    {
        return folderColor == "Plain colors" ? "Folders: Plain" : "Folders: " + folderColor;
    }

    string ScanInitial()
    {
        var recent = new List<Item>();
        categories[RecentName] = recent;
        LoadRecent(recent);

        var folders = Path.Combine(pack, "1 Win11 Folders");
        string initialColor = null;
        string initialCategory = RecentName;
        for (int i = 0; i < FolderColors.Length; i++)
        {
            string c = FolderColors[i];
            string cat = FolderCategoryName(c);
            colorWords.Add(cat.Substring(9).ToLowerInvariant());
        }

        string yellowDir = Path.Combine(folders, "Yellow");
        if (Directory.Exists(yellowDir))
        {
            initialColor = "Yellow";
        }
        else
        {
            for (int i = 0; i < FolderColors.Length; i++)
            {
                if (Directory.Exists(Path.Combine(folders, FolderColors[i])))
                {
                    initialColor = FolderColors[i];
                    break;
                }
            }
        }

        if (initialColor != null)
        {
            initialCategory = FolderCategoryName(initialColor);
            var items = ScanDirectory(initialCategory, Path.Combine(folders, initialColor));
            if (items != null)
            {
                categories[initialCategory] = items;
                all.AddRange(items);
            }
        }

        return initialCategory;
    }

    void StartBackgroundScan(string alreadyScannedCategory)
    {
        var worker = new Thread(() =>
        {
            var results = new List<KeyValuePair<string, List<Item>>>(32);
            var folders = Path.Combine(pack, "1 Win11 Folders");
            for (int i = 0; i < FolderColors.Length; i++)
            {
                if (scanCancelled) return;
                string c = FolderColors[i];
                string cat = FolderCategoryName(c);
                if (string.Equals(cat, alreadyScannedCategory, StringComparison.Ordinal)) continue;
                var items = ScanDirectory(cat, Path.Combine(folders, c));
                if (items != null)
                    results.Add(new KeyValuePair<string, List<Item>>(cat, items));
            }

            foreach (var root in new[] { "2 Colorful 3D", "3 Windows Native" })
            {
                if (scanCancelled) return;
                var dir = Path.Combine(pack, root);
                if (!Directory.Exists(dir)) continue;
                string[] subdirs;
                try { subdirs = Directory.GetDirectories(dir); }
                catch { continue; }
                Array.Sort(subdirs, StringComparer.OrdinalIgnoreCase);
                string prefix = root.StartsWith("2", StringComparison.Ordinal) ? "3D: " : "Windows: ";
                for (int i = 0; i < subdirs.Length; i++)
                {
                    if (scanCancelled) return;
                    var d = subdirs[i];
                    string cat = prefix + Path.GetFileName(d);
                    var items = ScanDirectory(cat, d);
                    if (items != null)
                        results.Add(new KeyValuePair<string, List<Item>>(cat, items));
                }
            }

            if (scanCancelled) return;
            lock (scanGate)
            {
                pendingScanResults = results;
            }
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke((Action)ApplyBackgroundScanResults); }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        })
        {
            IsBackground = true,
            Name = "IconPackScanner"
        };
        worker.Start();
    }

    void ApplyBackgroundScanResults()
    {
        if (IsDisposed || scanCancelled) return;
        List<KeyValuePair<string, List<Item>>> results;
        lock (scanGate)
        {
            if (bgScanApplied || pendingScanResults == null) return;
            results = pendingScanResults;
            pendingScanResults = null;
            bgScanApplied = true;
        }

        for (int i = 0; i < results.Count; i++)
        {
            var kv = results[i];
            if (!categories.ContainsKey(kv.Key))
            {
                categories[kv.Key] = kv.Value;
                all.AddRange(kv.Value);
            }
        }

        // Rebuild sidebar in canonical order while preserving the active selection.
        string currentCat = sidebar.SelectedItem as string;
        var ordered = new List<string>(categories.Count);
        ordered.Add(RecentName);
        for (int i = 0; i < FolderColors.Length; i++)
        {
            string cat = FolderCategoryName(FolderColors[i]);
            if (categories.ContainsKey(cat)) ordered.Add(cat);
        }
        for (int i = 0; i < results.Count; i++)
        {
            string cat = results[i].Key;
            if (!cat.StartsWith("Folders: ", StringComparison.Ordinal) && categories.ContainsKey(cat))
                ordered.Add(cat);
        }

        updatingSidebar = true;
        sidebar.BeginUpdate();
        try
        {
            sidebar.Items.Clear();
            for (int i = 0; i < ordered.Count; i++)
                sidebar.Items.Add(ordered[i]);

            int targetIdx = currentCat != null ? sidebar.Items.IndexOf(currentCat) : -1;
            if (targetIdx < 0 && sidebar.Items.Count > 0)
                targetIdx = categories[RecentName].Count > 0 ? 0 : Math.Max(0, sidebar.Items.IndexOf("Folders: Yellow"));
            if (targetIdx >= 0)
                sidebar.SelectedIndex = targetIdx;
        }
        finally
        {
            sidebar.EndUpdate();
            updatingSidebar = false;
        }
        sidebar.Invalidate();

        if (search.Text.Trim().Length > 0 || (currentCat == null && sidebar.SelectedIndex >= 0))
            Filter();
    }

    void LoadRecent(List<Item> recent)
    {
        try
        {
            if (!File.Exists(RecentFile)) return;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var lines = File.ReadAllLines(RecentFile);
            for (int i = 0; i < lines.Length; i++)
            {
                string f = lines[i].Trim();
                if (f.Length == 0 || f.IndexOfAny(InvalidRecentChars) >= 0 || !seen.Add(f) || IsNetwork(f) || !File.Exists(f)) continue;
                string name = Path.GetFileNameWithoutExtension(f);
                recent.Add(new Item
                {
                    Name = name,
                    File = f,
                    Category = RecentName,
                    SearchKey = (name + " " + RecentName).ToLowerInvariant(),
                    IsExtraColorFolder = false
                });
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // An offline server would stall every later launch.
    static bool IsNetwork(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)) return true;
        try
        {
            string root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root)) return false;
            if (root.StartsWith(@"\\", StringComparison.Ordinal) || root.StartsWith("//", StringComparison.Ordinal)) return true;

            bool cached;
            lock (DriveTypeGate)
            {
                if (DriveNetworkCache.TryGetValue(root, out cached))
                    return cached;
            }
            bool isNet = new DriveInfo(root).DriveType == DriveType.Network;
            lock (DriveTypeGate)
            {
                DriveNetworkCache[root] = isNet;
            }
            return isNet;
        }
        catch (ArgumentException) { return false; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (NotSupportedException) { return false; }
    }

    static List<Item> ScanDirectory(string category, string dir)
    {
        if (!Directory.Exists(dir)) return null;
        string[] files;
        try { files = Directory.GetFiles(dir, "*.ico"); }
        catch { return null; }

        bool extraColor = category.StartsWith("Folders: ", StringComparison.Ordinal)
            && category != "Folders: Yellow" && category != "Folders: Plain";
        string catLower = category.ToLowerInvariant();
        var items = new List<Item>(files.Length);
        for (int i = 0; i < files.Length; i++)
        {
            string f = files[i];
            string name = Path.GetFileNameWithoutExtension(f);
            items.Add(new Item
            {
                Name = name,
                File = f,
                Category = category,
                SearchKey = name.ToLowerInvariant() + " " + catLower,
                IsExtraColorFolder = extraColor
            });
        }
        items.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        return items;
    }

    // Every typed word must appear in the name or category. A search without a color shows yellow folders only,
    // otherwise each symbol would be listed twelve times.
    void Filter()
    {
        UpdateClearRecentVisibility();
        string rawQuery = search.Text.Trim();
        if (rawQuery.Length == 0)
        {
            var key = sidebar.SelectedItem as string;
            List<Item> list = (key != null && categories.ContainsKey(key)) ? categories[key] : new List<Item>();
            string empty = key == RecentName ? "No recently used icons yet" : "No icons in this category";
            grid.Show(list, empty);
            return;
        }

        var words = rawQuery.ToLowerInvariant().Split(SearchSep, StringSplitOptions.RemoveEmptyEntries);
        bool hasColor = false;
        for (int w = 0; w < words.Length; w++)
        {
            if (colorWords.Contains(words[w])) { hasColor = true; break; }
        }

        var matches = new List<Item>(64);
        for (int i = 0; i < all.Count; i++)
        {
            var item = all[i];
            if (!hasColor && item.IsExtraColorFolder) continue;

            bool ok = true;
            for (int w = 0; w < words.Length; w++)
            {
                if (item.SearchKey.IndexOf(words[w], StringComparison.Ordinal) < 0)
                {
                    ok = false;
                    break;
                }
            }
            if (ok) matches.Add(item);
        }

        grid.Show(matches, "No icons match \"" + rawQuery + "\" \u2014 press Esc to clear");
    }

    void DrawCategory(object sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= sidebar.Items.Count) return;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        bool hovered = e.Index == sidebar.HoverIndex && !selected;

        SolidBrush bgBrush = selected ? sbHoverBrush : (hovered ? sbCardBrush : sbPanelBrush);
        e.Graphics.FillRectangle(bgBrush, e.Bounds);

        if (selected)
            e.Graphics.FillRectangle(sbAccentBrush, e.Bounds.X, e.Bounds.Y + Px(7), Px(3), e.Bounds.Height - Px(14));

        string name = (string)sidebar.Items[e.Index];
        List<Item> list;
        int count = categories.TryGetValue(name, out list) ? list.Count : 0;
        string countText = count.ToString();

        int countWidth = Px(40);
        var textRect = new Rectangle(e.Bounds.X + Px(12), e.Bounds.Y, e.Bounds.Width - Px(16) - countWidth, e.Bounds.Height);
        var countRect = new Rectangle(e.Bounds.Right - countWidth - Px(8), e.Bounds.Y, countWidth, e.Bounds.Height);

        TextRenderer.DrawText(e.Graphics, name, uiFont, textRect, theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(e.Graphics, countText, countFont, countRect, theme.Dim,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix);
    }

    void Browse()
    {
        using (var d = new OpenFileDialog { Filter = "Icons (*.ico;*.dll;*.exe)|*.ico;*.dll;*.exe", InitialDirectory = pack })
        {
            if (d.ShowDialog(this) != DialogResult.OK) return;
            if (d.FileName.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)) { Use(d.FileName, 0, true); return; }
            var path = new System.Text.StringBuilder(d.FileName, 1024);
            int index = 0;
            if (FolderColor.PickIconDlg(Handle, path, (uint)path.Capacity, ref index) != 0)
                Use(path.ToString(), index, false);
        }
    }

    void Use(string file, int index, bool remember)
    {
        try
        {
            apply(file, index);
            if (remember && !string.IsNullOrEmpty(file) && !IsNetwork(file)) Remember(file);
            Close();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Change icon"); }
    }

    static string PackHash(string path)
    {
        string normalized = path ?? string.Empty;
        try { normalized = Path.GetFullPath(normalized).TrimEnd('\\', '/').ToLowerInvariant(); }
        catch { normalized = normalized.ToLowerInvariant(); }
        using (var sha = SHA256.Create())
        {
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(normalized));
            var sb = new StringBuilder(16);
            for (int i = 0; i < 8; i++)
                sb.Append(hash[i].ToString("x2"));
            return sb.ToString();
        }
    }

    void WithRecentMutex(Action action)
    {
        string name = @"Local\WinIconPack_Recent_" + PackHash(pack);
        try
        {
            using (var mutex = new Mutex(false, name))
            {
                bool acquired = false;
                try
                {
                    try { acquired = mutex.WaitOne(3000); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired) return;
                    action();
                }
                finally
                {
                    if (acquired)
                    {
                        try { mutex.ReleaseMutex(); }
                        catch { }
                    }
                }
            }
        }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
    }

    // The icon is already applied by now, so a failure here is not worth an error.
    void Remember(string file)
    {
        if (string.IsNullOrEmpty(file)) return;
        if (file.IndexOfAny(InvalidRecentChars) >= 0) return;

        WithRecentMutex(() =>
        {
            string temp = RecentFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var entries = new List<string>(36);
                entries.Add(file);
                if (File.Exists(RecentFile))
                {
                    var old = File.ReadAllLines(RecentFile);
                    for (int i = 0; i < old.Length && entries.Count < 36; i++)
                    {
                        string line = old[i].Trim();
                        if (line.Length == 0 || line.IndexOfAny(InvalidRecentChars) >= 0) continue;
                        bool dup = false;
                        for (int j = 0; j < entries.Count; j++)
                        {
                            if (string.Equals(entries[j], line, StringComparison.OrdinalIgnoreCase)) { dup = true; break; }
                        }
                        if (!dup) entries.Add(line);
                    }
                }

                string dir = Path.GetDirectoryName(RecentFile);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) return;

                File.WriteAllLines(temp, entries.ToArray());
                if (File.Exists(RecentFile))
                {
                    try { File.Replace(temp, RecentFile, null, true); }
                    catch (IOException) { File.Copy(temp, RecentFile, true); TryCleanupTemp(temp); }
                }
                else
                {
                    File.Move(temp, RecentFile);
                }
            }
            catch (IOException)
            {
                TryCleanupTemp(temp);
            }
            catch (UnauthorizedAccessException)
            {
                TryCleanupTemp(temp);
            }
        });
    }

    static void TryCleanupTemp(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { }
    }

    void ApplyDpi(float newScale)
    {
        if (Math.Abs(scale - newScale) < 0.01f) return;
        scale = newScale;
        MinimumSize = new Size(Px(620), Px(420));
        ApplyLayoutMetrics();
        grid.SetScale(scale);
        sidebar.Invalidate();
        if (preview.Visible) preview.Invalidate();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        scanCancelled = true;
        filterTimer.Stop();
        grid.CancelLoading();
        base.OnFormClosing(e);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            uint dpi = GetDpiForWindow(Handle);
            if (dpi >= 96)
            {
                float newScale = dpi / 96f;
                if (Math.Abs(scale - newScale) >= 0.01f)
                {
                    SuspendLayout();
                    try
                    {
                        ClientSize = new Size(
                            Math.Max(1, (int)Math.Round(880 * newScale)),
                            Math.Max(1, (int)Math.Round(590 * newScale)));
                        ApplyDpi(newScale);
                    }
                    finally
                    {
                        ResumeLayout(true);
                    }
                }
            }
        }
        catch (EntryPointNotFoundException) { }

        int on = theme.Dark ? 1 : 0;
        if (DwmSetWindowAttribute(Handle, 20, ref on, 4) != 0)
            DwmSetWindowAttribute(Handle, 19, ref on, 4);

        if (theme.Dark)
        {
            SetWindowTheme(grid.Handle, "DarkMode_Explorer", null);
            SetWindowTheme(sidebar.Handle, "DarkMode_Explorer", null);
        }
        SendMessage(search.Handle, 0x1501, (IntPtr)1, "Search all icons (try \"blue code\" or \"rocket\")");

        ApplyBackgroundScanResults();
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == WM_DPICHANGED && m.LParam != IntPtr.Zero)
        {
            int newDpi = (int)(m.WParam.ToInt64() & 0xFFFF);
            if (newDpi >= 96)
            {
                var rect = (RECT)Marshal.PtrToStructure(m.LParam, typeof(RECT));
                SuspendLayout();
                try
                {
                    Bounds = new Rectangle(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
                    ApplyDpi(newDpi / 96f);
                }
                finally
                {
                    ResumeLayout(true);
                }
            }
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Activate();
        search.Focus();
    }

    protected override bool ProcessCmdKey(ref Message m, Keys key)
    {
        if (key == (Keys.Control | Keys.F))
        {
            search.Focus();
            search.SelectAll();
            return true;
        }
        if (key == (Keys.Control | Keys.Oemplus) || key == (Keys.Control | Keys.Add))
        {
            SetZoomLevel(grid.ZoomLevel + 1);
            return true;
        }
        if (key == (Keys.Control | Keys.OemMinus) || key == (Keys.Control | Keys.Subtract))
        {
            SetZoomLevel(grid.ZoomLevel - 1);
            return true;
        }
        if (key == (Keys.Control | Keys.D0) || key == (Keys.Control | Keys.NumPad0))
        {
            SetZoomLevel(1);
            return true;
        }
        if (key == Keys.Escape)
        {
            if (search.Text.Length > 0) search.Clear();
            else Close();
            return true;
        }
        if (key == Keys.Enter && !(ActiveControl is Button))
        {
            FlushPendingFilter();
            var i = grid.Selected ?? (search.Text.Length > 0 ? grid.Items.FirstOrDefault() : null);
            if (i != null) Use(i.File, 0, true);
            return true;
        }
        if (key == Keys.Down && search.Focused)
        {
            FlushPendingFilter();
            grid.Focus();
            grid.SelectFirst();
            return true;
        }
        return base.ProcessCmdKey(ref m, key);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            scanCancelled = true;
            filterTimer.Stop();
            filterTimer.Dispose();
            uiTip.Dispose();
            recentMenu.Dispose();
            if (ownedIcon != null) { ownedIcon.Dispose(); ownedIcon = null; }
            if (uiFont != null) { uiFont.Dispose(); uiFont = null; }
            if (searchFont != null) { searchFont.Dispose(); searchFont = null; }
            if (countFont != null) { countFont.Dispose(); countFont = null; }
            if (sbHoverBrush != null) sbHoverBrush.Dispose();
            if (sbCardBrush != null) sbCardBrush.Dispose();
            if (sbPanelBrush != null) sbPanelBrush.Dispose();
            if (sbAccentBrush != null) sbAccentBrush.Dispose();
        }
        base.Dispose(disposing);
    }
}
