// The "Change icon..." window: browse the Icon Pack by category, search, apply.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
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

// Fast, leak-free ICO thumbnail decoder. One FileStream open reads the ICO header, directory and chosen
// frame into a reusable per-thread buffer. PNG frames decode and scale through WIC (no GDI+ locks), with a
// GDI+ fallback. Uncompressed 32bpp BI_RGB DIB frames decode in safe managed code. Legacy 1/4/8bpp DIBs and
// 32bpp DIBs without alpha use PrivateExtractIcons with explicit DestroyIcon cleanup.
static class IconLoader
{
    const int MaxIconFileBytes = 16 * 1024 * 1024;
    const int MaxPngDimension = 4096;
    const int InitialReadBytes = 32 * 1024;
    const int MaxRetainedBufferBytes = 256 * 1024;

    const int FrameNone = 0;
    const int FramePng = 1;
    const int FrameOther = 2;

    const int WICDecodeMetadataCacheOnDemand = 0;
    const int WICBitmapDitherTypeNone = 0;
    const int WICBitmapPaletteTypeCustom = 0;
    const int WICBitmapInterpolationModeFant = 3;

    static readonly Guid ClsidWicImagingFactory = new Guid("cacaf262-9370-4615-a13b-9f5539da4c0a");
    static readonly Guid GuidContainerFormatPng = new Guid("1b7cfaf4-713f-473c-bbcd-6137425faeaf");
    static readonly Guid GuidWicPixelFormat32bppPBGRA = new Guid("6fddc324-4e03-4bfe-b185-3d77768dc910");
    static readonly byte[] ZeroBlock = new byte[4096];

