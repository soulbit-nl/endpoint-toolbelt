using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using EndpointToolbelt.Platform;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace EndpointToolbelt.Engine.Ime;

/// <summary>A registry value as a detection rule check sees it: its type in words (REG_SZ, REG_DWORD, ...) and its data.</summary>
public sealed class DetectionValue
{
    public string Kind { get; set; } = "";
    public object Data { get; set; }
}

/// <summary>What a file system path is, read without following a link.</summary>
public enum DetectionPathKind
{
    /// <summary>The path does not exist (also when a part on the way to it is a file, not a folder).</summary>
    Missing,
    File,
    Folder,

    /// <summary>The path, or a folder on the way to it, is a link (a junction, a symbolic link or a mount point): not followed.</summary>
    Link,

    /// <summary>The path could not be read (no right, not a local drive, another error).</summary>
    Unreadable,
}

/// <summary>One entry of a folder listing: its name, whether it is a folder and whether it is a link.</summary>
public sealed class DetectionFolderEntry
{
    public string Name { get; set; } = "";
    public bool IsFolder { get; set; }
    public bool IsLink { get; set; }
}

/// <summary>What Windows Installer says about a product code: its state and, when installed, its version.</summary>
public sealed class DetectionMsiProduct
{
    /// <summary>Windows Installer's INSTALLSTATE: 5 installed, 1 advertised, 2 absent, -1 unknown, -2 the code is not valid.</summary>
    public int State { get; set; } = -1;
    public string Version { get; set; } = "";
}

/// <summary>
/// The read-only reads a detection rule check makes: HKLM in either registry view, the file
/// system without following a link, a file's version resource and Windows Installer's product
/// state. Tests replace it, so they never depend on this machine.
/// </summary>
public interface IDetectionProbe
{
    bool Is64BitWindows { get; }

    /// <summary>A key below HKLM ("" is HKLM itself), in the 32-bit view when <paramref name="view32"/>; null when it cannot be read (no right).</summary>
    bool? KeyExists(bool view32, string path);

    /// <summary>The subkey names of a key below HKLM; null when it is missing or cannot be read.</summary>
    IReadOnlyList<string> SubKeyNames(bool view32, string path);

    /// <summary>The value names of a key below HKLM ("" for the default value when it is set); null when it is missing or cannot be read.</summary>
    IReadOnlyList<string> ValueNames(bool view32, string path);

    /// <summary>A value of a key below HKLM, environment variables not expanded; null when it is missing.</summary>
    DetectionValue Value(bool view32, string path, string name);

    /// <summary>What a full local path is, reached from its drive's root without following a link.</summary>
    DetectionPathKind PathKind(string path);

    /// <summary>The entries of a folder, reached without following a link; null when it cannot be listed.</summary>
    IReadOnlyList<DetectionFolderEntry> List(string folder);

    /// <summary>The file version from a file's version resource, read through a handle reached without a link; null when there is none.</summary>
    Version FileVersion(string path);

    /// <summary>What Windows Installer says about a product code, read-only.</summary>
    DetectionMsiProduct MsiProduct(string productCode);
}

/// <summary>
/// The detection rule reads on this device. The registry is read with read-only keys; folders are
/// opened relative to their parent's handle and never through a link (<see cref="DiskWalk"/>), and a
/// file's version resource is read from a handle opened the same way, never by its name again;
/// Windows Installer is asked through msi.dll's query functions, which change nothing.
/// </summary>
public sealed class MachineDetectionProbe : IDetectionProbe
{
    private const int InstallStateInvalidArg = -2;

    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiQueryProductStateW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int MsiQueryProductState(string product);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiGetProductInfoW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int MsiGetProductInfo(string product, string property, char[] value, ref int length);

    private static readonly char[] PathSeparators = { '\\', '/' };

    public bool Is64BitWindows => Environment.Is64BitOperatingSystem;

