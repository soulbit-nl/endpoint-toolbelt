using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace EndpointToolbelt.App.Core;

/// <summary>One entry of a package as the reader lists it.</summary>
public sealed class SafeZipEntry
{
    /// <summary>The entry's path inside the package, with forward slashes.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>The size the package declares for the entry once unpacked.</summary>
    public long Length { get; set; }

    /// <summary>The size of the entry inside the package.</summary>
    public long CompressedLength { get; set; }

    /// <summary>Why the entry is not read; empty when it can be read.</summary>
    public string Refused { get; set; } = string.Empty;

    /// <summary>The entry's file name, without its folders.</summary>
    public string Name => Path.Substring(Path.LastIndexOf('/') + 1);
}

/// <summary>
/// Reads a zip package (a support package, an MDM diagnostics package or any zip the user opens)
/// without unpacking it to disk: entries are listed with limits on their number, size and
/// compression ratio; names that climb out of the package, are rooted, name a stream, clash with
/// another entry or are links are refused; and every read is counted against the bytes actually
/// unpacked, not the sizes the package declares. A package inside a package shares its parent's
/// budget, so the two together stay within one set of limits. It runs in the user's own process
/// on a file the user chose; the service never takes a path.
/// </summary>
public sealed class SafeZipReader : IDisposable
{
    /// <summary>The most entries listed, across a package and the package inside it.</summary>
    public const int MaxEntries = 500;

    /// <summary>A package that declares more entries than this is not opened at all.</summary>
    public const int MaxDeclaredEntries = 4 * MaxEntries;

    /// <summary>The most bytes read from one entry.</summary>
    public const long MaxEntryBytes = 100L * 1024 * 1024;

    /// <summary>The most bytes of one saved event log: these are streamed to a file, not held in memory.</summary>
    public const long MaxEventLogBytes = 200L * 1024 * 1024;

    /// <summary>The most bytes read from all entries together, across a package and the package inside it.</summary>
    public const long MaxTotalBytes = 400L * 1024 * 1024;

    /// <summary>The highest unpacked to packed ratio accepted for an entry above <see cref="RatioFloor"/>.</summary>
    public const long MaxRatio = 100;

    /// <summary>Entries up to this size are not checked for their ratio: small, repetitive logs pack well.</summary>
    public const long RatioFloor = 10L * 1024 * 1024;

    private sealed class Budget
    {
        public long Read;
        public int Entries;
    }

    private readonly ZipArchive _zip;
    private readonly Stream _stream;
    private readonly Budget _budget;
    private readonly List<SafeZipEntry> _entries = new();
    private readonly Dictionary<string, ZipArchiveEntry> _byPath = new(StringComparer.OrdinalIgnoreCase);

