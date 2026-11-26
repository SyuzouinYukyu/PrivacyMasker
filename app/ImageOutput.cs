using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using Microsoft.Win32.SafeHandles;

namespace PrivacyMasker;

internal static class ImageOutput
{
    private const int OpenExisting = 3, CreateNew = 1;
    private const int ShareRead = 1, ShareWrite = 2, ShareDelete = 4;
    private const uint ListDirectory = 1, ReadAttributes = 0x80, Delete = 0x10000, OpenReparsePoint = 0x200000,
        BackupSemantics = 0x02000000, Read = 0x80000000, Write = 0x40000000;

    public static Images.FileIdentity? Existing(string path) => Inspect(path, captureSecurity: false)?.Identity;

    internal sealed record Destination(Images.FileIdentity Identity, SecuritySnapshot? Security);
    internal sealed record SecuritySnapshot(bool Encrypted, byte[] Access, byte[] Mandatory)
    {
        public bool Matches(SecuritySnapshot other) => Encrypted == other.Encrypted &&
            Access.AsSpan().SequenceEqual(other.Access) && Mandatory.AsSpan().SequenceEqual(other.Mandatory);
    }

    internal sealed class TransactionUnavailable(Exception cause) :
        IOException("The destination does not support a protected PNG transaction.", cause);

    internal static Destination? Inspect(string path, bool captureSecurity = true)
    {
        path = Path.GetFullPath(path);
        Images.CheckLocal(path);
        var directories = new List<SafeFileHandle>();
        try
        {
            PinDirectories(Path.GetDirectoryName(path) ?? throw new IOException(), directories);
            using var target = OpenTarget(path);
            return new Destination(Images.FileIdentity.Of(target), captureSecurity ? ReadSecurity(target) : null);
        }
        catch (IOException error) when (error.InnerException is Win32Exception { NativeErrorCode: 2 })
        {
            return null;
        }
        finally
        {
            foreach (var handle in directories) handle.Dispose();
        }
    }

    public static void WritePng(string path, Images.FileIdentity? approvedTarget, string? original,
        Images.FileIdentity? originalId, Action<Stream> encode, SecuritySnapshot? approvedSecurity = null)
    {
        path = Path.GetFullPath(path);
        Images.CheckLocal(path);
        if (original is not null && string.Equals(path, Path.GetFullPath(original), StringComparison.OrdinalIgnoreCase))
            throw new IOException();
        if (original is null != (originalId is null)) throw new IOException();

        string directory = Path.GetDirectoryName(path) ?? throw new IOException();
        var directories = new List<SafeFileHandle>();
        try
        {
            PinDirectories(directory, directories);
            if (original is not null)
            {
                original = Path.GetFullPath(original);
                Images.CheckLocal(original);
                PinDirectories(Path.GetDirectoryName(original) ?? throw new IOException(), directories);
            }
            using var originalLease = original is null ? null : Open(original, Read, ShareRead, OpenExisting, OpenReparsePoint);
            if (originalLease is not null && Images.FileIdentity.Of(originalLease) != originalId) throw new IOException();

            if (approvedTarget is not null && approvedTarget == originalId) throw new IOException();
            using var transaction = BeginTransaction();
            if (approvedTarget is null)
            {
                // Reserve the final name without exposing a partial file.
                using var file = OpenTransaction(path, Read | Write, 0, CreateNew, transaction);
                using var stream = new FileStream(file, FileAccess.ReadWrite);
                encode(stream);
                stream.Flush(flushToDisk: true);
            }
            else
            {
                string temp = Path.Combine(directory, $".privacy-masker-{Guid.NewGuid():N}.tmp");
                using var file = OpenTransaction(temp, Read | Write | Delete, 0, CreateNew, transaction);
                using var stream = new FileStream(file, FileAccess.ReadWrite);
                encode(stream);
                stream.Flush(flushToDisk: true);

                // The writer lock is held by the transaction. Rename and commit use
                // that same transaction, including when the target handle is closed.
                using (var target = new FileStream(OpenTransaction(path, Read | Write | Delete,
                    ShareRead, OpenExisting, transaction), FileAccess.ReadWrite))
                {
                    var security = ReadSecurity(target);
                    if (Images.FileIdentity.Of(target) != approvedTarget ||
                        approvedSecurity is not null && !approvedSecurity.Matches(security) ||
                        !security.Matches(ReadSecurity(stream)))
                        throw new IOException();
                }
                Rename(file, path);
            }
            if (!CommitTransaction(transaction)) throw IoError();
        }
        finally
        {
            foreach (var handle in directories) handle.Dispose();
        }
    }

    private static FileStream OpenTarget(string path) =>
        new(Open(path, Read, ShareRead | ShareDelete, OpenExisting, OpenReparsePoint), FileAccess.Read);