    private static RegistryKey Open(bool view32, string path)
    {
        var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view32 ? RegistryView.Registry32 : RegistryView.Registry64);
        if (string.IsNullOrEmpty(path)) { return hklm; }
        using (hklm) { return hklm.OpenSubKey(path, writable: false); }
    }

    private static T Read<T>(bool view32, string path, Func<RegistryKey, T> read) where T : class
    {
        try
        {
            using var key = Open(view32, path ?? "");
            return key == null ? null : read(key);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException or ObjectDisposedException)
        {
            return null;
        }
    }

    public bool? KeyExists(bool view32, string path)
    {
        try
        {
            using var key = Open(view32, path ?? "");
            return key != null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException or ObjectDisposedException)
        {
            return null;
        }
    }

    public IReadOnlyList<string> SubKeyNames(bool view32, string path) => Read(view32, path, k => k.GetSubKeyNames());

    public IReadOnlyList<string> ValueNames(bool view32, string path) => Read(view32, path, k => k.GetValueNames());

    public DetectionValue Value(bool view32, string path, string name) => Read(view32, path, k =>
    {
        if (!k.GetValueNames().Contains(name ?? "", StringComparer.OrdinalIgnoreCase)) { return null; }
        var kind = k.GetValueKind(name ?? "");
        return new DetectionValue { Kind = KindName(kind), Data = k.GetValue(name ?? "", null, RegistryValueOptions.DoNotExpandEnvironmentNames) };
    });

    internal static string KindName(RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.String => "REG_SZ",
        RegistryValueKind.ExpandString => "REG_EXPAND_SZ",
        RegistryValueKind.DWord => "REG_DWORD",
        RegistryValueKind.QWord => "REG_QWORD",
        RegistryValueKind.MultiString => "REG_MULTI_SZ",
        RegistryValueKind.Binary => "REG_BINARY",
        _ => "REG_NONE",
    };

    /// <summary>A local path's root ("C:\") and its parts; false for a share, a device path or a relative path.</summary>
    internal static bool Split(string path, out string root, out List<string> parts)
    {
        root = "";
        parts = new List<string>();
        var text = (path ?? "").Trim();
        if (text.Length < 3 || !char.IsLetter(text[0]) || text[1] != ':' || text[2] != '\\') { return false; }
        root = text.Substring(0, 3);
        foreach (var part in text.Substring(3).Split(PathSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "." || part == ".." || part.IndexOf(':') >= 0) { return false; }
            parts.Add(part);
        }
        return true;
    }

    /// <summary>
    /// The folder of <paramref name="root"/> and <paramref name="parts"/>, opened part by part relative
    /// to its parent, never through a link. A part that is a file, not a folder, gives
    /// <see cref="DetectionPathKind.Missing"/> in <paramref name="kind"/>; a link gives Link.
    /// </summary>
    private static SafeFileHandle OpenFolder(string root, IEnumerable<string> parts, out DetectionPathKind kind)
    {
        kind = DetectionPathKind.Folder;
        var current = DiskWalk.OpenRoot(root, false, out var refusal);
        if (current == null) { kind = Refused(refusal); return null; }
        foreach (var part in parts)
        {
            var next = DiskWalk.OpenChild(current, part, false, out refusal);
            if (next == null)
            {
                // Refused as a link or as no folder: the parent's listing says which.
                kind = refusal == DiskWalkRefusal.Link ? KindIn(current, part) : Refused(refusal);
                current.Dispose();
                return null;
            }
            current.Dispose();
            current = next;
            if (!DiskWalk.IsPlainFolder(current))
            {
                current.Dispose();
                kind = DetectionPathKind.Link;
                return null;
            }
        }
        return current;
    }

    /// <summary>What an entry of an open folder is: a link, a file in the way (no such folder), or unreadable.</summary>
    private static DetectionPathKind KindIn(SafeFileHandle folder, string name)
    {
        var entry = DiskWalk.List(folder, out _).FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
        if (entry == null) { return DetectionPathKind.Missing; }
        return entry.IsLink ? DetectionPathKind.Link : entry.IsFolder ? DetectionPathKind.Unreadable : DetectionPathKind.Missing;
    }

    public DetectionPathKind PathKind(string path)
    {
        try
        {
            if (!Split(path, out var root, out var parts)) { return DetectionPathKind.Unreadable; }
            if (parts.Count == 0) { return DetectionPathKind.Folder; }
            using var parent = OpenFolder(root, parts.Take(parts.Count - 1), out var kind);
            if (parent == null) { return kind; }
            var entries = DiskWalk.List(parent, out var listed);
            var entry = entries.FirstOrDefault(e => string.Equals(e.Name, parts[parts.Count - 1], StringComparison.OrdinalIgnoreCase));
            if (entry == null) { return listed == DiskWalkRefusal.None ? DetectionPathKind.Missing : DetectionPathKind.Unreadable; }
            return entry.IsLink ? DetectionPathKind.Link : entry.IsFolder ? DetectionPathKind.Folder : DetectionPathKind.File;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            return DetectionPathKind.Unreadable;
        }
    }

    private static DetectionPathKind Refused(DiskWalkRefusal refusal) => refusal switch
    {
        DiskWalkRefusal.NotFound => DetectionPathKind.Missing,
        DiskWalkRefusal.Link => DetectionPathKind.Link,
        _ => DetectionPathKind.Unreadable,
    };

    public IReadOnlyList<DetectionFolderEntry> List(string folder)
    {
        try
        {
            if (!Split(folder, out var root, out var parts)) { return null; }
            using var handle = OpenFolder(root, parts, out _);
            if (handle == null) { return null; }
            return DiskWalk.List(handle, out _).Select(e => new DetectionFolderEntry { Name = e.Name, IsFolder = e.IsFolder, IsLink = e.IsLink }).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    public Version FileVersion(string path)
    {
        try
        {
            if (!Split(path, out var root, out var parts) || parts.Count == 0) { return null; }
            using var parent = OpenFolder(root, parts.Take(parts.Count - 1), out _);
            if (parent == null) { return null; }
            // The file itself relative to its folder's handle, not reparsed, a reparse point refused:
            // the version resource is read from this handle, never by the file's name again.
            using var file = DiskWalk.OpenChildFile(parent, parts[parts.Count - 1], out _);
            if (file == null) { return null; }
            using var stream = new FileStream(file, FileAccess.Read, 4096);
            return PeVersion.Read(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    public DetectionMsiProduct MsiProduct(string productCode)
    {
        if (!Guid.TryParse(productCode ?? "", out var code)) { return new DetectionMsiProduct { State = InstallStateInvalidArg }; }
        var product = code.ToString("B").ToUpperInvariant();
        try
        {
            var result = new DetectionMsiProduct { State = MsiQueryProductState(product) };
            if (result.State != 5) { return result; }
            var buffer = new char[64];
            var length = buffer.Length;
            if (MsiGetProductInfo(product, "VersionString", buffer, ref length) == 0 && length >= 0 && length < buffer.Length) { result.Version = new string(buffer, 0, length); }
            return result;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return new DetectionMsiProduct();
        }
    }
}

/// <summary>
/// The file version of a Windows executable's version resource (VS_FIXEDFILEINFO), read from an
/// open stream: the PE headers, the resource section, the first RT_VERSION resource. Bounded: it
/// reads a few headers and at most the resource's first bytes, and gives null for anything that is
/// not a well-formed PE file with a version resource.
/// </summary>
internal static class PeVersion
{
    private const int ResourceVersion = 16;
    private const uint FixedSignature = 0xFEEF04BD;
    private const int MaxSections = 96;
    private const int MaxEntries = 4096;

    public static Version Read(Stream stream)
    {
        if (stream == null || !stream.CanSeek || stream.Length < 64) { return null; }
        var dos = Bytes(stream, 0, 64);
        if (dos == null || dos[0] != (byte)'M' || dos[1] != (byte)'Z') { return null; }
        var pe = BitConverter.ToInt32(dos, 0x3C);
        var coff = Bytes(stream, pe, 24);
        if (coff == null || BitConverter.ToUInt32(coff, 0) != 0x00004550) { return null; }
        var sections = BitConverter.ToUInt16(coff, 6);
        var optionalSize = BitConverter.ToUInt16(coff, 20);
        if (sections == 0 || sections > MaxSections || optionalSize < 2) { return null; }
        var optional = Bytes(stream, pe + 24, optionalSize);
        if (optional == null) { return null; }
        var magic = BitConverter.ToUInt16(optional, 0);
        var directory = magic switch { 0x10B => 96, 0x20B => 112, _ => -1 } + 2 * 8;
        if (directory < 16 || directory + 8 > optional.Length) { return null; }
        var resourceRva = BitConverter.ToUInt32(optional, directory);
        if (resourceRva == 0) { return null; }
        var table = Bytes(stream, pe + 24 + optionalSize, sections * 40);
        if (table == null) { return null; }
        var map = Enumerable.Range(0, sections).Select(i => (
            Rva: BitConverter.ToUInt32(table, i * 40 + 12),
            Size: Math.Max(BitConverter.ToUInt32(table, i * 40 + 8), BitConverter.ToUInt32(table, i * 40 + 16)),
            Raw: BitConverter.ToUInt32(table, i * 40 + 20))).ToList();
        long Offset(uint rva)
        {
            foreach (var (start, size, raw) in map)
            {
                if (rva >= start && rva < (long)start + size) { return raw + (long)(rva - start); }
            }
            return -1;
        }
        var root = Offset(resourceRva);
        if (root < 0) { return null; }
        // Three levels: type (RT_VERSION), name (the first), language (the first); then the data entry.
        var entry = Entry(stream, root, root, ResourceVersion);
        if (entry < 0 || (entry & 0x80000000) == 0) { return null; }
        entry = Entry(stream, root, root + (entry & 0x7FFFFFFF), null);
        if (entry < 0 || (entry & 0x80000000) == 0) { return null; }
        entry = Entry(stream, root, root + (entry & 0x7FFFFFFF), null);
        if (entry < 0 || (entry & 0x80000000) != 0) { return null; }
        var data = Bytes(stream, root + entry, 16);
        if (data == null) { return null; }
        var at = Offset(BitConverter.ToUInt32(data, 0));
        var length = (int)Math.Min(BitConverter.ToUInt32(data, 4), 256u);
        var info = at < 0 || length < 52 ? null : Bytes(stream, at, length);
        if (info == null) { return null; }
        // VS_VERSIONINFO: its key "VS_VERSION_INFO", then VS_FIXEDFILEINFO on a 4-byte boundary.
        for (var i = 4; i + 16 <= info.Length; i += 4)
        {
            if (BitConverter.ToUInt32(info, i) != FixedSignature) { continue; }
            var high = BitConverter.ToUInt32(info, i + 8);
            var low = BitConverter.ToUInt32(info, i + 12);
            return new Version((int)(high >> 16), (int)(high & 0xFFFF), (int)(low >> 16), (int)(low & 0xFFFF));
        }
        return null;
    }

    /// <summary>The OffsetToData of the entry with <paramref name="id"/> (or the first entry) of the directory at <paramref name="at"/>; -1 when none.</summary>
    private static long Entry(Stream stream, long root, long at, int? id)
    {
        var head = Bytes(stream, at, 16);
        if (head == null) { return -1; }
        var count = BitConverter.ToUInt16(head, 12) + BitConverter.ToUInt16(head, 14);
        if (count == 0 || count > MaxEntries) { return -1; }
        var entries = Bytes(stream, at + 16, count * 8);
        if (entries == null) { return -1; }
        for (var i = 0; i < count; i++)
        {
            var name = BitConverter.ToUInt32(entries, i * 8);
            if (id is int wanted && ((name & 0x80000000) != 0 || name != wanted)) { continue; }
            var offset = BitConverter.ToUInt32(entries, i * 8 + 4);
            return root >= 0 ? offset : -1;
        }
        return -1;
    }

    private static byte[] Bytes(Stream stream, long at, int count)
    {
        if (at < 0 || count <= 0 || at + count > stream.Length) { return null; }
        stream.Position = at;
        var buffer = new byte[count];
        var read = 0;
        while (read < count)
        {
            var n = stream.Read(buffer, read, count - read);
            if (n <= 0) { return null; }
            read += n;
        }
        return buffer;
    }
}
