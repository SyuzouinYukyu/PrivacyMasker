using System.Buffers.Binary;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PrivacyMasker;

internal static class Images
{
    public const int MaxSide = 16_384;
    private const long MaxPixels = 48_000_000;
    private const int MaxFile = 128 * 1024 * 1024;
    public static void CheckSize(int width, int height)
    {
        if (width < 1 || height < 1 || width > MaxSide || height > MaxSide || (long)width * height > MaxPixels)
            throw new InvalidDataException();
    }

    public static Bitmap Open(string path, out FileIdentity identity)
    {
        CheckLocal(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        identity = FileIdentity.Of(stream);
        return Decode(stream);
    }

    public static Bitmap Decode(Stream stream, bool clipboardPng = false)
    {
        if (stream.Length is < 12 or > MaxFile) throw new InvalidDataException();
        var bytes = GC.AllocateUninitializedArray<byte>(checked((int)stream.Length));
        stream.ReadExactly(bytes);
        if (bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
        {
            int length = InspectPng(bytes, clipboardPng);
            if (length != bytes.Length) Array.Resize(ref bytes, length);
        }
        else if (bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) && bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8))
        {
            InspectWebP(bytes);
            return OcrAssets.DecodeWebP(bytes);
        }
        else if (bytes.AsSpan(0, 2).SequenceEqual("BM"u8))
            InspectBmp(bytes);
        else if (bytes[0] == 0xFF && bytes[1] == 0xD8)
            InspectJpeg(bytes);
        else
            throw new InvalidDataException();

        using var input = new MemoryStream(bytes, false);
        using var image = Image.FromStream(input, useEmbeddedColorManagement: false, validateImageData: true);
        if (image.FrameDimensionsList.Any(d => image.GetFrameCount(new FrameDimension(d)) != 1))
            throw new InvalidDataException();
        return Flatten(image);
    }

    private static int Big(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadInt32BigEndian(bytes);
    private static int Little(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadInt32LittleEndian(bytes);
    private static int Little24(ReadOnlySpan<byte> bytes) => bytes[0] | bytes[1] << 8 | bytes[2] << 16;

    private static int InspectPng(ReadOnlySpan<byte> b, bool clipboardPng)
    {
        if (b.Length < 33 || Big(b[8..]) != 13 || !b.Slice(12, 4).SequenceEqual("IHDR"u8))
            throw new InvalidDataException();
        CheckSize(Big(b[16..]), Big(b[20..]));
        for (int i = 8; i <= b.Length - 12;)
        {
            int n = Big(b[i..]);
            var type = b.Slice(i + 4, 4);
            if (n < 0 || n > b.Length - i - 12 || type.SequenceEqual("acTL"u8) ||
                type.SequenceEqual("fcTL"u8) || type.SequenceEqual("fdAT"u8)) throw new InvalidDataException();
            if (type.SequenceEqual("IEND"u8) && n == 0)
            {
                int end = i + 12;
                if (end == b.Length || clipboardPng && !b[end..].ContainsAnyExcept((byte)0)) return end;
                break;
            }
            i += n + 12;
        }
        throw new InvalidDataException();
    }

    private static void InspectWebP(ReadOnlySpan<byte> b)
    {
        if (Little(b[4..]) != b.Length - 8) throw new InvalidDataException();
        int count = 0;
        int i = 12;
        while (i <= b.Length - 8)
        {
            int n = Little(b[(i + 4)..]);
            var type = b.Slice(i, 4);
            if (n < 0 || (long)n + (n & 1) > b.Length - i - 8 ||
                type.SequenceEqual("ANIM"u8) || type.SequenceEqual("ANMF"u8)) throw new InvalidDataException();
            var payload = b.Slice(i + 8, n);
            if (type.SequenceEqual("VP8X"u8))
            {
                if (n != 10 || (payload[0] & 2) != 0) throw new InvalidDataException();
                CheckSize(1 + Little24(payload[4..]), 1 + Little24(payload[7..]));
            }
            if (type.SequenceEqual("VP8L"u8))
            {
                if (n < 5 || payload[0] != 0x2f) throw new InvalidDataException();
                uint bits = BinaryPrimitives.ReadUInt32LittleEndian(payload[1..]);
                CheckSize(1 + (int)(bits & 16383), 1 + (int)((bits >> 14) & 16383));
                count++;
            }
            if (type.SequenceEqual("VP8 "u8))
            {
                if (n < 10 || !payload.Slice(3, 3).SequenceEqual(new byte[] { 0x9d, 1, 0x2a }))
                    throw new InvalidDataException();
                CheckSize(BinaryPrimitives.ReadUInt16LittleEndian(payload[6..]) & 16383,
                    BinaryPrimitives.ReadUInt16LittleEndian(payload[8..]) & 16383);
                count++;
            }
            i += 8 + n + (n & 1);
        }
        if (i != b.Length || count != 1) throw new InvalidDataException();
    }

    private static void InspectBmp(ReadOnlySpan<byte> b)
    {
        if (b.Length < 26) throw new InvalidDataException();
        int header = Little(b[14..]);
        if (header == 12)
            CheckSize(BinaryPrimitives.ReadUInt16LittleEndian(b[18..]), BinaryPrimitives.ReadUInt16LittleEndian(b[20..]));
        else if (header >= 40 && header <= b.Length - 14 && Little(b[22..]) != int.MinValue)
        {
            // BI_JPEG and BI_PNG wrap a different image format.
            if (Little(b[30..]) is 4 or 5) throw new InvalidDataException();
            CheckSize(Little(b[18..]), Math.Abs(Little(b[22..])));
        }
        else throw new InvalidDataException();
    }

    private static void InspectJpeg(ReadOnlySpan<byte> b)
    {
        bool frame = false, scan = false, startOfScan = false;
        for (int i = 2; i < b.Length;)
        {
            if (scan)
            {
                int next = b[i..].IndexOf((byte)0xff);
                if (next < 0) break;
                i += next;
            }
            if (b[i++] != 0xff) break;
            while (i < b.Length && b[i] == 0xff) i++;
            if (i >= b.Length) break;
            byte marker = b[i++];
            if (scan && marker is 0x00 or >= 0xd0 and <= 0xd7) continue;
            if (marker == 0xd9 && i == b.Length && frame && startOfScan) return;
            if (marker is 0x00 or >= 0xd0 and <= 0xd9 || i > b.Length - 2) break;
            scan = marker == 0xda;
            startOfScan |= scan;
            int length = BinaryPrimitives.ReadUInt16BigEndian(b[i..]);
            if (length < 2 || length > b.Length - i) break;
            if (marker == 0xe2 && length >= 6 && b.Slice(i + 2, 4).SequenceEqual("MPF\0"u8))
                break;
            if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc))
            {
                if (length < 8 || frame) break;
                CheckSize(BinaryPrimitives.ReadUInt16BigEndian(b[(i + 5)..]), BinaryPrimitives.ReadUInt16BigEndian(b[(i + 3)..]));
                frame = true;
            }
            i += length;
        }
        throw new InvalidDataException();
    }