    private SafeZipReader(Stream stream, Budget budget)
    {
        _stream = stream;
        _budget = budget;
        var declared = DeclaredEntries(stream);
        if (declared < 0) { throw new InvalidDataException("The file is not a zip package, or declares more than " + MaxDeclaredEntries.ToString(CultureInfo.InvariantCulture) + " entries."); }
        _zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _zip.Entries)
        {
            if (_budget.Entries >= MaxEntries)
            {
                Truncated = true;
                break;
            }
            var listed = new SafeZipEntry
            {
                Path = entry.FullName.Replace('\\', '/'),
                Length = entry.Length,
                CompressedLength = entry.CompressedLength,
                Refused = Refusal(entry),
            };
            if (listed.Path.EndsWith("/", StringComparison.Ordinal)) { continue; }
            _budget.Entries++;
            if (listed.Refused.Length == 0 && !seen.Add(Normalized(listed.Path))) { listed.Refused = "Another entry in the package has the same name."; }
            _entries.Add(listed);
            if (listed.Refused.Length == 0) { _byPath[listed.Path] = entry; }
        }
    }

    /// <summary>The entries in package order, folders left out.</summary>
    public IReadOnlyList<SafeZipEntry> Entries => _entries;

    /// <summary>True when the package has more entries than are listed.</summary>
    public bool Truncated { get; private set; }

    /// <summary>The bytes read so far from all entries (with the package around it, or inside it).</summary>
    public long BytesRead => _budget.Read;

    /// <summary>Opens a package file for reading, sharing it with writers that only read.</summary>
    public static SafeZipReader Open(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            return new SafeZipReader(stream, new Budget());
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>Opens a package held in memory, such as a package inside another package.</summary>
    public static SafeZipReader Open(byte[] bytes) => new(new MemoryStream(bytes ?? Array.Empty<byte>(), writable: false), new Budget());

    /// <summary>Opens the package inside this one (already read, so within this package's limits), sharing this package's budget.</summary>
    public SafeZipReader OpenInner(byte[] bytes) => new(new MemoryStream(bytes ?? Array.Empty<byte>(), writable: false), _budget);

    /// <summary>The first entry with this path (case ignored), or with this file name when no folder is given.</summary>
    public SafeZipEntry Find(string pathOrName)
    {
        if (string.IsNullOrEmpty(pathOrName)) { return null; }
        var wanted = pathOrName.Replace('\\', '/');
        // The entry that was accepted comes first: a refused copy of the same name is never read in its place.
        var byPath = _entries.Where(e => string.Equals(e.Path, wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        var byName = wanted.IndexOf('/') < 0 ? _entries.Where(e => string.Equals(e.Name, wanted, StringComparison.OrdinalIgnoreCase)).ToList() : new List<SafeZipEntry>();
        return byPath.FirstOrDefault(e => e.Refused.Length == 0) ?? byPath.FirstOrDefault()
            ?? byName.FirstOrDefault(e => e.Refused.Length == 0) ?? byName.FirstOrDefault();
    }

    /// <summary>
    /// The first bytes of an entry, up to <paramref name="maxBytes"/> (and never more than one entry's
    /// limit). Null when the entry is refused, cannot be unpacked (an encrypted or damaged entry) or
    /// the package's budget is spent.
    /// </summary>
    public byte[] ReadBytes(SafeZipEntry entry, long maxBytes = MaxEntryBytes)
    {
        using var output = new MemoryStream();
        return Copy(entry, Math.Min(maxBytes, MaxEntryBytes), output) < 0 ? null : output.ToArray();
    }

    /// <summary>
    /// Writes one event log entry to a new file in <paramref name="folder"/>, because the event log
    /// reader needs a path. The bytes are streamed, never held whole. Null when the entry is
    /// refused, larger than <paramref name="maxBytes"/> (at most <see cref="MaxEventLogBytes"/>) or
    /// does not start with an event log's signature; nothing is left behind then.
    /// </summary>
    public string ExtractEventLog(SafeZipEntry entry, TempFolder folder, long maxBytes)
    {
        if (folder == null) { throw new ArgumentNullException(nameof(folder)); }
        var limit = Math.Min(maxBytes, MaxEventLogBytes);
        if (entry == null || entry.Refused.Length > 0 || entry.Length > limit) { return null; }
        var head = ReadBytes(entry, 8);
        if (!EvtxFileReader.HasSignature(head)) { return null; }
        return folder.WriteEventLog(stream =>
        {
            var copied = Copy(entry, limit + 1, stream);
            // A copy cut short (the package's budget ran out) is no event log: only the whole entry is read.
            return copied >= 0 && copied <= limit && copied == entry.Length;
        });
    }

    public void Dispose()
    {
        _zip.Dispose();
        _stream.Dispose();
    }

    // Copies at most limit bytes of the entry; the number copied, or -1 when it cannot be read.
    private long Copy(SafeZipEntry entry, long limit, Stream output)
    {
        if (entry == null || entry.Refused.Length > 0 || !_byPath.TryGetValue(entry.Path, out var source)) { return -1; }
        limit = Math.Min(limit, MaxTotalBytes - _budget.Read);
        if (limit <= 0) { return -1; }
        long total = 0;
        try
        {
            using var input = source.Open();
            var buffer = new byte[81920];
            while (total < limit)
            {
                var read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, limit - total));
                if (read <= 0) { break; }
                output.Write(buffer, 0, read);
                total += read;
            }
        }
        catch (InvalidDataException)
        {
            total = -1;
        }
        catch (NotSupportedException)
        {
            total = -1;
        }
        finally
        {
            _budget.Read += Math.Max(0, total);
        }
        return total;
    }

    /// <summary>
    /// The number of entries the package's end record declares, read before the zip reader lists
    /// them all; -1 when there is no end record or it declares more than <see cref="MaxDeclaredEntries"/>
    /// (a 64-bit package, which declares 0xFFFF here, is one of those).
    /// </summary>
    private static int DeclaredEntries(Stream stream)
    {
        if (!stream.CanSeek || stream.Length < 22) { return -1; }
        var tail = (int)Math.Min(stream.Length, 22 + 65535);
        var bytes = new byte[tail];
        stream.Seek(-tail, SeekOrigin.End);
        var got = 0;
        while (got < tail)
        {
            var read = stream.Read(bytes, got, tail - got);
            if (read <= 0) { break; }
            got += read;
        }
        stream.Seek(0, SeekOrigin.Begin);
        for (var i = got - 22; i >= 0; i--)
        {
            if (bytes[i] != 0x50 || bytes[i + 1] != 0x4B || bytes[i + 2] != 0x05 || bytes[i + 3] != 0x06) { continue; }
            var count = bytes[i + 10] | bytes[i + 11] << 8;
            return count > MaxDeclaredEntries ? -1 : count;
        }
        return -1;
    }

    // The name as Windows would treat it: forward slashes, no trailing dots or spaces per part.
    private static string Normalized(string path) => string.Join("/", path.Split('/').Select(p => p.TrimEnd('.', ' ')));

    internal static string Refusal(ZipArchiveEntry entry)
    {
        var name = entry.FullName ?? string.Empty;
        var path = name.Replace('\\', '/');
        if (path.Length == 0) { return "The entry has no name."; }
        if (path.StartsWith("/", StringComparison.Ordinal) || (path.Length > 1 && path[1] == ':')) { return "The entry's path is rooted."; }
        var parts = path.TrimEnd('/').Split('/');
        if (parts.Any(part => part == ".." || part == "." || part.Length > 0 && part.TrimEnd('.', ' ').Length == 0)) { return "The entry's path leaves the package."; }
        if (path.IndexOf(':') >= 0 || path.Any(c => c < 0x20)) { return "The entry's name has characters a file name cannot have."; }
        // The upper 16 bits hold a Unix mode (0xA000 is a link); the lower ones Windows attributes (0x400 is a reparse point).
        var attributes = entry.ExternalAttributes;
        if (((attributes >> 16) & 0xF000) == 0xA000 || (attributes & 0x400) != 0) { return "The entry is a link."; }
        var limit = path.EndsWith(".evtx", StringComparison.OrdinalIgnoreCase) ? MaxEventLogBytes : MaxEntryBytes;
        if (entry.Length > limit)
        {
            return "The entry is larger than " + (limit / (1024 * 1024)).ToString(CultureInfo.InvariantCulture) + " MB.";
        }
        if (entry.Length > RatioFloor && (entry.CompressedLength == 0 || entry.Length / Math.Max(1, entry.CompressedLength) > MaxRatio))
        {
            return "The entry unpacks to more than " + MaxRatio.ToString(CultureInfo.InvariantCulture) + " times its packed size.";
        }
        return string.Empty;
    }
}

