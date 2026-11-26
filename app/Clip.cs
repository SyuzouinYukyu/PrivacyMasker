using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PrivacyMasker;

internal static class Clip
{
    private const uint BitmapFormat = 2;
    private const uint Dib = 8;

    public static Bitmap Paste(IntPtr? expectedOwner = null)
    {
        byte[]? png = null;
        Open(IntPtr.Zero);
        try
        {
            if (expectedOwner is { } owner && owner != GetClipboardOwner())
                throw new ClipboardChangedException();
            uint pngFormat = Format("PNG");
            if (IsClipboardFormatAvailable(pngFormat))
                png = CopyPng(pngFormat);
            else
            {
                var handle = GetClipboardData(BitmapFormat);
                if (handle == IntPtr.Zero ||
                    GetObject(handle, Marshal.SizeOf<BitmapInformation>(), out var information) == 0)
                    throw new InvalidDataException();
                Images.CheckSize(information.Width, information.Height);
                using var bitmap = Image.FromHbitmap(handle);
                return Images.Flatten(bitmap);
            }
        }
        finally { CloseClipboard(); }
        using var stream = new MemoryStream(png, false);
        return Images.Decode(stream, clipboardPng: true);
    }

    private static byte[] CopyPng(uint format)
    {
        IntPtr handle = GetClipboardData(format);
        nuint length = GlobalSize(handle);
        if (length is < 12 or > 128 * 1024 * 1024) throw new InvalidDataException();
        IntPtr pointer = GlobalLock(handle);
        if (pointer == IntPtr.Zero) throw new ExternalException();
        try
        {
            var bytes = new byte[(int)length];
            Marshal.Copy(pointer, bytes, 0, bytes.Length);
            return bytes;
        }
        finally { GlobalUnlock(handle); }
    }

    public static byte[] BitmapBytes(Bitmap image)
    {
        using var stream = new MemoryStream();
        image.Save(stream, ImageFormat.Bmp);
        return stream.ToArray();
    }

    public static void Publish(IntPtr window, byte[] bmp, byte[] png, bool requireEmpty = false)
    {
        var blocks = new (uint Format, IntPtr Handle)[]
        {
            (Format("ExcludeClipboardContentFromMonitorProcessing"), IntPtr.Zero),
            (Format("CanIncludeInClipboardHistory"), IntPtr.Zero),
            (Format("CanUploadToCloudClipboard"), IntPtr.Zero),
            (Dib, IntPtr.Zero),
            (Format("PNG"), IntPtr.Zero)
        };
        try
        {
            for (int i = 0; i < 3; i++) blocks[i].Handle = Allocate(new byte[4], 0);
            blocks[3].Handle = Allocate(bmp, 14);
            blocks[4].Handle = Allocate(png, 0);
            Open(window);
            try
            {
                if (requireEmpty && CountClipboardFormats() != 0) throw new ClipboardChangedException();
                if (!EmptyClipboard()) throw new ExternalException();
                for (int i = 0; i < blocks.Length; i++)
                {
                    if (SetClipboardData(blocks[i].Format, blocks[i].Handle) == IntPtr.Zero)
                    {
                        EmptyClipboard();
                        throw new ExternalException();
                    }
                    blocks[i].Handle = IntPtr.Zero;
                }
            }
            finally { CloseClipboard(); }
        }
        finally
        {
            foreach (var pair in blocks)
                if (pair.Handle != IntPtr.Zero) GlobalFree(pair.Handle);
        }
    }

    public static void ClearTestImage(IntPtr window)
    {
        Open(window);
        try
        {
            if (GetClipboardOwner() == window && !EmptyClipboard())
                throw new ExternalException("The test clipboard could not be cleared.");
        }
        finally { CloseClipboard(); }
    }

    internal sealed class ClipboardChangedException : ExternalException;

    internal static void Open(IntPtr window)
    {
        // Clipboard monitors can briefly hold the lock immediately after publication.
        for (int i = 0; i < 20; i++)
        {
            if (OpenClipboard(window)) return;
            Thread.Sleep(10);
        }
        throw new ExternalException("The clipboard is busy.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInformation
    {
        public int Type, Width, Height, WidthBytes;
        public ushort Planes, BitsPixel;
        public IntPtr Bits;
    }

    private static uint Format(string name)
    {
        uint format = RegisterClipboardFormat(name);
        return format != 0 ? format : throw new ExternalException();
    }

    private static IntPtr Allocate(byte[] bytes, int offset)
    {
        int count = bytes.Length - offset;
        var handle = GlobalAlloc(0x42, (nuint)count);
        if (handle == IntPtr.Zero) throw new OutOfMemoryException();
        var pointer = GlobalLock(handle);
        if (pointer == IntPtr.Zero)
        {
            GlobalFree(handle);
            throw new ExternalException();
        }
        try { Marshal.Copy(bytes, offset, pointer, count); }
        finally { GlobalUnlock(handle); }
        return handle;
    }

    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr window);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] private static extern int CountClipboardFormats();
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardOwner();
    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")]
    private static extern int GetObject(IntPtr handle, int size, out BitmapInformation info);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(IntPtr memory);
}

