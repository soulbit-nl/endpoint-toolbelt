using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using EndpointToolbelt.Platform;
using Microsoft.Win32.SafeHandles;

namespace EndpointToolbelt.Engine.Disk;

/// <summary>The folder reader and the rights check behind the measurement; tests hand in their own.</summary>
public interface IMeasureSource : IDisposable
{
    /// <summary>Opens a drive's root; null when it cannot be opened or is not the root of its volume (a substituted drive).</summary>
    IDisposable OpenRoot(string root, out DiskWalkRefusal refusal);
    IDisposable OpenChild(IDisposable parent, string name, out DiskWalkRefusal refusal);
    List<DiskWalkEntry> List(IDisposable folder, out DiskWalkRefusal refusal);

    /// <summary>The caller may list this open folder. A folder whose rights cannot be judged counts as one the caller may not list.</summary>
    bool CallerMayList(IDisposable folder);

    /// <summary>The open handle is a folder and no link (checked through the handle itself).</summary>
    bool IsPlainFolder(IDisposable folder);

    /// <summary>The open folder's own full path with long names on the drive of <paramref name="root"/>; null when it cannot be read.</summary>
    string FinalPath(IDisposable folder, string root);
}

/// <summary>One closed folder and its measured size.</summary>
public sealed class ClosedFolder
{
    public string Path { get; set; }
    public long Allocated { get; set; }
    public long Files { get; set; }
    public bool Complete { get; set; } = true;
}

/// <summary>
/// The sizes behind Analyze disk space: the engine measures, as the service, the folders the app's
/// own scan could not open, and only those it may name to the caller. It reaches each one from the
/// drive's root part by part, every part opened relative to the one before it without passing a
/// link, and measures it only when every folder on the way is one the caller may list (judged with
/// the caller's own token groups) and none of them is another user's profile or the profile storage,
/// when the folder's own path is the path asked for, and when the caller may not list the folder
/// itself (or it is another profile or the profile storage). So it names only a folder the caller
/// can already see in its parent, and returns its total size, never a name of anything inside it.
/// Every other path gets the same answer: not measured. Links are not followed; nothing is opened
/// for writing.
/// </summary>
public sealed class DiskMeasure
{
    /// <summary>At most this many closed folders are returned; the rest are counted.</summary>
    public const int MaxClosed = 5000;

    /// <summary>Folders deeper than this are not read: a user can build a tree deep enough to exhaust the stack.</summary>
    public const int MaxDepth = 256;

    private readonly IMeasureSource _source;
    private readonly HashSet<string> _closed;
    private readonly Func<bool> _outOfTime;
    private readonly HashSet<long> _seen = new();

    public List<ClosedFolder> Found { get; } = new();
    public int NotReturned { get; private set; }
    public bool Cut { get; private set; }

    /// <summary>The paths that were not measured: not reached under the rules, or left when the time ran out.</summary>
    public int NotMeasured { get; private set; }

    public DiskMeasure(IMeasureSource source, HashSet<string> closed, Func<bool> outOfTime)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _closed = closed ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _outOfTime = outOfTime ?? (() => false);
    }

    /// <summary>
    /// Measures the folders <paramref name="paths"/> names on the drive of <paramref name="root"/>
    /// ("C:"), each full paths the caller checked to lie below that root. A path that does not pass
    /// the rules is counted in <see cref="NotMeasured"/>, whatever the reason.
    /// </summary>
    public void Measure(string root, IEnumerable<string> paths)
    {
        foreach (var path in paths ?? Enumerable.Empty<string>())
        {
            if (!Cut && _outOfTime()) { Cut = true; }
            if (Cut)
            {
                NotMeasured++;
                continue;
            }
            using var folder = Reach(root, path);
            if (folder == null)
            {
                NotMeasured++;
                continue;
            }
            Add(folder, path);
        }
    }

    /// <summary>The folder <paramref name="path"/> names, open, when it may be measured for the caller; null otherwise.</summary>
    private IDisposable Reach(string root, string path)
    {
        if (path == null || root == null || path.Length <= root.Length || !path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) { return null; }
        var parts = path.Substring(root.Length).Split('\\');
        if (parts.Length > MaxDepth) { return null; }
        var current = _source.OpenRoot(root, out _);
        if (current == null) { return null; }
        var keep = false;
        try
        {
            var reached = root;
            foreach (var part in parts)
            {
                if (part.Length == 0 || part == "." || part == "..") { return null; }
                // Every folder on the way must be one the caller may list and may see into.
                if (DiskScopes.IsClosed(_closed, reached) || !_source.CallerMayList(current)) { return null; }
                var next = _source.OpenChild(current, part, out _);
                if (next == null) { return null; }
                current.Dispose();
                current = next;
                if (!_source.IsPlainFolder(current)) { return null; }
                reached = Join(reached, part);
            }
            // The folder that was opened is the folder that was asked for (no short name, no other spelling).
            if (!string.Equals(_source.FinalPath(current, root), path, StringComparison.OrdinalIgnoreCase)) { return null; }
            // A folder the caller may list is read by the app itself; the service gives it no size.
            if (!DiskScopes.IsClosed(_closed, path) && _source.CallerMayList(current)) { return null; }
            keep = true;
            return current;
        }
        finally
        {
            if (!keep) { current.Dispose(); }
        }
    }

    private void Add(IDisposable folder, string path)
    {
        if (Found.Count >= MaxClosed)
        {
            // Not returned, so not read either.
            NotReturned++;
            return;
        }
        var item = new ClosedFolder { Path = path };
        Sum(folder, item, 0);
        Found.Add(item);
    }

    private void Sum(IDisposable folder, ClosedFolder total, int depth)
    {
        if (depth >= MaxDepth)
        {
            total.Complete = false;
            return;
        }
        if (_outOfTime())
        {
            Cut = true;
            total.Complete = false;
            return;
        }
        var entries = _source.List(folder, out var refusal);
        if (refusal != DiskWalkRefusal.None) { total.Complete = false; }
        foreach (var entry in entries)
        {
            if (entry.IsLink) { continue; }
            if (!entry.IsFolder)
            {
                if (entry.FileId != 0 && !_seen.Add(entry.FileId)) { continue; }
                total.Allocated += entry.Allocated;
                total.Files++;
                continue;
            }
            using var child = _source.OpenChild(folder, entry.Name, out _);
            if (child == null)
            {
                total.Complete = false;
                continue;
            }
            Sum(child, total, depth + 1);
            if (Cut) { return; }
        }
    }

    private static string Join(string folder, string name) => folder.EndsWith("\\", StringComparison.Ordinal) ? folder + name : folder + "\\" + name;
}

