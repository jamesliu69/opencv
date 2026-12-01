using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace VisionPro
{
    /// <summary>
    ///     Windows file handles pin every ancestor and the exact file being verified.
    ///     Delete is committed on that same exclusive handle, without a check/close/path-delete race.
    /// </summary>
    internal static class LogRetentionFiles
    {
        private const uint GenericRead      = 0x80000000, DeleteAccess = 0x00010000;
        private const uint ListDirectory    = 0x00000001;
        private const uint ShareReadWrite   = 3,          OpenExisting    = 3;
        private const uint OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000;
        private const int  DispositionInfo  = 4;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out HandleInfo info);

        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, ref byte information, uint size);

        private static IOException Error(string path) => new($"無法獨占驗證或清除：{path}", new Win32Exception(Marshal.GetLastWin32Error()));

        private static SafeFileHandle Open(string path, uint access, uint share, uint flags)
        {
            // Explicit extended-length Win32 path; no normalization by CreateFileW.
            string full = Path.GetFullPath(path);

            if(!full.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                full = full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
            }
            var handle = CreateFileW(full, access, share, IntPtr.Zero, OpenExisting, flags, IntPtr.Zero);

            if(handle.IsInvalid)
            {
                var error = Error(path);
                handle.Dispose();
                throw error;
            }
            return handle;
        }

        private static HandleInfo Info(SafeFileHandle handle, string path)
        {
            if(!GetFileInformationByHandle(handle, out var info))
            {
                throw Error(path);
            }
            return info;
        }

        private static void RequirePlain(HandleInfo info, bool directory, string path)
        {
            var attrs = (FileAttributes)info.Attributes;

            if((attrs & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 || (attrs & FileAttributes.Directory) != 0 != directory)
            {
                throw new InvalidDataException("拒絕重新解析點、裝置或不符型態：" + path);
            }
        }

        internal static IDisposable PinDirectory(string path)
        {
            var chain = new Stack<string>();

            for(DirectoryInfo? item = new(Path.GetFullPath(path)); item is not null; item = item.Parent)
                chain.Push(item.FullName);
            var handles = new List<SafeFileHandle>();

            try
            {
                foreach(string directory in chain)
                {
                    // Do not grant FILE_SHARE_DELETE: the checked directory cannot be renamed
                    // or replaced while child paths are used.
                    _ = File.GetAttributes(directory);

                    // Access zero does not establish a Windows share-mode reservation.
                    var handle = Open(directory, ListDirectory, ShareReadWrite, OpenReparsePoint | BackupSemantics);
                    handles.Add(handle);
                    RequirePlain(Info(handle, directory), true, directory);
                }
                return new DirectoryLease(handles);
            }
            catch
            {
                foreach(var handle in handles.AsEnumerable().Reverse())
                    handle.Dispose();
                throw;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileTime
        {
            public uint Low, High;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HandleInfo
        {
            public uint     Attributes;
            public FileTime Created,      Accessed, Written;
            public uint     VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        private sealed class DirectoryLease(List<SafeFileHandle> handles) : IDisposable
        {
            public void Dispose()
            {
                foreach(var handle in handles.AsEnumerable().Reverse())
                    handle.Dispose();
                handles.Clear();
            }
        }

        internal sealed record Fingerprint(long Bytes, DateTimeOffset LastWriteUtc, uint Volume, ulong FileId, string Sha256);

        internal sealed class LockedFile : IDisposable
        {
            private readonly string     _path;
            private readonly FileStream _stream;

            internal LockedFile(string path)
            {
                _path = path;
                var handle = Open(path, GenericRead | DeleteAccess, 0, OpenReparsePoint);

                try
                {
                    var info = Info(handle, path);
                    RequirePlain(info, false, path);

                    if(info.Links != 1 || ((FileAttributes)info.Attributes & FileAttributes.ReadOnly) != 0)
                    {
                        throw new InvalidDataException("拒絕硬連結或唯讀 Log：" + path);
                    }
                    _stream = new FileStream(handle, FileAccess.Read);

                    try
                    {
                        var written = new DateTimeOffset(DateTime.FromFileTimeUtc((long)(((ulong)info.Written.High << 32) | info.Written.Low)));
                        var size    = checked((long)(((ulong)info.SizeHigh << 32) | info.SizeLow));
                        Identity = new Fingerprint(size, written, info.VolumeSerial, ((ulong)info.IndexHigh << 32) | info.IndexLow, Convert.ToHexString(SHA256.HashData(_stream)));

                        if(_stream.Length != size || _stream.Position != size)
                        {
                            throw new IOException("Log 讀取長度不符：" + path);
                        }
                    }
                    catch
                    {
                        _stream.Dispose();
                        throw;
                    }
                }
                catch
                {
                    handle.Dispose();
                    throw;
                }
            }

            internal Fingerprint Identity { get; }

            public void Dispose() => _stream.Dispose();

            internal void DeleteConfirmed()
            {
                byte delete = 1;

                if(!SetFileInformationByHandle(_stream.SafeFileHandle, DispositionInfo, ref delete, 1))
                {
                    throw Error(_path);
                }

                // Deletion is finalized by closing this very handle.
                _stream.Dispose();
            }
        }
    }
}