    [ThreadStatic] static byte[] tsReadBuffer;
    [ThreadStatic] static byte[] tsPixelBuffer;
    [ThreadStatic] static IWICImagingFactory tsWicFactory;
    [ThreadStatic] static bool tsWicUnavailable;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint PrivateExtractIcons(string lpszFile, int nIconIndex, int cxIcon, int cyIcon,
        IntPtr[] phicon, uint[] piconid, uint nIcons, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DestroyIcon(IntPtr hIcon);

    // WIC COM interfaces (windowscodecs.dll). Only the vtable slots up to the last used method are declared;
    // *_Unused placeholders keep the slot order and are never called.
    [ComImport, Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICImagingFactory
    {
        void CreateDecoderFromFilename_Unused();
        void CreateDecoderFromStream_Unused();
        void CreateDecoderFromFileHandle_Unused();
        void CreateComponentInfo_Unused();
        [PreserveSig] int CreateDecoder([In] ref Guid guidContainerFormat, IntPtr pguidVendor, out IWICBitmapDecoder ppIDecoder);
        void CreateEncoder_Unused();
        void CreatePalette_Unused();
        [PreserveSig] int CreateFormatConverter(out IWICFormatConverter ppIFormatConverter);
        [PreserveSig] int CreateBitmapScaler(out IWICBitmapScaler ppIBitmapScaler);
        void CreateBitmapClipper_Unused();
        void CreateBitmapFlipRotator_Unused();
        [PreserveSig] int CreateStream(out IWICStream ppIWICStream);
        void CreateColorContext_Unused();
        void CreateColorTransformer_Unused();
        void CreateBitmap_Unused();
        void CreateBitmapFromSource_Unused();
        void CreateBitmapFromSourceRect_Unused();
        [PreserveSig] int CreateBitmapFromMemory(uint uiWidth, uint uiHeight, [In] ref Guid pixelFormat, uint cbStride,
            uint cbBufferSize, IntPtr pbBuffer, out IWICBitmapSource ppIBitmap);
    }

    [ComImport, Guid("135FF860-22B7-4ddf-B0F6-218F4F299A43"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICStream
    {
        void Read_Unused();
        void Write_Unused();
        void Seek_Unused();
        void SetSize_Unused();
        void CopyTo_Unused();
        void Commit_Unused();
        void Revert_Unused();
        void LockRegion_Unused();
        void UnlockRegion_Unused();
        void Stat_Unused();
        void Clone_Unused();
        void InitializeFromIStream_Unused();
        void InitializeFromFilename_Unused();
        [PreserveSig] int InitializeFromMemory(IntPtr pbBuffer, uint cbBufferSize);
    }

    [ComImport, Guid("9EDDE9E7-8DEE-47ea-99DF-E6FAF2ED44BF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICBitmapDecoder
    {
        void QueryCapability_Unused();
        [PreserveSig] int Initialize(IWICStream pIStream, int cacheOptions);
        void GetContainerFormat_Unused();
        void GetDecoderInfo_Unused();
        void CopyPalette_Unused();
        void GetMetadataQueryReader_Unused();
        void GetPreview_Unused();
        void GetColorContexts_Unused();
        void GetThumbnail_Unused();
        void GetFrameCount_Unused();
        [PreserveSig] int GetFrame(uint index, out IWICBitmapSource ppIBitmapFrame);
    }

    [ComImport, Guid("00000120-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICBitmapSource
    {
        [PreserveSig] int GetSize(out uint puiWidth, out uint puiHeight);
        void GetPixelFormat_Unused();
        void GetResolution_Unused();
        void CopyPalette_Unused();
        [PreserveSig] int CopyPixels(IntPtr prc, uint cbStride, uint cbBufferSize, IntPtr pbBuffer);
    }

    [ComImport, Guid("00000301-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICFormatConverter
    {
        [PreserveSig] int GetSize(out uint puiWidth, out uint puiHeight);
        void GetPixelFormat_Unused();
        void GetResolution_Unused();
        void CopyPalette_Unused();
        [PreserveSig] int CopyPixels(IntPtr prc, uint cbStride, uint cbBufferSize, IntPtr pbBuffer);
        [PreserveSig] int Initialize(IWICBitmapSource pISource, [In] ref Guid dstFormat, int dither, IntPtr pIPalette,
            double alphaThresholdPercent, int paletteTranslate);
    }

    [ComImport, Guid("00000302-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICBitmapScaler
    {
        [PreserveSig] int GetSize(out uint puiWidth, out uint puiHeight);
        void GetPixelFormat_Unused();
        void GetResolution_Unused();
        void CopyPalette_Unused();
        [PreserveSig] int CopyPixels(IntPtr prc, uint cbStride, uint cbBufferSize, IntPtr pbBuffer);
        [PreserveSig] int Initialize(IWICBitmapSource pISource, uint uiWidth, uint uiHeight, int mode);
    }

    public static Bitmap LoadThumbnail(string file, int targetSize)
    {
        if (string.IsNullOrEmpty(file) || targetSize <= 0) return null;
        try
        {
            byte[] buf;
            int frameOff, frameLen, bestSize;
            long fileLen;
            bool rejected;
            int kind = ReadBestFrame(file, targetSize, out buf, out frameOff, out frameLen, out bestSize, out fileLen, out rejected);
            if (rejected) return null;
            if (kind == FramePng) return DecodePng(buf, frameOff, frameLen, targetSize);
            if (kind == FrameOther)
            {
                Bitmap dib = TryDecodeDib32(buf, frameOff, frameLen, targetSize);
                if (dib != null) return dib;
            }

            if (fileLen <= 0 || fileLen > MaxIconFileBytes) return null;
            return ExtractWithWin32(file, targetSize, bestSize);
        }
        catch
        {
            return null;
        }
    }

    // Releases this thread's cached WIC factory and scratch buffers. Call from worker threads before they exit.
    public static void ReleaseThreadResources()
    {
        IWICImagingFactory factory = tsWicFactory;
        tsWicFactory = null;
        tsWicUnavailable = false;
        tsReadBuffer = null;
        tsPixelBuffer = null;
        ReleaseCom(factory);
    }

    static Bitmap ExtractWithWin32(string file, int targetSize, int bestSize)
    {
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

    // Returns a per-thread scratch buffer of at least 'size' bytes. Buffers above MaxRetainedBufferBytes are
    // returned to the caller but never cached, so a rare giant icon does not pin memory on the thread.
    static byte[] RentBuffer(ref byte[] cache, int size)
    {
        byte[] b = cache;
        if (b != null && b.Length >= size) return b;
        if (size > MaxRetainedBufferBytes) return new byte[size];
        int cap = 4096;
        while (cap < size) cap <<= 1;
        b = new byte[cap];
        cache = b;
        return b;
    }

    // Reads the ICO header, directory and the best frame with a single FileStream open.
    // Returns FramePng, FrameOther (non-PNG frame) or FrameNone (not a parseable ICO).
    static int ReadBestFrame(string file, int want, out byte[] buf, out int frameOff, out int frameLen,
        out int bestSize, out long fileLen, out bool rejected)
    {
        buf = null;
        frameOff = 0;
        frameLen = 0;
        bestSize = want;
        rejected = false;
        // bufferSize 1 disables FileStream's internal buffer; reads go straight into our buffer.
        using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.None))
        {
            fileLen = fs.Length;
            if (fileLen > MaxIconFileBytes)
            {
                rejected = true;
                return FrameNone;
            }
            if (fileLen < 22) return FrameNone;

            int fileBytes = (int)fileLen;
            int headLen = fileBytes < InitialReadBytes ? fileBytes : InitialReadBytes;
            byte[] b = RentBuffer(ref tsReadBuffer, headLen);
            if (!ReadExact(fs, b, 0, headLen)) return FrameNone;

            int reserved = b[0] | (b[1] << 8);
            int type = b[2] | (b[3] << 8);
            int count = b[4] | (b[5] << 8);
            if (reserved != 0 || (type != 1 && type != 2) || count <= 0 || count > 256) return FrameNone;

            int dirBytes = count * 16;
            if (6 + dirBytes > fileLen || 6 + dirBytes > headLen) return FrameNone;

            int best = -1;
            int chosenSize = 0;
            int chosenBpp = -1;
            for (int i = 0; i < count; i++)
            {
                int pos = 6 + i * 16;
                int w = b[pos] == 0 ? 256 : b[pos];
                int h = b[pos + 1] == 0 ? 256 : b[pos + 1];
                int size = w > h ? w : h;
                int bpp = b[pos + 6] | (b[pos + 7] << 8);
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

            if (best < 0) return FrameNone;
            bestSize = chosenSize;

            int entryPos = 6 + best * 16;
            int length = BitConverter.ToInt32(b, entryPos + 8);
            int offset = BitConverter.ToInt32(b, entryPos + 12);
            if (length < 24 || length > MaxIconFileBytes || offset < 6 + dirBytes || (long)offset + length > fileLen)
                return FrameNone;

            int off;
            if ((long)offset + length <= headLen)
            {
                // Whole frame already arrived with the first read.
                off = offset;
            }
            else
            {
                // Header and directory are parsed; reuse the buffer from index 0 for the frame.
                byte[] fb = length <= b.Length ? b : RentBuffer(ref tsReadBuffer, length);
                int have = 0;
                if (offset < headLen)
                {
                    have = headLen - offset;
                    Array.Copy(b, offset, fb, 0, have);
                }
                else if (offset > headLen)
                {
                    fs.Position = offset;
                }
                if (!ReadExact(fs, fb, have, length - have)) return FrameNone;
                b = fb;
                off = 0;
            }

            buf = b;
            frameOff = off;
            frameLen = length;

            // PNG magic: 89 50 4E 47
            if (b[off] != 0x89 || b[off + 1] != 0x50 || b[off + 2] != 0x4E || b[off + 3] != 0x47)
                return FrameOther;

            // Validate full PNG signature + IHDR chunk header and dimensions before decoding.
            if (b[off + 4] != 0x0D || b[off + 5] != 0x0A || b[off + 6] != 0x1A || b[off + 7] != 0x0A
                || b[off + 12] != (byte)'I' || b[off + 13] != (byte)'H' || b[off + 14] != (byte)'D' || b[off + 15] != (byte)'R')
            {
                rejected = true;
                return FrameNone;
            }

            uint pngW = ReadUInt32BE(b, off + 16);
            uint pngH = ReadUInt32BE(b, off + 20);
            if (pngW == 0 || pngH == 0 || pngW > MaxPngDimension || pngH > MaxPngDimension)
            {
                rejected = true;
                return FrameNone;
            }

            return FramePng;
        }
    }

    static uint ReadUInt32BE(byte[] b, int i)
    {
        return ((uint)b[i] << 24) | ((uint)b[i + 1] << 16) | ((uint)b[i + 2] << 8) | b[i + 3];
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

    static Bitmap DecodePng(byte[] buf, int off, int len, int targetSize)
    {
        int w = (int)ReadUInt32BE(buf, off + 16);
        int h = (int)ReadUInt32BE(buf, off + 20);
        Bitmap bmp = TryWicDecodePng(buf, off, len, w, h, targetSize);
        if (bmp != null) return bmp;

        using (var ms = new MemoryStream(buf, off, len, false))
        using (var src = Image.FromStream(ms, false, false))
            return ResizeToPArgb(src, targetSize);
    }

    static IWICImagingFactory GetWicFactory()
    {
        IWICImagingFactory factory = tsWicFactory;
        if (factory != null || tsWicUnavailable) return factory;
        object obj = null;
        try
        {
            Type t = Type.GetTypeFromCLSID(ClsidWicImagingFactory, false);
            if (t != null) obj = Activator.CreateInstance(t);
            factory = obj as IWICImagingFactory;
        }
        catch
        {
            factory = null;
        }
        if (factory == null)
        {
            if (obj != null && Marshal.IsComObject(obj)) ReleaseCom(obj);
            tsWicUnavailable = true;
            return null;
        }
        tsWicFactory = factory;
        return factory;
    }

    static void ReleaseCom(object o)
    {
        if (o != null)
        {
            try { Marshal.ReleaseComObject(o); }
            catch { }
        }
    }

    static Bitmap TryWicDecodePng(byte[] buf, int off, int len, int w, int h, int size)
    {
        IWICImagingFactory factory = GetWicFactory();
        if (factory == null) return null;

        GCHandle pin = default(GCHandle);
        IWICStream stream = null;
        IWICBitmapDecoder dec = null;
        IWICBitmapSource frame = null;
        IWICFormatConverter conv = null;
        try
        {
            pin = GCHandle.Alloc(buf, GCHandleType.Pinned);
            IntPtr p = IntPtr.Add(pin.AddrOfPinnedObject(), off);
            if (factory.CreateStream(out stream) < 0 || stream == null) return null;
            if (stream.InitializeFromMemory(p, (uint)len) < 0) return null;

            Guid png = GuidContainerFormatPng;
            if (factory.CreateDecoder(ref png, IntPtr.Zero, out dec) < 0 || dec == null) return null;
            if (dec.Initialize(stream, WICDecodeMetadataCacheOnDemand) < 0) return null;
            if (dec.GetFrame(0, out frame) < 0 || frame == null) return null;

            uint fw, fh;
            if (frame.GetSize(out fw, out fh) < 0 || fw != (uint)w || fh != (uint)h) return null;

            if (factory.CreateFormatConverter(out conv) < 0 || conv == null) return null;
            Guid pbgra = GuidWicPixelFormat32bppPBGRA;
            if (conv.Initialize(frame, ref pbgra, WICBitmapDitherTypeNone, IntPtr.Zero, 0.0, WICBitmapPaletteTypeCustom) < 0)
                return null;

            return RenderWic(factory, (IWICBitmapSource)conv, w, h, size);
        }
        catch
        {
            return null;
        }
        finally
        {
            ReleaseCom(conv);
            ReleaseCom(frame);
            ReleaseCom(dec);
            ReleaseCom(stream);
            if (pin.IsAllocated) pin.Free();
        }
    }

    // Scales a 32bppPBGRA WIC source into a new size x size PArgb bitmap with the same aspect-ratio
    // centering as ResizeToPArgb. Returns null on any WIC failure.
    static Bitmap RenderWic(IWICImagingFactory factory, IWICBitmapSource src, int w, int h, int size)
    {
        int dw, dh, dx, dy;
        FitRect(w, h, size, out dw, out dh, out dx, out dy);

        IWICBitmapScaler scaler = null;
        Bitmap dst = null;
        try
        {
            IWICBitmapSource output = src;
            if (dw != w || dh != h)
            {
                if (factory.CreateBitmapScaler(out scaler) < 0 || scaler == null) return null;
                if (scaler.Initialize(src, (uint)dw, (uint)dh, WICBitmapInterpolationModeFant) < 0) return null;
                output = (IWICBitmapSource)scaler;
            }

            dst = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            BitmapData bd = dst.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            int hr;
            try
            {
                int stride = bd.Stride;
                if (stride < size * 4) return null;
                ClearPadding(bd.Scan0, stride, size, dw, dh, dx, dy);
                IntPtr target = IntPtr.Add(bd.Scan0, dy * stride + dx * 4);
                uint cb = (uint)((dh - 1) * stride + dw * 4);
                hr = output.CopyPixels(IntPtr.Zero, (uint)stride, cb, target);
            }
            finally
            {
                dst.UnlockBits(bd);
            }
            if (hr < 0) return null;

            Bitmap result = dst;
            dst = null;
            return result;
        }
        finally
        {
            ReleaseCom(scaler);
            if (dst != null) dst.Dispose();
        }
    }

    // Same destination rectangle math as ResizeToPArgb: fit and center non-square sources.
    static void FitRect(int w, int h, int size, out int dw, out int dh, out int dx, out int dy)
    {
        dw = size;
        dh = size;
        dx = 0;
        dy = 0;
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
    }

    // Zeroes every pixel of the size x size surface outside the (dx, dy, dw, dh) destination rectangle.
    static void ClearPadding(IntPtr scan0, int stride, int size, int dw, int dh, int dx, int dy)
    {
        if (dy > 0) ZeroMemory(scan0, dy * stride);
        int bottom = size - dy - dh;
        if (bottom > 0) ZeroMemory(IntPtr.Add(scan0, (dy + dh) * stride), bottom * stride);
        int right = size - dx - dw;
        if (dx > 0 || right > 0)
        {
            for (int y = dy; y < dy + dh; y++)
            {
                IntPtr row = IntPtr.Add(scan0, y * stride);
                if (dx > 0) ZeroMemory(row, dx * 4);
                if (right > 0) ZeroMemory(IntPtr.Add(row, (dx + dw) * 4), right * 4);
            }
        }
    }

    static void ZeroMemory(IntPtr p, int bytes)
    {
        while (bytes > 0)
        {
            int n = bytes < ZeroBlock.Length ? bytes : ZeroBlock.Length;
            Marshal.Copy(ZeroBlock, 0, p, n);
            p = IntPtr.Add(p, n);
            bytes -= n;
        }
    }

    // Decodes an uncompressed 32bpp BI_RGB icon DIB (bottom-up BGRA + AND mask) to top-down PBGRA.
    // Returns null when the frame is not such a DIB, or when every alpha byte is zero (legacy icons that keep
    // transparency only in the AND mask), so the caller falls back to PrivateExtractIcons.
    static Bitmap TryDecodeDib32(byte[] buf, int off, int len, int size)
    {
        if (len < 40) return null;
        int biSize = BitConverter.ToInt32(buf, off);
        int w = BitConverter.ToInt32(buf, off + 4);
        int h2 = BitConverter.ToInt32(buf, off + 8);
        int planes = buf[off + 12] | (buf[off + 13] << 8);
        int bpp = buf[off + 14] | (buf[off + 15] << 8);
        int compression = BitConverter.ToInt32(buf, off + 16);
        int clrUsed = BitConverter.ToInt32(buf, off + 32);
        if (biSize < 40 || biSize > len || planes != 1 || bpp != 32 || compression != 0 || clrUsed != 0) return null;
        if (w <= 0 || w > MaxPngDimension || h2 <= 0 || (h2 & 1) != 0) return null;
        int h = h2 / 2;
        if (h > MaxPngDimension) return null;
        if ((long)biSize + (long)w * h * 4 > len) return null;

        int rowBytes = w * 4;
        int pixBytes = rowBytes * h;
        byte[] px = RentBuffer(ref tsPixelBuffer, pixBytes);
        int orAlpha = 0;
        int srcBase = off + biSize;
        for (int y = 0; y < h; y++)
        {
            int s = srcBase + (h - 1 - y) * rowBytes;
            int d = y * rowBytes;
            int end = s + rowBytes;
            for (; s < end; s += 4, d += 4)
            {
                int a = buf[s + 3];
                orAlpha |= a;
                if (a == 255)
                {
                    px[d] = buf[s];
                    px[d + 1] = buf[s + 1];
                    px[d + 2] = buf[s + 2];
                    px[d + 3] = 255;
                }
                else if (a == 0)
                {
                    px[d] = 0;
                    px[d + 1] = 0;
                    px[d + 2] = 0;
                    px[d + 3] = 0;
                }
                else
                {
                    // Exact round(c * a / 255).
                    int t = buf[s] * a + 128;
                    px[d] = (byte)((t + (t >> 8)) >> 8);
                    t = buf[s + 1] * a + 128;
                    px[d + 1] = (byte)((t + (t >> 8)) >> 8);
                    t = buf[s + 2] * a + 128;
                    px[d + 2] = (byte)((t + (t >> 8)) >> 8);
                    px[d + 3] = (byte)a;
                }
            }
        }
        if (orAlpha == 0) return null;

        if (w == size && h == size)
        {
            var dst = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            try
            {
                CopyToBitmap(px, w, h, dst);
                return dst;
            }
            catch
            {
                dst.Dispose();
                throw;
            }
        }

        Bitmap scaled = TryWicScaleDib(px, w, h, pixBytes, size);
        if (scaled != null) return scaled;

        using (var tmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb))
        {
            CopyToBitmap(px, w, h, tmp);
            return ResizeToPArgb(tmp, size);
        }
    }

    static void CopyToBitmap(byte[] px, int w, int h, Bitmap dst)
    {
        int rowBytes = w * 4;
        BitmapData bd = dst.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            if (bd.Stride == rowBytes)
            {
                Marshal.Copy(px, 0, bd.Scan0, rowBytes * h);
            }
            else
            {
                for (int y = 0; y < h; y++)
                    Marshal.Copy(px, y * rowBytes, IntPtr.Add(bd.Scan0, y * bd.Stride), rowBytes);
            }
        }
        finally
        {
            dst.UnlockBits(bd);
        }
    }

    static Bitmap TryWicScaleDib(byte[] px, int w, int h, int pixBytes, int size)
    {
        IWICImagingFactory factory = GetWicFactory();
        if (factory == null) return null;

        GCHandle pin = default(GCHandle);
        IWICBitmapSource wicBmp = null;
        try
        {
            pin = GCHandle.Alloc(px, GCHandleType.Pinned);
            Guid pbgra = GuidWicPixelFormat32bppPBGRA;
            if (factory.CreateBitmapFromMemory((uint)w, (uint)h, ref pbgra, (uint)(w * 4), (uint)pixBytes,
                    pin.AddrOfPinnedObject(), out wicBmp) < 0 || wicBmp == null)
                return null;
            return RenderWic(factory, wicBmp, w, h, size);
        }
        catch
        {
            return null;
        }
        finally
        {
            ReleaseCom(wicBmp);
            if (pin.IsAllocated) pin.Free();
        }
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

                    int dw, dh, dx, dy;
                    FitRect(w, h, size, out dw, out dh, out dx, out dy);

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

// Multi-worker background decoder: LIFO visible requests, FIFO low-priority prefetch,
// generation-based cancellation for size changes, and coalesced UI notifications.
sealed class ThumbLoader : IDisposable
{
    const int MaxQueue = 320;
    readonly object gate = new object();
    // Front = most urgent (latest visible request); back = prefetch / oldest requests.
    readonly LinkedList<string> queue = new LinkedList<string>();
    readonly Dictionary<string, LinkedListNode<string>> queuedNodes = new Dictionary<string, LinkedListNode<string>>(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> inFlight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly Queue<DecodedThumb> ready = new Queue<DecodedThumb>();
    readonly Thread[] workers;
    readonly Action onReady;
    readonly Action onWorkerExit;
    int generation;
    int targetSize;
    bool disposed;
    int notifyScheduled;

    public ThumbLoader(int initialTargetSize, Action onReady, Action onWorkerExit = null)
    {
        targetSize = Math.Max(16, initialTargetSize);
        this.onReady = onReady;
        this.onWorkerExit = onWorkerExit;
        int workerCount = Math.Max(2, Math.Min(6, Environment.ProcessorCount / 2));
        workers = new Thread[workerCount];
        for (int i = 0; i < workerCount; i++)
        {
            var worker = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = "IconThumbLoader-" + i,
                Priority = ThreadPriority.Normal
            };
            worker.SetApartmentState(ApartmentState.MTA);
            workers[i] = worker;
            worker.Start();
        }
    }

    // High priority: visible cell. Newest request is decoded first (LIFO).
    public void Request(string file)
    {
        if (string.IsNullOrEmpty(file)) return;
        lock (gate)
        {
            if (disposed || inFlight.Contains(file)) return;
            LinkedListNode<string> node;
            if (queuedNodes.TryGetValue(file, out node))
            {
                if (node != queue.First)
                {
                    queue.Remove(node);
                    queue.AddFirst(node);
                }
                return;
            }
            node = queue.AddFirst(file);
            queuedNodes[file] = node;
            while (queue.Count > MaxQueue)
            {
                var last = queue.Last;
                queue.RemoveLast();
                queuedNodes.Remove(last.Value);
            }
            Monitor.Pulse(gate);
        }
    }

    // Low priority: off-screen neighbor. Never displaces queued work.
    public void Prefetch(string file)
    {
        if (string.IsNullOrEmpty(file)) return;
        lock (gate)
        {
            if (disposed || inFlight.Contains(file) || queuedNodes.ContainsKey(file) || queue.Count >= MaxQueue) return;
            var node = queue.AddLast(file);
            queuedNodes[file] = node;
            Monitor.Pulse(gate);
        }
    }

    // Drops not-yet-started work only. In-flight decodes and ready bitmaps (same size) still land.
    public void ClearPendingQueue()
    {
        lock (gate)
        {
            if (disposed) return;
            queue.Clear();
            queuedNodes.Clear();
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
            queuedNodes.Clear();
            inFlight.Clear();
            DisposeReadyLocked();
            Interlocked.Exchange(ref notifyScheduled, 0);
        }
    }

    public void DrainReady(List<DecodedThumb> dest)
    {
        lock (gate)
        {
            Interlocked.Exchange(ref notifyScheduled, 0);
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
        try
        {
            WorkerLoopCore();
        }
        finally
        {
            if (onWorkerExit != null)
            {
                try { onWorkerExit(); }
                catch { }
            }
        }
    }

    void WorkerLoopCore()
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
                queuedNodes.Remove(file);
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
            queuedNodes.Clear();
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
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern int SetBkMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] static extern int SetTextColor(IntPtr hdc, int color);
    [DllImport("gdi32.dll")] static extern int SaveDC(IntPtr hdc);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool RestoreDC(IntPtr hdc, int savedDc);
    [DllImport("gdi32.dll")] static extern int IntersectClipRect(IntPtr hdc, int left, int top, int right, int bottom);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int DrawTextExW(IntPtr hdc, string text, int length, ref TextRect rect, int format, ref DrawTextParams p);

    [StructLayout(LayoutKind.Sequential)]
    struct TextRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct DrawTextParams
    {
        public int cbSize;
        public int iTabLength;
        public int iLeftMargin;
        public int iRightMargin;
        public int uiLengthDrawn;
    }

    struct TextDrawJob
    {
        public string Text;
        public int Left, Top, Right, Bottom;
    }

    const int TRANSPARENT = 1;
    // DT_CENTER | DT_WORDBREAK | DT_END_ELLIPSIS | DT_NOPREFIX: same as the old TextRenderer flags.
    const int LabelFormat = 0x00000001 | 0x00000010 | 0x00008000 | 0x00000800;
    static readonly int DrawTextParamsSize = Marshal.SizeOf(typeof(DrawTextParams));

    public List<Item> Items = new List<Item>();
    public string EmptyMessage = "No icons match your search";
    public event Action<Item> Chosen;
    public event Action SelectionChanged;
    public event Action<HashSet<string>> ThumbsUpdated;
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
    readonly List<TextDrawJob> pendingLabels = new List<TextDrawJob>(64);

    float scale;
    int zoomLevel = 1; // 0 = S, 1 = M (default), 2 = L
    int selected = -1;
    int hover = -1;
    int lastTipIndex = -1;
    bool pendingBurst;

    SolidBrush cardBrush;
    SolidBrush hoverBrush;
    SolidBrush placeholderBrush;
    Pen accentPen;
    Pen unfocusedAccentPen;
    Bitmap placeholderBmp;
    IntPtr cachedHFont = IntPtr.Zero;
    int labelMargin;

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

        // First batch is drained immediately; the timer is a 16 ms cooldown that coalesces bursts.
        repaintTimer.Interval = 16;
        repaintTimer.Tick += (sender, args) =>
        {
            repaintTimer.Stop();
            if (pendingBurst)
            {
                pendingBurst = false;
                if (OnThumbsReady())
                    repaintTimer.Start();
            }
        };

        RebuildGdiResources();
        loader = new ThumbLoader(IconPx, NotifyThumbsReady, IconLoader.ReleaseThreadResources);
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
        RebuildHFont();
    }

    void RebuildHFont()
    {
        ReleaseHFont();
        var f = Font;
        if (f == null) return;
        cachedHFont = f.ToHfont();
        // Matches TextRenderer's default glyph-overhang padding (1/6 of the font height per side).
        labelMargin = (int)Math.Ceiling(f.Height / 6f);
    }

    void ReleaseHFont()
    {
        if (cachedHFont != IntPtr.Zero)
        {
            DeleteObject(cachedHFont);
            cachedHFont = IntPtr.Zero;
        }
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        RebuildHFont();
        Invalidate();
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
        ReleaseHFont();
    }

    public void SetScale(float newScale)
    {
        if (Math.Abs(scale - newScale) < 0.01f) return;
        scale = newScale;
        repaintTimer.Stop();
        pendingBurst = false;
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
        pendingBurst = false;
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
        pendingBurst = false;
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
        pendingBurst = false;
        // Same icon size: keep in-flight/ready decodes so they still land in the cache.
        loader.ClearPendingQueue();
        Layout_();
        // Drain anything already decoded now, so no result is stranded behind the notify flag.
        OnThumbsReady();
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
        {
            if (OnThumbsReady())
                repaintTimer.Start();
        }
        else
        {
            pendingBurst = true;
        }
    }

    bool OnThumbsReady()
    {
        if (IsDisposed) return false;
        drainBuffer.Clear();
        loader.DrainReady(drainBuffer);
        if (drainBuffer.Count == 0) return false;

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
            int inflate = Px(3);
            var client = ClientRectangle;
            Rectangle dirty = Rectangle.Empty;

            for (int i = first; i < last; i++)
            {
                if (!updatedFiles.Contains(Items[i].File)) continue;
                var r = CellRect(i);
                r.Inflate(inflate, inflate);
                r.Intersect(client);
                if (r.Width <= 0 || r.Height <= 0) continue;
                dirty = dirty.IsEmpty ? r : Rectangle.Union(dirty, r);
            }
            if (!dirty.IsEmpty)
                Invalidate(dirty);
        }

        if (ThumbsUpdated != null) ThumbsUpdated(updatedFiles);
        updatedFiles.Clear();
        return true;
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
        var clip = e.ClipRectangle;

        // Pass 1 (GDI+): cards, icons and placeholders. Labels are collected for one batched GDI pass.
        pendingLabels.Clear();
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        for (int i = first; i < last; i++)
        {
            int col = i % cols;
            int row = i / cols;
            var r = new Rectangle(
                pad + col * cell + inset,
                pad + row * cell + inset + scrollOffset,
                cellInner,
                cellInner);
            if (!r.IntersectsWith(clip)) continue;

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
                    g.DrawImageUnscaled(img, iconX, iconY);
            }
            else
            {
                if (placeholderBmp != null)
                    g.DrawImageUnscaled(placeholderBmp, iconX, iconY);
                loader.Request(item.File);
            }

            int textY = r.Y + textTop;
            if (textY < clip.Bottom && textY + textHeight > clip.Top && !string.IsNullOrEmpty(item.Name))
            {
                pendingLabels.Add(new TextDrawJob
                {
                    Text = item.Name,
                    Left = r.X + textPad,
                    Top = textY,
                    Right = r.Right - textPad,
                    Bottom = textY + textHeight
                });
            }
        }

        PrefetchNeighborRows(cols, cell, pad, scrollY);

        // Pass 2 (GDI): all labels with one HDC and one font selection.
        if (pendingLabels.Count > 0)
            DrawPendingLabels(g, clip);
    }

    // Queues low-priority decodes for 2 rows below and 1 row above the viewport.
    void PrefetchNeighborRows(int cols, int cell, int pad, int scrollY)
    {
        int viewH = ClientSize.Height;
        if (viewH <= 0) return;
        int totalRows = (Items.Count + cols - 1) / cols;
        int visFirst = Math.Max(0, (scrollY - pad) / cell);
        int visLast = Math.Max(visFirst, (scrollY + viewH - 1 - pad) / cell);
        PrefetchRow(visLast + 1, cols, totalRows);
        PrefetchRow(visLast + 2, cols, totalRows);
        PrefetchRow(visFirst - 1, cols, totalRows);
    }

    void PrefetchRow(int row, int cols, int totalRows)
    {
        if (row < 0 || row >= totalRows) return;
        int start = row * cols;
        int end = Math.Min(Items.Count, start + cols);
        for (int i = start; i < end; i++)
        {
            string file = Items[i].File;
            Bitmap unused;
            if (!cache.TryGet(file, out unused))
                loader.Prefetch(file);
        }
    }

    void DrawPendingLabels(Graphics g, Rectangle clip)
    {
        IntPtr hdc = g.GetHdc();
        try
        {
            int savedDc = SaveDC(hdc);
            IntPtr oldFont = IntPtr.Zero;
            try
            {
                IntersectClipRect(hdc, clip.Left, clip.Top, clip.Right, clip.Bottom);
                if (cachedHFont != IntPtr.Zero)
                    oldFont = SelectObject(hdc, cachedHFont);
                SetBkMode(hdc, TRANSPARENT);
                SetTextColor(hdc, ColorTranslator.ToWin32(theme.Text));
                var dtp = new DrawTextParams
                {
                    cbSize = DrawTextParamsSize,
                    iLeftMargin = labelMargin,
                    iRightMargin = labelMargin
                };
                for (int i = 0; i < pendingLabels.Count; i++)
                {
                    var job = pendingLabels[i];
                    var rc = new TextRect { Left = job.Left, Top = job.Top, Right = job.Right, Bottom = job.Bottom };
                    DrawTextExW(hdc, job.Text, job.Text.Length, ref rc, LabelFormat, ref dtp);
                }
            }
            finally
            {
                if (savedDc != 0)
                    RestoreDC(hdc, savedDc);
                else if (oldFont != IntPtr.Zero)
                    SelectObject(hdc, oldFont);
            }
        }
        finally
        {
            g.ReleaseHdc(hdc);
            pendingLabels.Clear();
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
            int h = ClientRectangle.Contains(e.Location) ? HitTest(e.Location) : -1;
            if (h != hover)
                UpdateHoverTooltip(h);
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
            UpdateHoverTooltip(h);
        base.OnMouseMove(e);
    }

    void UpdateHoverTooltip(int newHover)
    {
        int prev = hover;
        hover = newHover;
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

// Category sidebar with hover tracking.
sealed class CategoryListBox : ListBox
{
    public int HoverIndex = -1;

    public CategoryListBox()
    {
        SetStyle(ControlStyles.ResizeRedraw, true);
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
    internal const int MaxRecentEntries = 36;
    internal const int MaxRecentLinesToScan = 256;
    static readonly char[] SearchSep = { ' ' };
    static readonly char[] InvalidRecentChars = { '\r', '\n', '\0' };
    static readonly string[] FolderColors = { "Plain colors", "Yellow", "Orange", "Red", "Pink", "Purple", "Blue", "Teal", "Green", "Brown", "Gray", "White", "Black" };
    static readonly object DriveTypeGate = new object();
    static readonly Dictionary<string, bool> DriveNetworkCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

    readonly Theme theme = Theme.Current();
    readonly string pack, target;
    readonly string recentMutexName;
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
    readonly Pen borderPen;
    readonly Pen accentBorderPen;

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
        recentMutexName = @"Local\WinIconPack_Recent_" + PackHash(pack);

        string targetLabel = Directory.Exists(target)
            ? Path.GetFileName(target.TrimEnd('\\'))
            : Path.GetFileNameWithoutExtension(target);
        Text = "Change icon \u2013 " + (string.IsNullOrEmpty(targetLabel) ? target : targetLabel);

        sbHoverBrush = new SolidBrush(theme.Hover);
        sbCardBrush = new SolidBrush(theme.Card);
        sbPanelBrush = new SolidBrush(theme.Panel);
        sbAccentBrush = new SolidBrush(theme.Accent);
        borderPen = new Pen(theme.Border, 1f);
        accentBorderPen = new Pen(theme.Accent, 1f);

        RebuildFonts(scale);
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

        filterTimer.Interval = 45;
        filterTimer.Tick += (s, e) => { filterTimer.Stop(); filterPending = false; Filter(); };

        grid = new IconGrid(theme, scale) { Dock = DockStyle.Fill, Font = uiFont, TabIndex = 2 };
        preview = new PreviewBox(grid.GetCachedThumb);
        grid.Chosen += i => Use(i.File, 0, true);
        grid.SelectionChanged += UpdateSelectionUi;
        grid.ThumbsUpdated += updated =>
        {
            if (!preview.Visible) return;
            var sel = grid.Selected;
            if (sel != null && updated.Contains(sel.File)) preview.Invalidate();
        };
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
            e.Graphics.DrawRectangle(search.Focused ? accentBorderPen : borderPen, r);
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
        bottomPanel.Paint += (s, e) => e.Graphics.DrawLine(borderPen, 0, 0, bottomPanel.Width, 0);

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
        ThreadPool.QueueUserWorkItem(_ =>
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
        });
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
                categories[kv.Key] = kv.Value;
        }

        // Rebuild sidebar and master search list in canonical order while preserving the active selection.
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

        all.Clear();
        for (int i = 0; i < ordered.Count; i++)
        {
            string cat = ordered[i];
            if (string.Equals(cat, RecentName, StringComparison.Ordinal)) continue;
            all.AddRange(categories[cat]);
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
        recent.AddRange(ReadRecentFile(RecentFile));
    }

    internal static List<Item> ReadRecentFile(string recentFilePath)
    {
        var recent = new List<Item>();
        if (string.IsNullOrEmpty(recentFilePath)) return recent;
        try
        {
            if (!File.Exists(recentFilePath)) return recent;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var reader = new StreamReader(recentFilePath, Encoding.UTF8, true))
            {
                int scanned = 0;
                string line;
                while (recent.Count < MaxRecentEntries && scanned < MaxRecentLinesToScan && (line = reader.ReadLine()) != null)
                {
                    scanned++;
                    string f = line.Trim();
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
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return recent;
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

        var matches = FilterItems(all, colorWords, rawQuery);
        grid.Show(matches, "No icons match \"" + rawQuery + "\" \u2014 press Esc to clear");
    }

    internal static List<Item> FilterItems(List<Item> allItems, HashSet<string> colorWords, string rawQuery)
    {
        if (allItems == null || allItems.Count == 0 || string.IsNullOrEmpty(rawQuery))
            return new List<Item>();

        string trimmed = rawQuery.Trim();
        if (trimmed.Length == 0)
            return new List<Item>();

        var words = trimmed.ToLowerInvariant().Split(SearchSep, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return new List<Item>();

        for (int w = 0; w < words.Length; w++)
        {
            if (words[w] == "grey") words[w] = "gray";
        }

        bool hasColor = false;
        if (colorWords != null && colorWords.Count > 0)
        {
            for (int w = 0; w < words.Length && !hasColor; w++)
            {
                string word = words[w];
                if (colorWords.Contains(word))
                {
                    hasColor = true;
                    break;
                }
                if (word.Length >= 3)
                {
                    foreach (string c in colorWords)
                    {
                        if (c != null && c.StartsWith(word, StringComparison.OrdinalIgnoreCase))
                        {
                            hasColor = true;
                            break;
                        }
                    }
                }
            }
        }

        string normalizedQuery = words.Length == 1 ? words[0] : string.Join(" ", words);
        string firstWord = words[0];

        var tier0 = new List<Item>();
        var tier1 = new List<Item>();
        var tier2 = new List<Item>();
        var tier3 = new List<Item>();

        for (int i = 0; i < allItems.Count; i++)
        {
            var item = allItems[i];
            if (item == null) continue;
            if (!hasColor && item.IsExtraColorFolder) continue;

            string key = item.SearchKey ?? ((item.Name ?? string.Empty) + " " + (item.Category ?? string.Empty)).ToLowerInvariant();
            bool ok = true;
            for (int w = 0; w < words.Length; w++)
            {
                if (key.IndexOf(words[w], StringComparison.Ordinal) < 0)
                {
                    ok = false;
                    break;
                }
            }
            if (!ok) continue;

            string name = item.Name ?? string.Empty;
            if (string.Equals(name, normalizedQuery, StringComparison.OrdinalIgnoreCase))
                tier0.Add(item);
            else if (name.StartsWith(normalizedQuery, StringComparison.OrdinalIgnoreCase)
                || name.StartsWith(firstWord, StringComparison.OrdinalIgnoreCase))
                tier1.Add(item);
            else if (HasWordPrefix(name, firstWord))
                tier2.Add(item);
            else
                tier3.Add(item);
        }

        var result = new List<Item>(tier0.Count + tier1.Count + tier2.Count + tier3.Count);
        result.AddRange(tier0);
        result.AddRange(tier1);
        result.AddRange(tier2);
        result.AddRange(tier3);
        return result;
    }

    static bool HasWordPrefix(string text, string prefix)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(prefix)) return false;
        int maxStart = text.Length - prefix.Length;
        for (int i = 1; i <= maxStart; i++)
        {
            char prev = text[i - 1];
            if (prev == ' ' || prev == '-' || prev == '_')
            {
                if (string.Compare(text, i, prefix, 0, prefix.Length, StringComparison.OrdinalIgnoreCase) == 0)
                    return true;
            }
        }
        return false;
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
        ulong h = 14695981039346656037UL;
        for (int i = 0; i < normalized.Length; i++)
            h = (h ^ normalized[i]) * 1099511628211UL;
        return h.ToString("x16");
    }

    void WithRecentMutex(Action action)
    {
        try
        {
            using (var mutex = new Mutex(false, recentMutexName))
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
                var entries = new List<string>(MaxRecentEntries);
                entries.Add(file);
                if (File.Exists(RecentFile))
                {
                    using (var reader = new StreamReader(RecentFile, Encoding.UTF8, true))
                    {
                        int scanned = 0;
                        string raw;
                        while (entries.Count < MaxRecentEntries && scanned < MaxRecentLinesToScan && (raw = reader.ReadLine()) != null)
                        {
                            scanned++;
                            string line = raw.Trim();
                            if (line.Length == 0 || line.IndexOfAny(InvalidRecentChars) >= 0) continue;
                            bool dup = false;
                            for (int j = 0; j < entries.Count; j++)
                            {
                                if (string.Equals(entries[j], line, StringComparison.OrdinalIgnoreCase)) { dup = true; break; }
                            }
                            if (!dup) entries.Add(line);
                        }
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

    void RebuildFonts(float targetScale)
    {
        float clamped = targetScale > 0.25f ? targetScale : 1f;
        Font newUi = null;
        Font newSearch = null;
        Font newCount = null;
        try
        {
            newUi = new Font("Segoe UI", 12f * clamped, GraphicsUnit.Pixel);
            newSearch = new Font("Segoe UI", 14f * clamped, GraphicsUnit.Pixel);
            newCount = new Font("Segoe UI", 11f * clamped, GraphicsUnit.Pixel);
        }
        catch
        {
            if (newUi != null) newUi.Dispose();
            if (newSearch != null) newSearch.Dispose();
            if (newCount != null) newCount.Dispose();
            throw;
        }

        Font oldUi = uiFont;
        Font oldSearch = searchFont;
        Font oldCount = countFont;

        uiFont = newUi;
        searchFont = newSearch;
        countFont = newCount;

        Font = newUi;
        if (grid != null) grid.Font = newUi;
        search.Font = newSearch;
        sidebar.Font = newUi;
        recentMenu.Font = newUi;

        if (oldUi != null) oldUi.Dispose();
        if (oldSearch != null) oldSearch.Dispose();
        if (oldCount != null) oldCount.Dispose();
    }

    internal void ApplyDpi(float newScale)
    {
        if (newScale <= 0f || Math.Abs(scale - newScale) < 0.01f) return;
        scale = newScale;
        RebuildFonts(scale);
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
            var i = grid.Selected ?? (search.Text.Length > 0 && grid.Items.Count > 0 ? grid.Items[0] : null);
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
        }
        base.Dispose(disposing);
        if (disposing)
        {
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
            if (borderPen != null) borderPen.Dispose();
            if (accentBorderPen != null) accentBorderPen.Dispose();
        }
    }
}