/// <summary>
/// The real reader: <see cref="DiskWalk"/> as the service, and the caller's right to list a folder
/// judged by Windows' own access check (Authz) against the folder's security descriptor, for a
/// context built from the caller's SID and the groups of the caller's own token.
/// </summary>
public sealed class NativeMeasureSource : IMeasureSource
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SidAndAttributes
    {
        public IntPtr Sid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AuthzAccessRequest
    {
        public uint DesiredAccess;
        public IntPtr PrincipalSelfSid;
        public IntPtr ObjectTypeList;
        public uint ObjectTypeListLength;
        public IntPtr OptionalArguments;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AuthzAccessReply
    {
        public uint ResultListLength;
        public IntPtr GrantedAccessMask;
        public IntPtr SaclEvaluationResults;
        public IntPtr Error;
    }

    [DllImport("authz.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AuthzInitializeResourceManager(uint flags, IntPtr accessCheck, IntPtr computeGroups, IntPtr freeGroups, string name, out IntPtr manager);

    [DllImport("authz.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AuthzInitializeContextFromSid(uint flags, byte[] userSid, IntPtr manager, IntPtr expiration, Luid identifier, IntPtr dynamicGroupArgs, out IntPtr context);

    [DllImport("authz.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AuthzAddSidsToContext(IntPtr context, SidAndAttributes[] sids, uint sidCount, IntPtr restrictedSids, uint restrictedCount, out IntPtr newContext);

    [DllImport("authz.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AuthzAccessCheck(uint flags, IntPtr context, ref AuthzAccessRequest request, IntPtr auditEvent, IntPtr securityDescriptor,
        IntPtr optionalDescriptors, uint optionalCount, ref AuthzAccessReply reply, IntPtr results);

    [DllImport("authz.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AuthzFreeContext(IntPtr context);

    [DllImport("authz.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AuthzFreeResourceManager(IntPtr manager);

    [DllImport("advapi32.dll")]
    private static extern uint GetSecurityInfo(SafeFileHandle handle, int objectType, uint securityInfo,
        out IntPtr owner, out IntPtr group, out IntPtr dacl, out IntPtr sacl, out IntPtr descriptor);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    private const uint AuthzRmFlagNoAudit = 0x1;
    private const uint AuthzSkipTokenGroups = 0x2;
    private const int SeFileObject = 1;
    private const uint OwnerGroupDacl = 0x1 | 0x2 | 0x4;
    private const uint FileListDirectory = 0x1;
    // The integrity label is no group for an access check; Authz refuses it among the groups.
    private const uint GroupIntegrity = 0x20;
    private const uint GroupIntegrityEnabled = 0x40;

    private IntPtr _manager;
    private IntPtr _base;
    private IntPtr _context;
    private readonly List<IntPtr> _sidMemory = new();

    /// <summary>Builds the caller's access context; throws when Windows refuses it (the run then measures nothing).</summary>
    public NativeMeasureSource(string callerSid, IReadOnlyList<(string Sid, uint Attributes)> groups)
    {
        if (string.IsNullOrEmpty(callerSid) || groups == null || groups.Count == 0) { throw new InvalidOperationException("The caller's identity is missing."); }
        try
        {
            if (!AuthzInitializeResourceManager(AuthzRmFlagNoAudit, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, null, out _manager))
            {
                throw new InvalidOperationException("The access check could not start (error " + Marshal.GetLastWin32Error() + ").");
            }
            var user = new SecurityIdentifier(callerSid);
            var userBytes = new byte[user.BinaryLength];
            user.GetBinaryForm(userBytes, 0);
            if (!AuthzInitializeContextFromSid(AuthzSkipTokenGroups, userBytes, _manager, IntPtr.Zero, default, IntPtr.Zero, out _base))
            {
                throw new InvalidOperationException("The caller's access context could not be made (error " + Marshal.GetLastWin32Error() + ").");
            }
            var list = new List<SidAndAttributes>();
            foreach (var (sid, attributes) in groups)
            {
                if ((attributes & (GroupIntegrity | GroupIntegrityEnabled)) != 0) { continue; }
                var identifier = new SecurityIdentifier(sid);
                var bytes = new byte[identifier.BinaryLength];
                identifier.GetBinaryForm(bytes, 0);
                var memory = Marshal.AllocHGlobal(bytes.Length);
                _sidMemory.Add(memory);
                Marshal.Copy(bytes, 0, memory, bytes.Length);
                list.Add(new SidAndAttributes { Sid = memory, Attributes = attributes });
            }
            if (!AuthzAddSidsToContext(_base, list.ToArray(), (uint)list.Count, IntPtr.Zero, 0, out _context))
            {
                throw new InvalidOperationException("The caller's groups could not be added (error " + Marshal.GetLastWin32Error() + ").");
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public IDisposable OpenRoot(string root, out DiskWalkRefusal refusal)
    {
        var handle = DiskWalk.OpenRoot(root, true, out refusal);
        // A drive letter that is no volume's root (a substituted folder) would not say where a folder really is.
        if (handle != null && DiskWalk.PathOnVolume(handle) != "\\")
        {
            handle.Dispose();
            refusal = DiskWalkRefusal.Other;
            return null;
        }
        return handle;
    }

    public bool IsPlainFolder(IDisposable folder) => folder is SafeFileHandle handle && DiskWalk.IsPlainFolder(handle);

    public string FinalPath(IDisposable folder, string root)
    {
        if (!(folder is SafeFileHandle handle) || root == null || root.Length != 3) { return null; }
        var onVolume = DiskWalk.PathOnVolume(handle);
        if (onVolume == null || onVolume.Length == 0 || onVolume[0] != '\\') { return null; }
        return onVolume == "\\" ? root : root + onVolume.Substring(1).TrimEnd('\\');
    }

    public IDisposable OpenChild(IDisposable parent, string name, out DiskWalkRefusal refusal) =>
        DiskWalk.OpenChild((SafeFileHandle)parent, name, true, out refusal);

    public List<DiskWalkEntry> List(IDisposable folder, out DiskWalkRefusal refusal) => DiskWalk.List((SafeFileHandle)folder, out refusal);

    public bool CallerMayList(IDisposable folder)
    {
        if (_context == IntPtr.Zero || !(folder is SafeFileHandle handle) || handle.IsInvalid) { return false; }
        if (GetSecurityInfo(handle, SeFileObject, OwnerGroupDacl, out _, out _, out _, out _, out var descriptor) != 0 || descriptor == IntPtr.Zero) { return false; }
        var granted = Marshal.AllocHGlobal(4);
        var error = Marshal.AllocHGlobal(4);
        try
        {
            Marshal.WriteInt32(granted, 0);
            Marshal.WriteInt32(error, 5);
            var request = new AuthzAccessRequest { DesiredAccess = FileListDirectory };
            var reply = new AuthzAccessReply { ResultListLength = 1, GrantedAccessMask = granted, Error = error };
            if (!AuthzAccessCheck(0, _context, ref request, IntPtr.Zero, descriptor, IntPtr.Zero, 0, ref reply, IntPtr.Zero)) { return false; }
            return Marshal.ReadInt32(error) == 0 && (unchecked((uint)Marshal.ReadInt32(granted)) & FileListDirectory) != 0;
        }
        finally
        {
            Marshal.FreeHGlobal(granted);
            Marshal.FreeHGlobal(error);
            LocalFree(descriptor);
        }
    }

    public void Dispose()
    {
        if (_context != IntPtr.Zero) { AuthzFreeContext(_context); _context = IntPtr.Zero; }
        if (_base != IntPtr.Zero) { AuthzFreeContext(_base); _base = IntPtr.Zero; }
        if (_manager != IntPtr.Zero) { AuthzFreeResourceManager(_manager); _manager = IntPtr.Zero; }
        foreach (var memory in _sidMemory) { Marshal.FreeHGlobal(memory); }
        _sidMemory.Clear();
    }
}
