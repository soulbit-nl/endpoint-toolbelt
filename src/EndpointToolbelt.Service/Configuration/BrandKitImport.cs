using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace EndpointToolbelt.Service.Configuration;

/// <summary>
/// The installation's brand kit, written by the MSI (as SYSTEM) from what a rollout passes: a kit folder
/// (BRANDKIT, a brand.json with its PNGs by plain names), a logo (BRANDLOGO) and a mascot (BRANDMASCOT, the
/// idle image with the other moods beside it as name-mood.png, BRANDMASCOTMODE, BRANDMASCOTNAME). Every image
/// is copied under its content-addressed name; brand.json is replaced last through a new file, and only then
/// are images no brand.json names removed, so a reader sees the old kit or the new one, never a mix. A folder
/// that is missing is created with the branding access list; one that exists with another owner, an access
/// list that lets others change it, or a link is never written to.
/// </summary>
public static class BrandKitImport
{
    /// <summary>The access list of the Branding folders: SYSTEM and Administrators full control, Users read, not inherited.</summary>
    public const string FolderSddl = "D:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)";

    private static readonly Regex PlainName = new(@"^[A-Za-z0-9][A-Za-z0-9 ._-]{0,99}\.png\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private static readonly Regex Sha = new(@"^[0-9a-f]{64}\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex OwnImage = new(@"^(logo|mascot)-[0-9a-f]{64}\.png\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>What the rollout passed; empty strings for what it did not.</summary>
    public sealed class Sources
    {
        public string KitFolder { get; set; } = "";
        public string LogoPath { get; set; } = "";
        public string MascotPath { get; set; } = "";
        public string MascotMode { get; set; } = "";
        public string MascotName { get; set; } = "";

        public bool Any => new[] { KitFolder, LogoPath, MascotPath, MascotMode, MascotName }.Any(v => v.Length > 0);
    }

    /// <summary>
    /// Replaces the Install kit under <paramref name="brandingFolder"/> with the rollout's branding; with no
    /// kit, logo or mascot passed, the Install kit is removed (the rollout's other values replace the rest).
    /// Null when done, otherwise why nothing was changed.
    /// </summary>
    public static string Run(Sources sources, string brandingFolder, IBrandFiles check, Action<string> createFolder = null)
    {
        var install = Path.Combine(brandingFolder, "Install");
        createFolder ??= CreateProtectedFolder;
        var problem = Ensure(Path.GetDirectoryName(brandingFolder), check, createFolder) ?? Ensure(brandingFolder, check, createFolder) ?? Ensure(install, check, createFolder);
        if (problem != null) { return problem; }
        if (!sources.Any) { RemoveKitFiles(install, keep: new HashSet<string>(StringComparer.OrdinalIgnoreCase)); return null; }

        var images = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var root = new XElement("root", new XAttribute("type", "object"));
        if (sources.KitFolder.Length > 0)
        {
            var folder = Path.GetFullPath(sources.KitFolder);
            var json = ReadSource(Path.Combine(folder, "brand.json"), BrandingLoader.MaxKitJsonBytes, out problem);
            if (json == null) { return "the kit's brand.json " + problem; }
            root = BrandingLoader.ParseRoot(json, out problem);
            if (root == null) { return "the kit's brand.json " + problem; }
            var schema = BrandingLoader.Member(root, "schema");
            if (schema == null || BrandingLoader.Kind(schema) != "number" || schema.Value != "1") { return "the kit's brand.json is not schema 1"; }
            if (BrandingLoader.Member(root, "logo") is XElement logo && (problem = Import(logo, folder, "logo", images)) != null) { return "the kit's logo " + problem; }
            if (BrandingLoader.Member(BrandingLoader.Member(root, "mascot"), "images") is XElement moods)
            {
                // Import replaces each element, so the list is taken before the first one changes.
                foreach (var mood in moods.Elements().ToList())
                {
                    if ((problem = Import(mood, folder, "mascot", images)) != null) { return "the kit's " + BrandingLoader.KeyOf(mood) + " mascot image " + problem; }
                }
            }
        }
        Set(root, "schema", Number("1"));
        if (sources.LogoPath.Length > 0)
        {
            var name = Copy(sources.LogoPath, "logo", images, out problem);
            if (name == null) { return "BRANDLOGO " + problem; }
            Set(root, "logo", Reference(name));
        }
        if (sources.MascotPath.Length > 0 || sources.MascotMode.Length > 0 || sources.MascotName.Length > 0)
        {
            problem = Mascot(root, sources, images);
            if (problem != null) { return problem; }
        }

        // The kit as written is checked with the service's own rules before anything changes: it carries
        // longer names and hashes than its source, and a kit the service would refuse never replaces a working one.
        var text = Encoding.UTF8.GetBytes(JsonText(root));
        var refused = BrandingLoader.WholeKitProblem(text);
        if (refused != null) { return "the written brand.json " + refused; }

        // The new images first, then brand.json through a new file, then the images it no longer names.
        foreach (var image in images)
        {
            var target = Path.Combine(install, image.Key);
            if (!File.Exists(target)) { WriteNew(target, image.Value); }
        }
        var temp = Path.Combine(install, "brand.json." + Guid.NewGuid().ToString("N") + ".new");
        WriteNew(temp, text);
        var final = Path.Combine(install, "brand.json");
        if (File.Exists(final)) { File.Replace(temp, final, null); } else { File.Move(temp, final); }
        RemoveKitFiles(install, keep: new HashSet<string>(images.Keys, StringComparer.OrdinalIgnoreCase) { "brand.json" });
        return null;
    }

    /// <summary>Removes the Install kit at uninstall: brand.json first, then its images and the folder. Never follows a link.</summary>
    public static string RemoveInstallKit(string brandingFolder, IBrandFiles check)
    {
        var install = Path.Combine(brandingFolder, "Install");
        foreach (var level in new[] { Path.GetDirectoryName(brandingFolder), brandingFolder, install })
        {
            var problem = check.CheckFolder(level);
            if (problem == "missing") { return null; }
            if (problem != null) { return level + " was not touched (" + problem + ")"; }
        }
        RemoveKitFiles(install, keep: new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        try { Directory.Delete(install, recursive: false); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return null;
    }

    private static void CreateProtectedFolder(string folder)
    {
        var security = new DirectorySecurity();
        security.SetSecurityDescriptorSddlForm(FolderSddl, AccessControlSections.Access);
        Directory.CreateDirectory(folder, security);
    }

    private static string Ensure(string folder, IBrandFiles check, Action<string> createFolder)
    {
        var problem = check.CheckFolder(folder);
        if (problem == "missing")
        {
            createFolder(folder);
            // Checked again: someone may have made it between the check and the create.
            problem = check.CheckFolder(folder);
        }
        return problem == null ? null : folder + " is not written to (" + problem + ")";
    }

    /// <summary>brand.json removed first, so no reader takes a kit whose images are going; then every image of the kit and left-over new files.</summary>
    private static void RemoveKitFiles(string install, HashSet<string> keep)
    {
        if (!Directory.Exists(install)) { return; }
        if (!keep.Contains("brand.json")) { TryDelete(Path.Combine(install, "brand.json")); }
        foreach (var file in new DirectoryInfo(install).EnumerateFiles())
        {
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || keep.Contains(file.Name)) { continue; }
            if (OwnImage.IsMatch(file.Name) || file.Name.StartsWith("brand.json.", StringComparison.OrdinalIgnoreCase)) { TryDelete(file.FullName); }
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) { File.Delete(path); } } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static void WriteNew(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush(true);
    }

    /// <summary>An image of the given kit by its plain name (its sha256 checked when the kit gives one), replaced in the tree by its content-addressed reference.</summary>
    private static string Import(XElement reference, string folder, string kind, Dictionary<string, byte[]> images)
    {
        var file = BrandingLoader.TextOf(BrandingLoader.Member(reference, "file"));
        if (file == null || (!PlainName.IsMatch(file) && !OwnImage.IsMatch(file))) { return "is not a PNG file name in the kit's folder"; }
        var name = Copy(Path.Combine(folder, file), kind, images, out var problem);
        if (name == null) { return problem; }
        var given = BrandingLoader.TextOf(BrandingLoader.Member(reference, "sha256"));
        if (given != null && (!Sha.IsMatch(given) || name != kind + "-" + given + ".png")) { return "does not match its sha256"; }
        reference.ReplaceWith(Reference(name, BrandingLoader.KeyOf(reference)));
        return null;
    }

    /// <summary>Reads a source image, checks it as the reader will, and keeps it under its content-addressed name.</summary>
    private static string Copy(string path, string kind, Dictionary<string, byte[]> images, out string problem)
    {
        var bytes = ReadSource(path, BrandingLoader.MaxImageBytes, out problem);
        if (bytes == null) { return null; }
        problem = BrandingLoader.CheckImage(bytes, kind == "mascot");
        if (problem != null) { return null; }
        var name = kind + "-" + BrandingLoader.Sha256Hex(bytes) + ".png";
        images[name] = bytes;
        return name;
    }

    private static string Mascot(XElement root, Sources sources, Dictionary<string, byte[]> images)
    {
        var mascot = BrandingLoader.Member(root, "mascot") is XElement m && BrandingLoader.Kind(m) == "object" ? m : new XElement("mascot", new XAttribute("type", "object"));
        var mode = sources.MascotMode.Length > 0 ? sources.MascotMode.Trim().ToLowerInvariant() : sources.MascotPath.Length > 0 ? "custom" : BrandingLoader.TextOf(BrandingLoader.Member(mascot, "mode")) ?? "builtin";
        if (mode is not ("builtin" or "custom" or "none")) { return "BRANDMASCOTMODE is not builtin, custom or none"; }
        Set(mascot, "mode", Text(mode));
        if (sources.MascotName.Length > 0) { Set(mascot, "name", Text(sources.MascotName.Trim())); }
        if (sources.MascotPath.Length > 0)
        {
            var moods = new XElement("images", new XAttribute("type", "object"));
            var idle = sources.MascotPath.Trim();
            foreach (var mood in BrandingLoader.Moods)
            {
                var path = mood == "idle" ? idle : idle.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? idle.Substring(0, idle.Length - 4) + "-" + mood + ".png" : null;
                if (path == null) { return "BRANDMASCOT is not a PNG file"; }
                if (mood != "idle" && !File.Exists(path)) { continue; }
                var name = Copy(path, "mascot", images, out var problem);
                if (name == null) { return "BRANDMASCOT's " + mood + " image " + problem; }
                moods.Add(Reference(name, mood));
            }
            Set(mascot, "images", moods);
        }
        Set(root, "mascot", mascot);
        return null;
    }

    /// <summary>A source file the rollout passed: a regular file (no link), at most <paramref name="max"/> bytes, checked before it is read.</summary>
    private static byte[] ReadSource(string path, long max, out string problem)
    {
        problem = null;
        try
        {
            using var stream = EndpointToolbelt.Platform.NativeFile.OpenReadNoFollow(Path.GetFullPath(path));
            if (stream.Length > max) { problem = "is larger than " + max.ToString(CultureInfo.InvariantCulture) + " bytes"; return null; }
            var bytes = new byte[stream.Length];
            var read = 0;
            while (read < bytes.Length)
            {
                var n = stream.Read(bytes, read, bytes.Length - read);
                if (n == 0) { break; }
                read += n;
            }
            if (read != bytes.Length) { problem = "changed while it was read"; return null; }
            return bytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            problem = "could not be read (" + ex.Message.TrimEnd('.') + ")";
            return null;
        }
    }

    // --- brand.json as text --------------------------------------------------------------------

    private static XElement Reference(string name, string key = "logo")
    {
        var sha = name.Substring(name.IndexOf('-') + 1, 64);
        var element = new XElement("r", new XAttribute("type", "object"), new XAttribute("item", key));
        element.Add(Named(Text(name), "file"), Named(Text(sha), "sha256"));
        return element;
    }

    private static XElement Text(string value) => new("v", new XAttribute("type", "string"), value);

    private static XElement Number(string value) => new("v", new XAttribute("type", "number"), value);

    private static XElement Named(XElement value, string key)
    {
        value.SetAttributeValue("item", key);
        return value;
    }

    /// <summary>Sets a member of an object, replacing one of the same key.</summary>
    private static void Set(XElement node, string key, XElement value)
    {
        BrandingLoader.Member(node, key)?.Remove();
        node.Add(Named(value, key));
    }

    /// <summary>The tree as JSON text, as the reader expects it.</summary>
    internal static string JsonText(XElement node)
    {
        var text = new StringBuilder();
        Write(node, text);
        return text.ToString();
    }

    private static void Write(XElement node, StringBuilder text)
    {
        switch (BrandingLoader.Kind(node))
        {
            case "object":
                text.Append('{');
                var first = true;
                foreach (var member in node.Elements())
                {
                    if (!first) { text.Append(','); }
                    first = false;
                    Quote(BrandingLoader.KeyOf(member), text);
                    text.Append(':');
                    Write(member, text);
                }
                text.Append('}');
                break;
            case "array":
                text.Append('[');
                var firstItem = true;
                foreach (var item in node.Elements())
                {
                    if (!firstItem) { text.Append(','); }
                    firstItem = false;
                    Write(item, text);
                }
                text.Append(']');
                break;
            case "number":
            case "boolean":
                text.Append(node.Value);
                break;
            case "null":
                text.Append("null");
                break;
            default:
                Quote(node.Value, text);
                break;
        }
    }

    private static void Quote(string value, StringBuilder text)
    {
        text.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': text.Append("\\\""); break;
                case '\\': text.Append("\\\\"); break;
                default:
                    if (c < ' ' || char.GetUnicodeCategory(c) == UnicodeCategory.Format) { text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture)); }
                    else { text.Append(c); }
                    break;
            }
        }
        text.Append('"');
    }
}
