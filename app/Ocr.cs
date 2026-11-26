using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace PrivacyMasker;

internal sealed record OcrGlyph(string Text, Rectangle Area, float Confidence);
internal sealed record OcrWord(string Text, Rectangle Area, float Confidence, OcrGlyph[] Glyphs);
internal sealed record OcrLine(Rectangle Area, OcrWord[] Words, int? Block = null);
internal enum OcrMode { Auto, Normal, Dark, Small }

internal static class OcrAssets
{
    private const string Library = "PrivacyMaskerNative.dll";
    private static readonly Assembly Assembly = typeof(OcrAssets).Assembly;
    private static readonly List<FileStream> Leases = [];
    private static readonly object Gate = new();
    private static string? directory;
    private static IntPtr module;

    static OcrAssets() => NativeLibrary.SetDllImportResolver(Assembly, Resolve);

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? search)
    {
        if (name != Library) return IntPtr.Zero;
        lock (Gate)
        {
            Prepare();
            return module;
        }
    }

    public static void EnsureNative()
    {
        lock (Gate) Prepare();
    }

    public static byte[] Model(string name)
    {
        using var resource = Assembly.GetManifestResourceStream("ocr." + name + ".traineddata")
            ?? throw new InvalidDataException();
        var bytes = new byte[checked((int)resource.Length)];
        resource.ReadExactly(bytes);
        return bytes;
    }

    private static void Prepare()
    {
        if (module != IntPtr.Zero) return;
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(local) || !Path.IsPathFullyQualified(local) ||
            File.GetAttributes(local).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException();
        Images.CheckLocal(local);
        directory = Path.Combine(local, $"PrivacyMasker-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            foreach (string name in new[] { Library })
            {
                using var resource = Assembly.GetManifestResourceStream("ocr." + name) ?? throw new InvalidDataException();
                var path = Path.Combine(directory, name);
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    resource.CopyTo(output);
                var lease = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                Leases.Add(lease);
                resource.Position = 0;
                if (!SHA256.HashData(resource).AsSpan().SequenceEqual(SHA256.HashData(lease)))
                    throw new InvalidDataException();
            }
            // No application/current directory/PATH search for dependent DLLs.
            module = LoadLibraryEx(Path.Combine(directory, Library), IntPtr.Zero, 0x100 | 0x800);
            if (module == IntPtr.Zero) throw new DllNotFoundException();
        }
        catch { CleanUp(); throw; }
    }

    public static void CleanUp()
    {
        lock (Gate)
        {
            if (module != IntPtr.Zero) { NativeLibrary.Free(module); module = IntPtr.Zero; }
            foreach (var lease in Leases) lease.Dispose();
            Leases.Clear();
            if (directory is null) return;
            foreach (string name in new[] { Library })
            {
                try { File.Delete(Path.Combine(directory, name)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            try { Directory.Delete(directory); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            directory = null;
        }
    }

    public static unsafe Bitmap DecodeWebP(byte[] bytes)
    {
        EnsureNative();
        fixed (byte* data = bytes)
        {
            if (Native.WebPSize(data, (nuint)bytes.Length, out int width, out int height) == 0)
                throw new InvalidDataException();
            Images.CheckSize(width, height);
            using var rgba = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            var bits = rgba.LockBits(new Rectangle(Point.Empty, rgba.Size), ImageLockMode.WriteOnly, rgba.PixelFormat);
            try
            {
                if (Native.WebPDecode(data, (nuint)bytes.Length, (byte*)bits.Scan0, (nuint)(bits.Stride * height), bits.Stride) == 0)
                    throw new InvalidDataException();
            }
            finally { rgba.UnlockBits(bits); }
            return Images.Flatten(rgba);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr LoadLibraryEx(string name, IntPtr file, uint flags);

    internal static class Native
    {
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr PMCreate();
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern void PMDelete(IntPtr api);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern unsafe int PMInit(IntPtr api, byte* eng, int engSize, byte* jpn, int jpnSize);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern unsafe int PMRecognize(
            IntPtr api, byte* bytes, int width, int height, Cancel cancel);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern void PMClear(IntPtr api);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr PMIterator(IntPtr api);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern void PMDeleteIterator(IntPtr iterator);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int PMBeginning(IntPtr iterator, int level);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int PMNext(IntPtr iterator);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int PMBounds(IntPtr iterator, int level,
            out int l, out int t, out int r, out int b);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern float PMConfidence(IntPtr iterator, int level);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr PMText(IntPtr iterator, int level);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern void PMDeleteText(IntPtr text);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "PMWebPSize")]
        internal static extern unsafe int WebPSize(byte* data, nuint size, out int width, out int height);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "PMWebPDecode")]
        internal static extern unsafe int WebPDecode(byte* data, nuint size, byte* destination, nuint capacity, int stride);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int Cancel();
    }
}

internal sealed class OcrEngine : IDisposable
{
    private const int Block = 0, Line = 2, Word = 3, Symbol = 4;
    private IntPtr api;

    public OcrLine[] Read(Bitmap source, Rectangle crop, OcrMode mode, CancellationToken token)
    {
        crop = Rectangle.Intersect(crop, new Rectangle(Point.Empty, source.Size));
        if (crop.Width < 8 || crop.Height < 8) throw new InvalidDataException();
        if (api == IntPtr.Zero)
        {
            OcrAssets.EnsureNative();
            api = OcrAssets.Native.PMCreate();
            if (api == IntPtr.Zero || Initialize(api) != 0)
            {
                Dispose();
                throw new InvalidOperationException();
            }
        }
        token.ThrowIfCancellationRequested();
        int scale = mode == OcrMode.Small || mode == OcrMode.Auto && crop.Height < 400 ? 2 : 1;
        if ((long)crop.Width * crop.Height * scale * scale > 48_000_000 ||
            crop.Width * scale > Images.MaxSide || crop.Height * scale > Images.MaxSide) scale = 1;
        var (bytes, width, height) = Prepare(source, crop, scale, mode, token);
        try
        {
            unsafe
            {
                fixed (byte* pixels = bytes)
                {
                    int status = OcrAssets.Native.PMRecognize(api, pixels, width, height, () => token.IsCancellationRequested ? 1 : 0);
                    token.ThrowIfCancellationRequested();
                    if (status != 0) throw new InvalidOperationException();
                    return ReadLayout(api, crop, scale, token);
                }
            }
        }
        finally
        {
            OcrAssets.Native.PMClear(api);
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static unsafe int Initialize(IntPtr api)
    {
        var english = OcrAssets.Model("eng");
        var japanese = OcrAssets.Model("jpn");
        fixed (byte* eng = english, jpn = japanese)
            return OcrAssets.Native.PMInit(api, eng, english.Length, jpn, japanese.Length);
    }

    private static unsafe (byte[] Pixels, int Width, int Height) Prepare(Bitmap image, Rectangle crop, int scale,
        OcrMode mode, CancellationToken token)
    {
        var size = new Size(crop.Width * scale, crop.Height * scale);
        using var resized = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(resized))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = scale == 1 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
            g.DrawImage(image, new Rectangle(Point.Empty, size), crop, GraphicsUnit.Pixel);
        }
        var bits = resized.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        var result = GC.AllocateUninitializedArray<byte>(size.Width * size.Height);
        try
        {
            int[] histogram = new int[256];
            for (int y = 0; y < size.Height; y++)
            {
                token.ThrowIfCancellationRequested();
                var row = (byte*)bits.Scan0 + y * bits.Stride;
                for (int x = 0; x < size.Width; x++, row += 3)
                {
                    byte shade = (byte)((29 * row[0] + 150 * row[1] + 77 * row[2]) >> 8);
                    result[y * size.Width + x] = shade;
                    histogram[shade]++;
                }
            }
            int dark = Percentile(histogram, result.Length / 10);
            int light = Percentile(histogram, result.Length * 9 / 10);
            bool invert = mode == OcrMode.Dark || mode == OcrMode.Auto && light < 128;
            Span<byte> contrast = stackalloc byte[256];
            for (int i = 0; i < contrast.Length; i++)
            {
                int adjusted = light - dark is >= 35 and < 145
                    ? Math.Clamp((i - dark) * 255 / (light - dark), 0, 255) : i;
                contrast[i] = (byte)(invert ? 255 - adjusted : adjusted);
            }
            for (int i = 0; i < result.Length; i++)
            {
                if ((i & 262143) == 0) token.ThrowIfCancellationRequested();
                result[i] = contrast[result[i]];
            }
            return (result, size.Width, size.Height);
        }
        catch { CryptographicOperations.ZeroMemory(result); throw; }
        finally { resized.UnlockBits(bits); }
    }

    private static int Percentile(int[] histogram, int percentile)
    {
        int n = 0;
        for (int i = 0; i < histogram.Length; i++)
            if ((n += histogram[i]) > percentile) return i;
        return 255;
    }

    private static OcrLine[] ReadLayout(IntPtr api, Rectangle crop, int scale, CancellationToken token)
    {
        var iterator = OcrAssets.Native.PMIterator(api);
        if (iterator == IntPtr.Zero) return [];
        var lines = new List<OcrLine>();
        var words = new List<OcrWord>();
        var glyphs = new List<OcrGlyph>();
        string text = "";
        Rectangle line = Rectangle.Empty, word = Rectangle.Empty;
        float confidence = 0;
        int block = -1;
        bool lineStarted = false;
        void FinishWord()
        {
            if (text.Length != 0 || glyphs.Count > 0)
            {
                var recognized = text.Length > 0 ? text : string.Concat(glyphs.Select(glyph => glyph.Text));
                var placement = word.IsEmpty ? Combine(glyphs.Select(glyph => glyph.Area)) : word;
                words.Add(new OcrWord(recognized, placement, confidence, glyphs.ToArray()));
            }
            glyphs.Clear();
            text = "";
        }
        void FinishLine()
        {
            if (words.Count > 0)
                lines.Add(new OcrLine(line.IsEmpty ? Combine(words.Select(w => w.Area)) : line, words.ToArray(),
                    block < 0 ? null : block));
            words.Clear();
        }
        static Rectangle Combine(IEnumerable<Rectangle> areas) => areas.Where(area => !area.IsEmpty)
            .Aggregate(Rectangle.Empty, (first, next) => first.IsEmpty ? next : Rectangle.Union(first, next));
        try
        {
            do
            {
                token.ThrowIfCancellationRequested();
                bool newBlock = OcrAssets.Native.PMBeginning(iterator, Block) != 0;
                bool newLine = !lineStarted || newBlock || OcrAssets.Native.PMBeginning(iterator, Line) != 0;
                if (newLine || OcrAssets.Native.PMBeginning(iterator, Word) != 0)
                {
                    FinishWord();
                    if (newLine)
                    {
                        FinishLine();
                        if (newBlock) block++;
                        line = Bounds(iterator, Line, crop, scale);
                        lineStarted = true;
                    }
                    text = Text(iterator, Word);
                    word = Bounds(iterator, Word, crop, scale);
                    confidence = OcrAssets.Native.PMConfidence(iterator, Word);
                }
                var glyph = Text(iterator, Symbol);
                var area = Bounds(iterator, Symbol, crop, scale);
                if (glyph.Length > 0)
                    glyphs.Add(new OcrGlyph(glyph, area, OcrAssets.Native.PMConfidence(iterator, Symbol)));
                if (lines.Count > 5000 || words.Count > 10000 || glyphs.Count > 10000)
                    throw new InvalidDataException();
            } while (OcrAssets.Native.PMNext(iterator) != 0);
            FinishWord();
            FinishLine();
            return lines.ToArray();
        }
        finally { OcrAssets.Native.PMDeleteIterator(iterator); }
    }

    private static string Text(IntPtr iterator, int level)
    {
        IntPtr pointer = OcrAssets.Native.PMText(iterator, level);
        if (pointer == IntPtr.Zero) return "";
        try { return Marshal.PtrToStringUTF8(pointer) ?? ""; }
        finally { OcrAssets.Native.PMDeleteText(pointer); }
    }

    private static Rectangle Bounds(IntPtr iterator, int level, Rectangle crop, int scale)
    {
        if (OcrAssets.Native.PMBounds(iterator, level, out int left, out int top, out int right, out int bottom) == 0)
            return Rectangle.Empty;
        return Rectangle.Intersect(crop, Rectangle.FromLTRB(crop.X + left / scale, crop.Y + top / scale,
            crop.X + (right + scale - 1) / scale, crop.Y + (bottom + scale - 1) / scale));
    }

    public void Dispose()
    {
        if (api == IntPtr.Zero) return;
        OcrAssets.Native.PMDelete(api);
        api = IntPtr.Zero;
    }
}

