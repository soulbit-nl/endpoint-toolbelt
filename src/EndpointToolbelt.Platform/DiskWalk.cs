// Reads folders for the disk space analysis without opening a single file: each folder is opened
// relative to its parent's handle with OBJ_DONT_REPARSE and FILE_OPEN_REPARSE_POINT, and its
// entries come from one directory query that already holds every entry's allocated size,
// attributes and file ID. A link is never followed: a reparse point is reported as an entry
// with its attribute set, and the caller decides to skip it. Nothing is written.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EndpointToolbelt.Platform
{
    /// <summary>One entry of a folder, as the folder's own listing gives it.</summary>
    public sealed class DiskWalkEntry
    {
        public string Name { get; set; }
        public bool IsFolder { get; set; }

        /// <summary>
        /// A link to somewhere else (a junction, a symbolic link or a mount point: a reparse point
        /// whose tag is a name surrogate). A cloud file or folder (OneDrive) is a reparse point too,
        /// but no link: it is read like any other, at the space it takes on this drive.
        /// </summary>
        public bool IsLink { get; set; }

        /// <summary>The space the file takes on the drive (its allocation), in bytes.</summary>
        public long Allocated { get; set; }

        /// <summary>The file's own length in bytes.</summary>
        public long Length { get; set; }

        /// <summary>The file's ID on its volume; 0 when the file system has none. Hard links share it.</summary>
        public long FileId { get; set; }

        /// <summary>When the file was last changed, as a Windows file time (UTC); 0 when unknown.</summary>
        public long Written { get; set; }
    }

    /// <summary>Why a folder could not be opened or listed.</summary>
    public enum DiskWalkRefusal
    {
        None,
        AccessDenied,
        NotFound,
        Link,
        Other,
    }

    /// <summary>The folder reader of the disk space analysis (see the file header).</summary>
    public static class DiskWalk
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct UnicodeString
        {
            public ushort Length;
            public ushort MaximumLength;
            public IntPtr Buffer;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ObjectAttributes
        {
            public int Length;
            public IntPtr RootDirectory;
            public IntPtr ObjectName;
            public uint Attributes;
            public IntPtr SecurityDescriptor;
            public IntPtr SecurityQualityOfService;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoStatusBlock
        {
            public IntPtr Status;
            public IntPtr Information;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("ntdll.dll")]
        private static extern int NtCreateFile(out IntPtr handle, uint access, ref ObjectAttributes attributes, out IoStatusBlock status,
            IntPtr allocationSize, uint fileAttributes, uint share, uint disposition, uint options, IntPtr eaBuffer, uint eaLength);

        [DllImport("ntdll.dll")]
        private static extern int NtQueryDirectoryFile(SafeFileHandle handle, IntPtr eventHandle, IntPtr apcRoutine, IntPtr apcContext,
            out IoStatusBlock status, IntPtr buffer, uint length, int infoClass, [MarshalAs(UnmanagedType.U1)] bool singleEntry,
            IntPtr fileName, [MarshalAs(UnmanagedType.U1)] bool restartScan);

        [DllImport("ntdll.dll")]
        private static extern uint RtlNtStatusToDosError(int status);

        [StructLayout(LayoutKind.Sequential)]
        private struct FileAttributeTagInfo
        {
            public uint FileAttributes;
            public uint ReparseTag;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, out FileAttributeTagInfo info, uint size);

        private const int FileAttributeTagInfoClass = 9;

        [StructLayout(LayoutKind.Sequential)]
        private struct FileStandardInfo
        {
            public long AllocationSize;
            public long EndOfFile;
            public uint NumberOfLinks;
            [MarshalAs(UnmanagedType.U1)] public bool DeletePending;
            [MarshalAs(UnmanagedType.U1)] public bool Directory;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, out FileStandardInfo info, uint size);

        private const int FileStandardInfoClass = 1;

        private const uint FileListDirectory = 0x1;
        private const uint FileReadAttributes = 0x80;
        private const uint ReadControl = 0x20000;
        private const uint Synchronize = 0x100000;
        private const uint ShareAll = 0x7;
        private const uint OpenExisting = 3;
        private const uint FileOpen = 1;
        private const uint FlagBackupSemantics = 0x02000000;
        private const uint FlagOpenReparsePoint = 0x00200000;
        private const uint FileDirectoryFile = 0x1;
        private const uint FileNonDirectoryFile = 0x40;
        private const uint FileReadData = 0x1;
        private const uint FileSynchronousIoNonAlert = 0x20;
        private const uint FileOpenReparsePoint = 0x00200000;
        private const uint ObjCaseInsensitive = 0x40;
        private const uint ObjDontReparse = 0x1000;
        private const uint AttributeDirectory = 0x10;
        private const uint AttributeReparsePoint = 0x400;

        // FILE_ID_FULL_DIR_INFORMATION: the listing that carries the allocation and the file ID. Not the
        // "both" form: looking up every short (8.3) name makes a large folder many times slower.
        private const int FileIdFullDirectoryInformation = 38;
        private const int OffsetLastWriteTime = 24;
        private const int OffsetEndOfFile = 40;
        private const int OffsetAllocationSize = 48;
        private const int OffsetFileAttributes = 56;
        private const int OffsetFileNameLength = 60;
        // EaSize: for a reparse point, the listing puts its reparse tag here.
        private const int OffsetReparseTag = 64;
        private const uint TagNameSurrogate = 0x20000000;
        private const int OffsetFileId = 72;
        private const int OffsetFileName = 80;
        private const int BufferSize = 64 * 1024;

        private const int StatusNoMoreFiles = unchecked((int)0x80000006);
        private const int StatusAccessDenied = unchecked((int)0xC0000022);
        private const int StatusObjectNameNotFound = unchecked((int)0xC0000034);
        private const int StatusObjectPathNotFound = unchecked((int)0xC000003A);
        private const int StatusReparsePointEncountered = unchecked((int)0xC000050B);
        private const int StatusNotADirectory = unchecked((int)0xC0000103);

        /// <summary>
        /// Opens the root of a scan, a drive's root folder such as <c>C:\</c>, for listing. Null with
        /// the reason when it cannot be opened. <paramref name="readSecurity"/> also asks for the
        /// right to read the folder's security descriptor.
        /// </summary>
        public static SafeFileHandle OpenRoot(string root, bool readSecurity, out DiskWalkRefusal refusal)
        {
            var handle = CreateFileW(NativeFile.ToExtendedPath(root), Access(readSecurity), ShareAll, IntPtr.Zero, OpenExisting,
                FlagBackupSemantics | FlagOpenReparsePoint, IntPtr.Zero);
            if (!handle.IsInvalid)
            {
                refusal = DiskWalkRefusal.None;
                return handle;
            }
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            refusal = error == 5 ? DiskWalkRefusal.AccessDenied : error is 2 or 3 ? DiskWalkRefusal.NotFound : DiskWalkRefusal.Other;
            return null;
        }

        /// <summary>
        /// Opens a child folder relative to its parent's handle, never through a link. Null with the
        /// reason when it cannot be opened (no right to list it, gone, or a link after all).
        /// </summary>
        public static SafeFileHandle OpenChild(SafeFileHandle parent, string name, bool readSecurity, out DiskWalkRefusal refusal)
            => Open(parent, name, Access(readSecurity), FileDirectoryFile | FileSynchronousIoNonAlert | FileOpenReparsePoint, out refusal);

        /// <summary>
        /// Opens a file (not a folder) relative to its parent folder's handle for reading its data,
        /// never through a link: the name is not reparsed, a reparse point is opened as itself and then
        /// refused, so a file swapped for a link after the parent was listed is never followed. A file
        /// with more than one hard link is refused too. Null
        /// with the reason when it cannot be opened.
        /// </summary>
        public static SafeFileHandle OpenChildFile(SafeFileHandle parent, string name, out DiskWalkRefusal refusal)
        {
            var handle = Open(parent, name, FileReadData | FileReadAttributes | Synchronize, FileNonDirectoryFile | FileSynchronousIoNonAlert | FileOpenReparsePoint, out refusal);
            if (handle == null) { return null; }
            if (!GetFileInformationByHandleEx(handle, FileAttributeTagInfoClass, out FileAttributeTagInfo info, (uint)Marshal.SizeOf<FileAttributeTagInfo>())
                || (info.FileAttributes & (AttributeDirectory | AttributeReparsePoint)) != 0
                || !GetFileInformationByHandleEx(handle, FileStandardInfoClass, out FileStandardInfo standard, (uint)Marshal.SizeOf<FileStandardInfo>())
                || standard.NumberOfLinks != 1)
            {
                handle.Dispose();
                refusal = DiskWalkRefusal.Link;
                return null;
            }
            return handle;
        }

        private static SafeFileHandle Open(SafeFileHandle parent, string name, uint access, uint options, out DiskWalkRefusal refusal)
        {
            if (parent == null || parent.IsInvalid) { throw new ArgumentException("The parent folder is not open.", nameof(parent)); }
            if (string.IsNullOrEmpty(name) || name.IndexOf('\\') >= 0 || name.IndexOf('/') >= 0 || name == "." || name == "..")
            {
                throw new ArgumentException("A child folder is named by its own name only.", nameof(name));
            }
            var nameBuffer = Marshal.StringToHGlobalUni(name);
            var unicode = new UnicodeString { Length = (ushort)(name.Length * 2), MaximumLength = (ushort)(name.Length * 2), Buffer = nameBuffer };
            var unicodePointer = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
            try
            {
                Marshal.StructureToPtr(unicode, unicodePointer, false);
                var attributes = new ObjectAttributes
                {
                    Length = Marshal.SizeOf<ObjectAttributes>(),
                    RootDirectory = parent.DangerousGetHandle(),
                    ObjectName = unicodePointer,
                    Attributes = ObjCaseInsensitive | ObjDontReparse,
                };
                var status = NtCreateFile(out var raw, access, ref attributes, out _, IntPtr.Zero, 0, ShareAll, FileOpen,
                    options, IntPtr.Zero, 0);
                GC.KeepAlive(parent);
                if (status >= 0)
                {
                    refusal = DiskWalkRefusal.None;
                    return new SafeFileHandle(raw, true);
                }
                refusal = status switch
                {
                    StatusAccessDenied => DiskWalkRefusal.AccessDenied,
                    StatusObjectNameNotFound or StatusObjectPathNotFound => DiskWalkRefusal.NotFound,
                    StatusReparsePointEncountered or StatusNotADirectory => DiskWalkRefusal.Link,
                    _ => RtlNtStatusToDosError(status) == 5 ? DiskWalkRefusal.AccessDenied : DiskWalkRefusal.Other,
                };
                return null;
            }
            finally
            {
                Marshal.FreeHGlobal(unicodePointer);
                Marshal.FreeHGlobal(nameBuffer);
            }
        }

        /// <summary>
        /// Every entry of an open folder ("." and ".." left out). A folder whose listing stops with an
        /// error returns the entries read so far and the reason in <paramref name="refusal"/>.
        /// </summary>
        public static List<DiskWalkEntry> List(SafeFileHandle folder, out DiskWalkRefusal refusal)
        {
            var entries = new List<DiskWalkEntry>();
            var buffer = Marshal.AllocHGlobal(BufferSize);
            refusal = DiskWalkRefusal.None;
            try
            {
                var restart = true;
                while (true)
                {
                    var status = NtQueryDirectoryFile(folder, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out _, buffer, BufferSize,
                        FileIdFullDirectoryInformation, false, IntPtr.Zero, restart);
                    restart = false;
                    if (status == StatusNoMoreFiles) { break; }
                    if (status < 0)
                    {
                        refusal = status == StatusAccessDenied ? DiskWalkRefusal.AccessDenied : DiskWalkRefusal.Other;
                        break;
                    }
                    var offset = 0;
                    while (true)
                    {
                        var entry = IntPtr.Add(buffer, offset);
                        var next = Marshal.ReadInt32(entry);
                        var nameLength = Marshal.ReadInt32(entry, OffsetFileNameLength);
                        var name = Marshal.PtrToStringUni(IntPtr.Add(entry, OffsetFileName), nameLength / 2);
                        if (name != "." && name != "..")
                        {
                            var fileAttributes = unchecked((uint)Marshal.ReadInt32(entry, OffsetFileAttributes));
                            var reparse = (fileAttributes & AttributeReparsePoint) != 0;
                            var tag = reparse ? unchecked((uint)Marshal.ReadInt32(entry, OffsetReparseTag)) : 0;
                            entries.Add(new DiskWalkEntry
                            {
                                Name = name,
                                IsFolder = (fileAttributes & AttributeDirectory) != 0,
                                IsLink = IsLinkTag(reparse, tag),
                                Allocated = Math.Max(0, Marshal.ReadInt64(entry, OffsetAllocationSize)),
                                Length = Math.Max(0, Marshal.ReadInt64(entry, OffsetEndOfFile)),
                                FileId = Marshal.ReadInt64(entry, OffsetFileId),
                                Written = Math.Max(0, Marshal.ReadInt64(entry, OffsetLastWriteTime)),
                            });
                        }
                        if (next == 0) { break; }
                        offset += next;
                    }
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
            return entries;
        }

        /// <summary>
        /// True when an open handle is a folder and no link, checked again through the handle (the
        /// listing already left out links, but a folder swapped for a junction after the listing opens
        /// as the junction itself). A reparse point that is no link, such as a cloud folder, is a folder.
        /// </summary>
        public static bool IsPlainFolder(SafeFileHandle folder)
        {
            if (folder == null || folder.IsInvalid || !GetFileInformationByHandleEx(folder, FileAttributeTagInfoClass, out FileAttributeTagInfo info, (uint)Marshal.SizeOf<FileAttributeTagInfo>()))
            {
                return false;
            }
            return (info.FileAttributes & AttributeDirectory) != 0 && !IsLinkTag((info.FileAttributes & AttributeReparsePoint) != 0, info.ReparseTag);
        }

        /// <summary>
        /// The folder a path names, reached from its drive's root without passing a link: every part of
        /// the path is opened relative to the one before it, never through a link, as the scan does.
        /// Returns the folder's own path with its long names (a short name such as PROGRA~1 is spelled
        /// out), or null with <paramref name="refusal"/> saying why not (a link on the way, no right to
        /// open a part, not found).
        /// </summary>
        public static string FolderWithoutLinks(string folder, out DiskWalkRefusal refusal)
        {
            using var handle = OpenFolderWithoutLinks(folder, out var path, out refusal);
            return handle == null ? null : path;
        }

        /// <summary>
        /// Opens the folder a path names as <see cref="FolderWithoutLinks"/> reaches it and keeps it open,
        /// so a scan starts from the very folder that was checked (a part swapped for a link afterwards
        /// cannot redirect it). <paramref name="path"/> is the folder's long-name path. A drive letter that
        /// is not the root of its volume (a substituted folder) is refused: the path would not say where
        /// the folder really is.
        /// </summary>
        public static SafeFileHandle OpenFolderWithoutLinks(string folder, out string path, out DiskWalkRefusal refusal)
        {
            path = null;
            refusal = DiskWalkRefusal.Other;
            if (string.IsNullOrEmpty(folder) || folder.Length < 3 || folder[1] != ':' || folder[2] != '\\') { return null; }
            var parts = folder.Substring(3).Split(PathSeparators, StringSplitOptions.RemoveEmptyEntries);
            var root = folder.Substring(0, 3);
            var current = OpenRoot(root, false, out refusal);
            if (current == null) { return null; }
            var keep = false;
            try
            {
                if (VolumePath(current) != "\\")
                {
                    refusal = DiskWalkRefusal.Other;
                    return null;
                }
                foreach (var part in parts)
                {
                    if (part == "." || part == "..") { refusal = DiskWalkRefusal.Other; return null; }
                    var next = OpenChild(current, part, false, out refusal);
                    if (next == null) { return null; }
                    current.Dispose();
                    current = next;
                    if (!IsPlainFolder(current))
                    {
                        refusal = DiskWalkRefusal.Link;
                        return null;
                    }
                }
                // The walk followed no link, so the folder is on this drive: its path on the volume,
                // with long names, after the drive's root.
                var onVolume = parts.Length == 0 ? "\\" : VolumePath(current);
                if (onVolume == null || onVolume.Length == 0 || onVolume[0] != '\\')
                {
                    refusal = DiskWalkRefusal.Other;
                    return null;
                }
                path = parts.Length == 0 ? root : root + onVolume.Substring(1).TrimEnd('\\');
                refusal = DiskWalkRefusal.None;
                keep = true;
                return current;
            }
            finally
            {
                if (!keep) { current.Dispose(); }
            }
        }

        /// <summary>An open folder's path on its volume with long names ("\" for the root), or null.</summary>
        public static string PathOnVolume(SafeFileHandle folder) => folder == null || folder.IsInvalid ? null : VolumePath(folder);

        private static string VolumePath(SafeFileHandle folder)
        {
            var name = new char[1024];
            var length = GetFinalPathNameByHandleW(folder, name, name.Length, FileNameNormalized | VolumeNameNone);
            if (length >= name.Length)
            {
                // Too long for the first buffer: the answer is the size it needs.
                name = new char[length + 1];
                length = GetFinalPathNameByHandleW(folder, name, name.Length, FileNameNormalized | VolumeNameNone);
            }
            return length <= 0 || length >= name.Length ? null : new string(name, 0, length);
        }

        private const uint FileNameNormalized = 0x0;
        private const uint VolumeNameNone = 0x4;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetFinalPathNameByHandleW(SafeFileHandle handle, [Out] char[] path, int length, uint flags);

        private static readonly char[] PathSeparators = { '\\' };

        /// <summary>A reparse point is a link when its tag is a name surrogate; a tag that cannot be read counts as one.</summary>
        public static bool IsLinkTag(bool reparsePoint, uint tag) => reparsePoint && (tag == 0 || (tag & TagNameSurrogate) != 0);

        private static uint Access(bool readSecurity) =>
            FileListDirectory | FileReadAttributes | Synchronize | (readSecurity ? ReadControl : 0);
    }
}