    public static Bitmap Flatten(Image input)
    {
        CheckSize(input.Width, input.Height);
        var result = new Bitmap(input.Width, input.Height, PixelFormat.Format24bppRgb);
        try
        {
            using var graphics = Graphics.FromImage(result);
            graphics.Clear(Color.White);
            graphics.DrawImage(input, new Rectangle(Point.Empty, result.Size), 0, 0, input.Width, input.Height, GraphicsUnit.Pixel);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    public static Bitmap Render(Bitmap source, IReadOnlyList<Mask> masks)
    {
        var result = source.Clone(new Rectangle(Point.Empty, source.Size), PixelFormat.Format24bppRgb);
        try
        {
            using var graphics = Graphics.FromImage(result);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            foreach (var mask in masks.Where(m => m.Kind == MaskKind.Mosaic))
                DrawMosaic(graphics, source, mask.Padded(source.Size));
            foreach (var mask in masks.Where(m => m.Kind == MaskKind.Solid))
            {
                using var brush = new SolidBrush(Color.FromArgb(mask.Argb | unchecked((int)0xff000000)));
                graphics.FillRectangle(brush, mask.Padded(source.Size));
            }
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    public static void DrawMosaic(Graphics graphics, Bitmap source, Rectangle area)
    {
        if (area.Width < 1 || area.Height < 1) return;
        using var small = new Bitmap(Math.Max(1, (area.Width + 15) / 16), Math.Max(1, (area.Height + 15) / 16));
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.DrawImage(source, new Rectangle(Point.Empty, small.Size), area, GraphicsUnit.Pixel);
        }
        var state = graphics.Save();
        graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        graphics.DrawImage(small, area, new Rectangle(Point.Empty, small.Size), GraphicsUnit.Pixel);
        graphics.Restore(state);
    }

    public static byte[] Png(Bitmap image)
    {
        using var stream = new MemoryStream();
        image.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    public static void Save(Bitmap rendered, string path, bool overwrite, string? original, FileIdentity? id)
    {
        var target = overwrite ? ImageOutput.Existing(path) ?? throw new IOException() : (FileIdentity?)null;
        Save(rendered, path, target, original, id);
    }

    public static void Save(Bitmap rendered, string path, FileIdentity? approvedTarget, string? original, FileIdentity? id,
        ImageOutput.SecuritySnapshot? approvedSecurity = null) =>
        ImageOutput.WritePng(path, approvedTarget, original, id, stream => rendered.Save(stream, ImageFormat.Png), approvedSecurity);

    public static void AtomicWrite(string path, bool overwrite, Action<Stream> write)
    {
        string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".privacy-masker-{Guid.NewGuid():N}.tmp");
        bool owned = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = true;
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            if (overwrite) File.Replace(temp, path, null);
            else File.Move(temp, path);
            owned = false;
        }
        finally { if (owned) File.Delete(temp); }
    }

    internal static void CheckLocal(string path)
    {
        string full = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(full);
        if (root is null || root.Length != 3 || root[1] != ':' || full.AsSpan(2).Contains(':') ||
            new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram or DriveType.CDRom))
            throw new IOException();
        string current = root;
        foreach (string segment in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new IOException();
            }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
        }
    }

    internal readonly record struct FileIdentity(uint Volume, ulong Id)
    {
        public static FileIdentity Of(FileStream stream) => Of(stream.SafeFileHandle);

        public static FileIdentity Of(SafeFileHandle handle)
        {
            if (!GetFileInformationByHandle(handle, out var info)) throw new IOException();
            return new FileIdentity(info.Volume, ((ulong)info.High << 32) | info.Low);
        }

        public static FileAttributes Attributes(SafeFileHandle handle)
        {
            if (!GetFileInformationByHandle(handle, out var info)) throw new IOException();
            return (FileAttributes)info.Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Information
        {
            public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
            public uint Volume, SizeHigh, SizeLow, Links, High, Low;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out Information info);
    }
}