    private static void PinDirectories(string directory, List<SafeFileHandle> handles)
    {
        string root = Path.GetPathRoot(directory) ?? throw new IOException();
        string current = root;
        // Open each existing directory without delete sharing before descending into it.
        foreach (string segment in directory[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            handles.Add(Open(current, ListDirectory | ReadAttributes, ShareRead | ShareWrite, OpenExisting,
                BackupSemantics | OpenReparsePoint, directory: true));
        }
    }

    private static SecuritySnapshot ReadSecurity(FileStream stream) =>
        new(Images.FileIdentity.Attributes(stream.SafeFileHandle).HasFlag(FileAttributes.Encrypted),
            stream.GetAccessControl().GetSecurityDescriptorBinaryForm(), MandatorySecurity(stream.SafeFileHandle));

    private static byte[] MandatorySecurity(SafeFileHandle file)
    {
        // Keep mandatory integrity labels and central access policy information as well as owner and DACL.
        const uint security = 0x10 | 0x20 | 0x40 | 0x80;
        if (GetSecurityInfo(file, 1, security, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out var descriptor) != 0)
            throw new IOException();
        try
        {
            int length = GetSecurityDescriptorLength(descriptor);
            if (length is < 20 or > 65536) throw new IOException();
            var bytes = new byte[length];
            Marshal.Copy(descriptor, bytes, 0, length);
            return bytes;
        }
        finally { LocalFree(descriptor); }
    }

    private static SafeFileHandle Open(string path, uint access, int share, int creation, uint flags, bool directory = false)
    {
        var handle = CreateFile(path, access, share, IntPtr.Zero, creation, flags, IntPtr.Zero);
        return VerifyHandle(handle, directory);
    }

    private static SafeFileHandle BeginTransaction()
    {
        try
        {
            var transaction = CreateTransaction(IntPtr.Zero, IntPtr.Zero, 0, 0, 0, 0, null);
            if (!transaction.IsInvalid) return transaction;
            var error = IoError();
            transaction.Dispose();
            throw new TransactionUnavailable(error);
        }
        catch (Exception error) when (error is EntryPointNotFoundException or DllNotFoundException)
        {
            throw new TransactionUnavailable(error);
        }
    }

    private static SafeFileHandle OpenTransaction(string path, uint access, int share, int creation,
        SafeFileHandle transaction)
    {
        try
        {
            var handle = CreateFileTransacted(path, access, share, IntPtr.Zero, creation,
                OpenReparsePoint, IntPtr.Zero, transaction, IntPtr.Zero, IntPtr.Zero);
            return VerifyHandle(handle, directory: false);
        }
        catch (IOException error) when (error.InnerException is Win32Exception
            { NativeErrorCode: 1 or 50 or 120 or 6805 or 6811 or 6818 or 6832 })
        {
            throw new TransactionUnavailable(error);
        }
        catch (EntryPointNotFoundException error) { throw new TransactionUnavailable(error); }
    }

    private static SafeFileHandle VerifyHandle(SafeFileHandle handle, bool directory)
    {
        if (handle.IsInvalid)
        {
            var error = IoError();
            handle.Dispose();
            throw error;
        }
        try
        {
            var attributes = Images.FileIdentity.Attributes(handle);
            if ((attributes & FileAttributes.ReparsePoint) != 0 || attributes.HasFlag(FileAttributes.Directory) != directory)
                throw new IOException();
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    private static void Rename(SafeFileHandle file, string path)
    {
        const int nameLengthOffset = 16, nameOffset = 20; // FILE_RENAME_INFO on Windows x64
        var name = System.Text.Encoding.Unicode.GetBytes(path);
        var info = new byte[Math.Max(24, nameOffset + name.Length)];
        info[0] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(nameLengthOffset), name.Length);
        name.CopyTo(info, nameOffset);
        if (!SetFileInformationByHandle(file, 3, info, info.Length)) throw IoError();
    }

    private static IOException IoError() => new("Windows could not complete the image file operation.",
        new Win32Exception(Marshal.GetLastPInvokeError()));

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, int share, IntPtr security,
        int creation, uint flags, IntPtr template);

    [DllImport("ktmw32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateTransaction(IntPtr attributes, IntPtr unitOfWork,
        uint options, uint isolationLevel, uint isolationFlags, uint timeout, string? description);

    [DllImport("ktmw32.dll", SetLastError = true)]
    private static extern bool CommitTransaction(SafeFileHandle transaction);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileTransactedW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileTransacted(string path, uint access, int share, IntPtr security,
        int creation, uint flags, IntPtr template, SafeFileHandle transaction, IntPtr miniVersion, IntPtr extended);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, byte[] buffer, int size);

    [DllImport("advapi32.dll")]
    private static extern uint GetSecurityInfo(SafeFileHandle file, int type, uint information, IntPtr owner,
        IntPtr group, IntPtr dacl, IntPtr sacl, out IntPtr descriptor);

    [DllImport("advapi32.dll")]
    private static extern int GetSecurityDescriptorLength(IntPtr descriptor);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}