/// <summary>
/// A new folder of its own under the user's temp folder, for event logs the event log reader
/// needs on disk: a random name, on Windows an access list that lets only the current user in,
/// files with numbered names that never come from a package. Disposing deletes the files it wrote
/// and then the folder, nothing else. When the app stops while a package is read, the folder can
/// stay behind in the temp folder; it holds only copies of that package's event logs.
/// </summary>
public sealed class TempFolder : IDisposable
{
    private readonly List<string> _files = new();

    private TempFolder(string path)
    {
        Path = path;
    }

    /// <summary>The folder's full path.</summary>
    public string Path { get; }

    /// <summary>
    /// Writes a new numbered .evtx file in the folder with <paramref name="write"/> and returns its
    /// path; null, with the file deleted, when <paramref name="write"/> returns false.
    /// </summary>
    public string WriteEventLog(Func<Stream, bool> write)
    {
        if (write == null) { throw new ArgumentNullException(nameof(write)); }
        var file = System.IO.Path.Combine(Path, "entry" + (_files.Count + 1).ToString(CultureInfo.InvariantCulture) + ".evtx");
        _files.Add(file);
        bool ok;
        using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            ok = write(stream);
        }
        if (ok) { return file; }
        Delete(file);
        return null;
    }

    /// <summary>Writes an event log's bytes to a new numbered .evtx file and returns its path.</summary>
    public string WriteEventLog(byte[] bytes)
    {
        if (bytes == null) { throw new ArgumentNullException(nameof(bytes)); }
        return WriteEventLog(stream =>
        {
            stream.Write(bytes, 0, bytes.Length);
            return true;
        });
    }

    /// <summary>Deletes one file this folder wrote, as soon as it has been read.</summary>
    public void Delete(string file)
    {
        if (file == null || !_files.Contains(file, StringComparer.OrdinalIgnoreCase)) { return; }
        try { File.Delete(file); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Creates a new folder with a random name under <paramref name="root"/> (the user's temp folder by default).</summary>
    public static TempFolder Create(string root = null)
    {
        var parent = string.IsNullOrEmpty(root) ? System.IO.Path.GetTempPath() : root;
        var path = System.IO.Path.Combine(parent, "EndpointToolbelt-" + Guid.NewGuid().ToString("N"));
        if (Directory.Exists(path) || File.Exists(path)) { throw new IOException("The temporary folder already exists."); }
        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
            var security = new System.Security.AccessControl.DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(me.User,
                System.Security.AccessControl.FileSystemRights.FullControl,
                System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
            Directory.CreateDirectory(path, security);
        }
        else
        {
            Directory.CreateDirectory(path);
        }
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) { throw new IOException("The temporary folder is a link."); }
        return new TempFolder(path);
    }

    public void Dispose()
    {
        foreach (var file in _files) { Delete(file); }
        try
        {
            if (Directory.Exists(Path) && !Directory.EnumerateFileSystemEntries(Path).Any()) { Directory.Delete(Path); }
        }
        catch (IOException)
        {
            // A file still open elsewhere: the folder stays in the temp folder.
        }
        catch (UnauthorizedAccessException)
        {
            // Same as above.
        }
    }
}
