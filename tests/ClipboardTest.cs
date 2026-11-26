using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PrivacyMasker;

internal static class ClipboardTest
{
    public static bool Enabled =>
        Environment.GetEnvironmentVariable("PRIVACYMASKER_TEST_EMPTY_CLIPBOARD") == "1" ||
        Environment.GetEnvironmentVariable("PRIVACYMASKER_TEST_SANDBOX") == "1" &&
        string.Equals(Environment.UserName, "WDAGUtilityAccount", StringComparison.OrdinalIgnoreCase);

    public static (long Output, long Paste) Run(string pngPath)
    {
        // Run only when explicitly enabled. The publish operation checks that the clipboard is empty
        // while it holds the clipboard lock, and cleanup preserves changes from any other program.
        if (!Enabled) throw new InvalidOperationException();
        using var owner = new Form();
        var handle = owner.Handle;
        using var source = new Bitmap(1920, 1080, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(source)) graphics.Clear(Color.Crimson);
        var region = new Rectangle(5, 12, 500, 45);
        var timer = Stopwatch.StartNew();
        using var rendered = Images.Render(source, [new Mask(region, Color.Black.ToArgb(), 4, MaskKind.Solid, 0)]);
        var bmp = Clip.BitmapBytes(rendered);
        var png = Images.Png(rendered);
        Clip.Publish(handle, bmp, png, requireEmpty: true);
        try
        {
            long output = timer.ElapsedMilliseconds;
            timer.Restart();
            using var input = Clip.Paste(handle);
            long paste = timer.ElapsedMilliseconds;
            Images.Save(rendered, pngPath, false, null, null);
            if (input.Size != source.Size || input.GetPixel(5, 12).ToArgb() != Color.Black.ToArgb() ||
                input.GetPixel(1, 12).ToArgb() != Color.Black.ToArgb() || input.GetPixel(5, 8).ToArgb() != Color.Black.ToArgb() ||
                input.GetPixel(5, 60).ToArgb() != Color.Black.ToArgb() || input.GetPixel(505, 12).ToArgb() != Color.Crimson.ToArgb() ||
                input.GetPixel(0, 0).ToArgb() != Color.Crimson.ToArgb() ||
                !PrivateFormats(handle, File.ReadAllBytes(pngPath), bmp.AsSpan(14)))
                throw new InvalidOperationException();
            return (output, paste);
        }
        finally { Clip.ClearTestImage(handle); }
    }

    private static bool PrivateFormats(IntPtr owner, byte[] pngBytes, ReadOnlySpan<byte> dibBytes)
    {
        Clip.Open(IntPtr.Zero);
        try
        {
            if (GetClipboardOwner() != owner) throw new Clip.ClipboardChangedException();
            uint exclusion = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
            uint history = RegisterClipboardFormat("CanIncludeInClipboardHistory");
            uint cloud = RegisterClipboardFormat("CanUploadToCloudClipboard");
            uint png = RegisterClipboardFormat("PNG");
            return IsClipboardFormatAvailable(exclusion) && ZeroDword(history) && ZeroDword(cloud) &&
                ExactBytes(png, pngBytes) && ExactBytes(8, dibBytes) &&
                !IsClipboardFormatAvailable(1) && !IsClipboardFormatAvailable(13);
        }
        finally { CloseClipboard(); }
    }

    private static unsafe bool ExactBytes(uint format, ReadOnlySpan<byte> expected)
    {
        IntPtr item = GetClipboardData(format);
        if (item == IntPtr.Zero || GlobalSize(item) < (nuint)expected.Length) return false;
        IntPtr data = GlobalLock(item);
        if (data == IntPtr.Zero) return false;
        try { return new ReadOnlySpan<byte>((void*)data, expected.Length).SequenceEqual(expected); }
        finally { GlobalUnlock(item); }
    }

    private static bool ZeroDword(uint type)
    {
        IntPtr item = GetClipboardData(type);
        if (item == IntPtr.Zero) return false;
        IntPtr data = GlobalLock(item);
        if (data == IntPtr.Zero) return false;
        try { return Marshal.ReadInt32(data) == 0; }
        finally { GlobalUnlock(item); }
    }

    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string format);
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardOwner();
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(IntPtr handle);
}

