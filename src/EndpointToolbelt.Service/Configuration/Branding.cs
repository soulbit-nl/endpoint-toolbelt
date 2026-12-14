using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using EndpointToolbelt.Protocol;

namespace EndpointToolbelt.Service.Configuration;

/// <summary>The files of brand kits and of images a registry value names. Abstracted for tests.</summary>
public interface IBrandFiles
{
    /// <summary>The folder that holds the Managed and Install kits (%ProgramData%\EndpointToolbelt\Branding).</summary>
    string BrandingFolder { get; }

    /// <summary>
    /// Null when a folder can be trusted: a real folder, no link in its path, owned by SYSTEM,
    /// Administrators or TrustedInstaller and changeable by nobody else; "missing" when it does not
    /// exist; otherwise the reason it is refused.
    /// </summary>
    string CheckFolder(string path);

    /// <summary>
    /// The bytes of a file only an administrator can have put there (no link, one hard link, owner and
    /// access list as <see cref="CheckFolder"/>), at most <paramref name="maxBytes"/> long; null with
    /// the reason otherwise, "missing" when there is no such file.
    /// </summary>
    byte[] Read(string path, long maxBytes, out string problem);
}

public sealed class MachineBrandFiles : IBrandFiles
{
    public string BrandingFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), ProductInfo.WorkingFolderName, "Branding");

    public string CheckFolder(string path)
    {
        try { return EndpointToolbelt.Platform.FileSystemSafety.ValidateForeignFolder(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            return ex.Message.TrimEnd('.');
        }
    }

    public byte[] Read(string path, long maxBytes, out string problem)
        => EndpointToolbelt.Platform.FileSystemSafety.ReadAdminOnlyFile(path, maxBytes, out problem);
}

/// <summary>
/// The organization's look, resolved per value: the policy key (Intune or Group Policy), then the
/// Managed brand kit (written by a management product), then the installation (the Config key the MSI
/// writes, then the Install kit), then the built-in look. Values that belong together are one value
/// (the two colours, the logo, the mascot, the list of links), so a look is never mixed from two
/// sources. A value that is present but invalid is replaced by the built-in one with a warning; it never
/// falls through to a lower source. A kit that is refused as a whole (its folder can be changed by
/// someone other than an administrator, a link, no valid brand.json) counts as not there.
/// Images are checked here (no link, owner, size, SHA-256, the PNG header) but never decoded.
/// </summary>
public sealed class BrandingLoader
{
    public const string AllowManagedValue = "AllowManagedBranding";
    public const int MaxKitJsonBytes = 16 * 1024;
    public const int MaxImageBytes = 256 * 1024;
    public const int MaxLogoSide = 1024;
    public const int MinMascotSide = 64;
    public const int MaxMascotSide = 512;
    public const int MaxDisplayName = 40;
    public const int MaxMascotName = 24;
    public const int MaxSupportText = 200;
    public const int MaxUrl = 500;
    public const int MaxPhone = 40;
    public const int MaxEmail = 254;
    public const int MaxLinks = 4;
    public const int MaxLinkLabel = 40;
    public const int MaxHomeIntro = 160;
    public const int MaxNotListed = 200;
    private const int KitAttempts = 3;

    /// <summary>The values that are resolved one by one, in the order of <see cref="BrandingInfo.Sources"/>.</summary>
    public static readonly string[] Groups =
    {
        "displayName", "colors", "logo", "mascot", "supportText", "supportUrl", "supportPhone", "supportEmail", "links", "homeIntro", "notListed",
    };

    /// <summary>The moods of a custom mascot; idle is required, a missing other mood shows idle.</summary>
    public static readonly string[] Moods = { "idle", "working", "done", "attention", "error", "scanning" };

    private static readonly TimeSpan RegexLimit = TimeSpan.FromSeconds(1);
    private static readonly Regex ColorPattern = new(@"^#[0-9A-Fa-f]{6}\z", RegexOptions.CultureInvariant, RegexLimit);
    private static readonly Regex PhonePattern = new(@"^[0-9 +\-()]+\z", RegexOptions.CultureInvariant, RegexLimit);
    private static readonly Regex EmailPattern = new(@"^[^@\s<>""(),;:\\\[\]]+@[^@\s<>""(),;:\\\[\]]+\.[^@\s<>""(),;:\\\[\]]+\z", RegexOptions.CultureInvariant, RegexLimit);
    private static readonly Regex KitImageName = new(@"^(logo|mascot)-([0-9a-f]{64})\.png\z", RegexOptions.CultureInvariant, RegexLimit);

    private readonly IBrandFiles _files;
    private readonly object _lock = new();
    private readonly Dictionary<string, Kit> _lastWhole = new(StringComparer.OrdinalIgnoreCase);
    private long _newestManagedIssuedAt;

    public BrandingLoader(IBrandFiles files)
    {
        _files = files;
    }

    /// <summary>The effective look and, per value, its source; warnings for values that were replaced.</summary>
    public BrandingInfo Load(IRegistryReader registry, List<string> warnings)
    {
        lock (_lock)
        {
            var layers = new List<(string Source, Dictionary<string, Value> Values)>
            {
                ("policy", RegistryLayer(registry, ProductInfo.PolicyKey, "policy")),
            };
            var allowManaged = registry.GetValue(ProductInfo.PolicyKey, AllowManagedValue);
            var managedOff = allowManaged is int off && off == 0;
            if (allowManaged != null && allowManaged is not int) { warnings.Add(AllowManagedValue + " (policy) is not a DWORD; ignored."); }
            if (!managedOff && _files != null)
            {
                layers.Add(("managed", KitLayer("Managed", requireIssuedAt: true, warnings)));
            }
            layers.Add(("installation", RegistryLayer(registry, ProductInfo.ConfigKey, "config")));
            if (_files != null) { layers.Add(("installation", KitLayer("Install", requireIssuedAt: false, warnings))); }

            var result = new BrandingInfo { Sources = new List<string>() };
            foreach (var group in Groups)
            {
                var source = "builtin";
                foreach (var layer in layers)
                {
                    if (!layer.Values.TryGetValue(group, out var value)) { continue; }
                    if (value.Error == null)
                    {
                        value.Apply(result);
                        source = layer.Source;
                    }
                    else
                    {
                        warnings.Add($"Branding {group} ({value.Where}) {value.Error}; using the built-in value.");
                    }
                    break;
                }
                result.Sources.Add(group + "=" + source);
            }
            return result;
        }
    }

    // --- One value of one source -------------------------------------------------------------

    /// <summary>A value as one source has it: how it changes the look, or why it is invalid.</summary>
    private sealed class Value
    {
        public string Where { get; set; } = "";
        public string Error { get; set; }
        public Action<BrandingInfo> Apply { get; set; } = _ => { };

        public static Value Bad(string where, string error) => new() { Where = where, Error = error };

        public static Value Good(string where, Action<BrandingInfo> apply) => new() { Where = where, Apply = apply };
    }

    private static string CheckText(string text, int max, bool keepEmpty = false)
    {
        if (text == null) { return "is not text"; }
        if (text.Length == 0 && !keepEmpty) { return "is empty"; }
        if (text.Length > max) { return "is longer than " + max.ToString(CultureInfo.InvariantCulture) + " characters"; }
        foreach (var ch in text)
        {
            // Format characters too: a bidirectional override could make a text read differently from what it is.
            if (char.IsControl(ch) || char.GetUnicodeCategory(ch) == UnicodeCategory.Format) { return "contains control or bidirectional characters"; }
        }
        return null;
    }

    private static string CheckUrl(string url)
    {
        var error = CheckText(url, MaxUrl);
        if (error != null) { return error; }
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host.Length > 0
            ? null : "is not an absolute https URL";
    }

    private static string CheckColor(string color) => color != null && ColorPattern.IsMatch(color) ? null : "is not a colour as #RRGGBB";

    private static string CheckPhone(string phone) => CheckText(phone, MaxPhone) ?? (PhonePattern.IsMatch(phone) ? null : "may hold only digits, spaces and + - ( )");

    private static string CheckEmail(string email) => CheckText(email, MaxEmail) ?? (EmailPattern.IsMatch(email) ? null : "is not one mail address");

    private static Value TextValue(string where, string text, int max, Action<BrandingInfo, string> set)
    {
        var error = CheckText(text, max);
        return error != null ? Value.Bad(where, error) : Value.Good(where, b => set(b, text));
    }

    /// <summary>The checks of an image: a PNG within its sizes, a square transparent one for the mascot.</summary>
    internal static string CheckImage(byte[] bytes, bool mascot)
    {
        var png = BrandPng.Read(bytes);
        if (png == null) { return "is not a PNG file"; }
        if (!mascot)
        {
            return png.Width > MaxLogoSide || png.Height > MaxLogoSide ? "is larger than " + MaxLogoSide.ToString(CultureInfo.InvariantCulture) + " px a side" : null;
        }
        if (png.Width != png.Height) { return "is not square"; }
        if (png.Width < MinMascotSide || png.Width > MaxMascotSide) { return "is not " + MinMascotSide.ToString(CultureInfo.InvariantCulture) + " to " + MaxMascotSide.ToString(CultureInfo.InvariantCulture) + " px a side"; }
        return png.Transparent ? null : "has no transparency";
    }

    internal static string Sha256Hex(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
    }

    // --- The registry (policy key and Config key) ----------------------------------------------

    private Dictionary<string, Value> RegistryLayer(IRegistryReader registry, string key, string where)
    {
        var values = new Dictionary<string, Value>(StringComparer.Ordinal);

        // A value the MSI wrote as an empty string means "not set", as for every other setting.
        object Raw(string name)
        {
            var raw = registry.GetValue(key, name);
            return raw is string s && s.Trim().Length == 0 ? null : raw;
        }

        string Where(string name) => name + " (" + where + ")";

        void Text(string group, string name, int max, Action<BrandingInfo, string> set)
        {
            var raw = Raw(name);
            if (raw == null) { return; }
            values[group] = raw is string s ? TextValue(Where(name), s.Trim(), max, set) : Value.Bad(Where(name), "is not a string");
        }

        Text("displayName", "BrandDisplayName", MaxDisplayName, (b, v) => b.DisplayName = v);
        Text("supportText", "SupportText", MaxSupportText, (b, v) => b.SupportText = v);
        Text("homeIntro", "BrandHomeIntro", MaxHomeIntro, (b, v) => b.HomeIntro = v);
        Text("notListed", "BrandNotListedText", MaxNotListed, (b, v) => b.NotListedText = v);

        var url = Raw("SupportUrl");
        if (url != null)
        {
            values["supportUrl"] = url is string u ? (CheckUrl(u.Trim()) is string e ? Value.Bad(Where("SupportUrl"), e) : Value.Good(Where("SupportUrl"), b => b.SupportUrl = u.Trim())) : Value.Bad(Where("SupportUrl"), "is not a string");
        }
        var phone = Raw("SupportPhone");
        if (phone != null)
        {
            values["supportPhone"] = phone is string p ? (CheckPhone(p.Trim()) is string e ? Value.Bad(Where("SupportPhone"), e) : Value.Good(Where("SupportPhone"), b => b.SupportPhone = p.Trim())) : Value.Bad(Where("SupportPhone"), "is not a string");
        }
        var mail = Raw("SupportEmail");
        if (mail != null)
        {
            values["supportEmail"] = mail is string m ? (CheckEmail(m.Trim()) is string e ? Value.Bad(Where("SupportEmail"), e) : Value.Good(Where("SupportEmail"), b => b.SupportEmail = m.Trim())) : Value.Bad(Where("SupportEmail"), "is not a string");
        }

        var primary = Raw("BrandPrimaryColor");
        var accent = Raw("BrandAccentColor");
        if (primary != null || accent != null)
        {
            var p = (primary as string)?.Trim();
            var a = (accent as string)?.Trim();
            var error = primary == null || accent == null ? "needs both BrandPrimaryColor and BrandAccentColor" : CheckColor(p) ?? CheckColor(a);
            values["colors"] = error != null ? Value.Bad("BrandPrimaryColor/BrandAccentColor (" + where + ")", error)
                : Value.Good("colours (" + where + ")", b => { b.PrimaryColor = p.ToUpperInvariant(); b.AccentColor = a.ToUpperInvariant(); });
        }

        var logo = Raw("BrandLogoPath");
        if (logo != null)
        {
            values["logo"] = logo is string path ? ImageFromPath(Where("BrandLogoPath"), path.Trim(), mascot: false, "", (b, i) => b.Logo = i)
                : Value.Bad(Where("BrandLogoPath"), "is not a string");
        }

        var links = Raw("SupportLinks");
        if (links != null) { values["links"] = RegistryLinks(Where("SupportLinks"), links); }

        var mode = Raw("BrandMascotMode");
        var name = Raw("BrandMascotName");
        var mascotPath = Raw("BrandMascotPath");
        if (mode != null || name != null || mascotPath != null)
        {
            values["mascot"] = RegistryMascot("BrandMascot* (" + where + ")", mode, name, mascotPath);
        }
        return values;
    }

    private static Value RegistryLinks(string where, object raw)
    {
        if (raw is not string[] lines) { return Value.Bad(where, "is not a multi-string value"); }
        var links = new List<BrandLinkInfo>();
        foreach (var line in lines.Select(l => (l ?? "").Trim()).Where(l => l.Length > 0))
        {
            var bar = line.IndexOf('|');
            if (bar <= 0) { return Value.Bad(where, "has a line that is not label|https://..."); }
            var link = new BrandLinkInfo { Label = line.Substring(0, bar).Trim(), Url = line.Substring(bar + 1).Trim() };
            var error = CheckLink(link);
            if (error != null) { return Value.Bad(where, error); }
            links.Add(link);
        }
        if (links.Count > MaxLinks) { return Value.Bad(where, "has more than " + MaxLinks.ToString(CultureInfo.InvariantCulture) + " links"); }
        return Value.Good(where, b => b.SupportLinks = links.Count == 0 ? null : links);
    }

    private static string CheckLink(BrandLinkInfo link)
    {
        var label = CheckText(link.Label, MaxLinkLabel);
        if (label != null) { return "has a link label that " + label; }
        var url = CheckUrl(link.Url);
        return url != null ? "has a link URL that " + url : null;
    }

    /// <summary>
    /// A custom mascot from the registry: BrandMascotPath names the idle image; another mood is the file
    /// beside it named after the idle image with "-mood" added (pixel.png, pixel-done.png). A missing other
    /// mood shows idle; one that is there but not valid makes the whole mascot invalid.
    /// </summary>
    private Value RegistryMascot(string where, object mode, object name, object path)
    {
        var m = mode == null ? (path != null ? "custom" : "builtin") : (mode as string)?.Trim().ToLowerInvariant();
        if (m is not ("builtin" or "custom" or "none")) { return Value.Bad(where, "has a mode that is not builtin, custom or none"); }
        var n = name == null ? "" : (name as string)?.Trim();
        if (n == null || (n.Length > 0 && CheckText(n, MaxMascotName) != null)) { return Value.Bad(where, "has a name that is not text of at most " + MaxMascotName.ToString(CultureInfo.InvariantCulture) + " characters"); }
        if (m != "custom") { return Value.Good(where, b => { b.MascotMode = m; b.MascotName = n.Length > 0 ? n : null; }); }
        if (path is not string idlePath || idlePath.Trim().Length == 0) { return Value.Bad(where, "is custom without BrandMascotPath"); }
        idlePath = idlePath.Trim();
        var images = new List<BrandImageInfo>();
        foreach (var mood in Moods)
        {
            var file = mood == "idle" ? idlePath : MoodPath(idlePath, mood);
            if (file == null) { return Value.Bad(where, "names no PNG file"); }
            var image = TrustedImage(file, mascot: true, mood, out var error);
            if (image == null && mood != "idle" && error == "missing") { continue; }
            if (image == null) { return Value.Bad(where, (mood == "idle" ? "BrandMascotPath " : "the " + mood + " image ") + error); }
            images.Add(image);
        }
        return Value.Good(where, b => { b.MascotMode = "custom"; b.MascotName = n.Length > 0 ? n : null; b.MascotImages = images; });
    }

    private static string MoodPath(string idlePath, string mood)
    {
        if (!idlePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) { return null; }
        return idlePath.Substring(0, idlePath.Length - 4) + "-" + mood + ".png";
    }

    private Value ImageFromPath(string where, string path, bool mascot, string mood, Action<BrandingInfo, BrandImageInfo> set)
    {
        var image = TrustedImage(path, mascot, mood, out var error);
        return image == null ? Value.Bad(where, error) : Value.Good(where, b => set(b, image));
    }

    /// <summary>An image a registry value names: a full local path to a PNG in a folder and file only administrators can change.</summary>
    private BrandImageInfo TrustedImage(string path, bool mascot, string mood, out string error)
    {
        error = null;
        if (_files == null) { error = "cannot be read here"; return null; }
        if (path.Length < 4 || path[1] != ':' || path[2] != '\\' || path.Contains("..") || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0
            || !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            error = "is not a full local path to a PNG file";
            return null;
        }
        var folder = _files.CheckFolder(Path.GetDirectoryName(path));
        if (folder != null) { error = folder == "missing" ? "missing" : "is in a folder that is refused (" + folder + ")"; return null; }
        var bytes = _files.Read(path, MaxImageBytes, out var problem);
        if (bytes == null) { error = problem == "missing" ? "missing" : "is refused (" + problem + ")"; return null; }
        var check = CheckImage(bytes, mascot);
        if (check != null) { error = check; return null; }
        return new BrandImageInfo { Mood = mood.Length > 0 ? mood : null, Path = path, Sha256 = Sha256Hex(bytes) };
    }

    // --- Brand kits (Managed and Install) ------------------------------------------------------

    /// <summary>One whole kit: its brand.json and every image it names, each checked against its SHA-256.</summary>
    private sealed class Kit
    {
        public string Folder { get; set; } = "";
        public XElement Root { get; set; }
        public long IssuedAt { get; set; }

        /// <summary>The images by file name: the image, or why it is not valid (its bytes matched their name).</summary>
        public Dictionary<string, (BrandImageInfo Image, string Error)> Images { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// A brand.json's top object: strict JSON in UTF-8 (a leading byte order mark allowed), no key twice in
    /// an object. Null with the reason otherwise.
    /// </summary>
    internal static XElement ParseRoot(byte[] json, out string error)
    {
        error = null;
        XElement root;
        try
        {
            var text = new UTF8Encoding(false, true).GetString(json);
            if (text.Length > 0 && text[0] == '\uFEFF') { text = text.Substring(1); }
            if (!StrictJson.IsValid(text)) { error = "is not valid JSON in UTF-8"; return null; }
            using var reader = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(text), new XmlDictionaryReaderQuotas { MaxDepth = 16, MaxStringContentLength = MaxKitJsonBytes });
            root = XElement.Load(reader);
        }
        catch (Exception ex) when (ex is XmlException or DecoderFallbackException or ArgumentException or InvalidOperationException)
        {
            error = "is not valid JSON in UTF-8";
            return null;
        }
        if (Kind(root) != "object") { error = "is not a JSON object"; return null; }
        if (HasDuplicateKeys(root)) { error = "has a key twice"; return null; }
        return root;
    }

    private Dictionary<string, Value> KitLayer(string name, bool requireIssuedAt, List<string> warnings)
    {
        var kit = ReadKit(name, requireIssuedAt, warnings);
        return kit == null ? new Dictionary<string, Value>(StringComparer.Ordinal) : KitValues(kit, name);
    }

    /// <summary>
    /// The kit in Branding\<paramref name="name"/>, or null when there is none to show. A writer adds
    /// images first and replaces brand.json last, so an image that is missing or does not match its
    /// SHA-256 means brand.json is being replaced: it is read again, at most three times in all. When it
    /// does not settle, the last whole kit shown from this folder is kept, or none.
    /// </summary>
    private Kit ReadKit(string name, bool requireIssuedAt, List<string> warnings)
    {
        var root = _files.BrandingFolder;
        var folder = Path.Combine(root, name);
        foreach (var level in new[] { Path.GetDirectoryName(root), root, folder })
        {
            var problem = _files.CheckFolder(level);
            if (problem == "missing") { return null; }
            if (problem != null)
            {
                warnings.Add($"Branding: the {name} kit is not read: {level} is refused ({problem}).");
                return null;
            }
        }
        byte[] previous = null;
        for (var attempt = 0; attempt < KitAttempts; attempt++)
        {
            var json = _files.Read(Path.Combine(folder, "brand.json"), MaxKitJsonBytes, out var problem);
            if (json == null)
            {
                if (problem != "missing") { warnings.Add($"Branding: the {name} kit's brand.json is refused ({problem})."); }
                return null;
            }
            if (previous != null && previous.SequenceEqual(json)) { break; }
            previous = json;
            var kit = ParseKit(json, folder, requireIssuedAt, out var error);
            if (kit == null)
            {
                warnings.Add($"Branding: the {name} kit is not read: brand.json {error}.");
                return null;
            }
            if (requireIssuedAt && kit.IssuedAt < _newestManagedIssuedAt)
            {
                warnings.Add($"Branding: the {name} kit is older than one shown before; the newer one is kept.");
                return Last(folder);
            }
            if (LoadImages(kit))
            {
                _lastWhole[folder] = kit;
                if (requireIssuedAt) { _newestManagedIssuedAt = Math.Max(_newestManagedIssuedAt, kit.IssuedAt); }
                return kit;
            }
        }
        warnings.Add($"Branding: the {name} kit names an image that is missing or does not match its SHA-256; the last whole kit is kept.");
        return Last(folder);
    }

    private Kit Last(string folder) => _lastWhole.TryGetValue(folder, out var last) ? last : null;

    /// <summary>
    /// Reads every image the kit names. False when one is missing or its bytes do not match the SHA-256 in
    /// its name and in brand.json (the kit is being replaced). An image whose bytes match but that is no
    /// valid PNG, or is refused, is kept as an error of the value that names it.
    /// </summary>
    private bool LoadImages(Kit kit)
    {
        foreach (var file in kit.Images.Keys.ToList())
        {
            var bytes = _files.Read(Path.Combine(kit.Folder, file), MaxImageBytes, out var problem);
            if (bytes == null && problem == "missing") { return false; }
            if (bytes == null) { kit.Images[file] = (null, "is refused (" + problem + ")"); continue; }
            var hash = KitImageName.Match(file).Groups[2].Value;
            if (!string.Equals(Sha256Hex(bytes), hash, StringComparison.Ordinal)) { return false; }
            var invalid = CheckImage(bytes, file.StartsWith("mascot-", StringComparison.Ordinal));
            kit.Images[file] = invalid != null ? (null, invalid) : (new BrandImageInfo { Path = Path.Combine(kit.Folder, file), Sha256 = hash }, null);
        }
        return true;
    }

    /// <summary>Why the service would refuse this brand.json as a whole, or null when it would read it.</summary>
    internal static string WholeKitProblem(byte[] json)
    {
        if (json.Length > MaxKitJsonBytes) { return "is larger than " + MaxKitJsonBytes.ToString(CultureInfo.InvariantCulture) + " bytes"; }
        return ParseKit(json, string.Empty, requireIssuedAt: false, out var error) == null ? error : null;
    }

    /// <summary>
    /// brand.json schema 1: strict JSON in UTF-8, unknown keys ignored, every image a plain content-addressed
    /// name in the kit's own folder with its SHA-256. Null with the reason when the kit as a whole is not valid.
    /// </summary>
    private static Kit ParseKit(byte[] json, string folder, bool requireIssuedAt, out string error)
    {
        var root = ParseRoot(json, out error);
        if (root == null) { return null; }
        var schema = Member(root, "schema");
        if (schema == null || Kind(schema) != "number" || schema.Value != "1") { error = "is not schema 1"; return null; }
        var kit = new Kit { Folder = folder, Root = root };
        var issued = Member(root, "issuedAt");
        if (issued != null && (Kind(issued) != "number" || !long.TryParse(issued.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds <= 0))
        {
            error = "has an issuedAt that is not Unix seconds";
            return null;
        }
        if (issued != null) { kit.IssuedAt = long.Parse(issued.Value, CultureInfo.InvariantCulture); }
        if (requireIssuedAt && issued == null) { error = "has no issuedAt"; return null; }

        // Every image reference must be whole before any file is read: a name that is no plain
        // content-addressed name in this folder, or a SHA-256 that does not match it, refuses the kit.
        var references = new List<XElement>();
        if (Member(root, "logo") is XElement logo) { references.Add(logo); }
        if (Member(root, "mascot") is XElement mascot && Member(mascot, "images") is XElement images && Kind(images) == "object")
        {
            references.AddRange(images.Elements());
        }
        foreach (var reference in references)
        {
            var file = TextOf(Member(reference, "file"));
            var sha = TextOf(Member(reference, "sha256"));
            var match = file == null ? null : KitImageName.Match(file);
            var expected = reference.Parent == root ? "logo" : "mascot";
            if (Kind(reference) != "object" || match == null || !match.Success || match.Groups[1].Value != expected
                || !string.Equals(sha, match.Groups[2].Value, StringComparison.Ordinal))
            {
                error = "names an image that is not a content-addressed PNG in the kit with its sha256";
                return null;
            }
            kit.Images[file] = (null, null);
        }
        return kit;
    }

    private static Dictionary<string, Value> KitValues(Kit kit, string name)
    {
        var values = new Dictionary<string, Value>(StringComparer.Ordinal);
        var root = kit.Root;
        var where = name + " kit";

        void Text(string group, XElement node, int max, Action<BrandingInfo, string> set, Func<string, string> check = null)
        {
            if (node == null) { return; }
            var text = TextOf(node);
            var error = text == null ? "is not text" : (check ?? (t => CheckText(t, max)))(text.Trim());
            values[group] = error != null ? Value.Bad(where + " " + node.Name.LocalName, error) : Value.Good(where, b => set(b, text.Trim()));
        }

        Text("displayName", Member(root, "displayName"), MaxDisplayName, (b, v) => b.DisplayName = v);
        var primary = Member(root, "primaryColor");
        var accent = Member(root, "accentColor");
        if (primary != null || accent != null)
        {
            var p = TextOf(primary)?.Trim();
            var a = TextOf(accent)?.Trim();
            var error = primary == null || accent == null ? "needs both primaryColor and accentColor" : CheckColor(p) ?? CheckColor(a);
            values["colors"] = error != null ? Value.Bad(where + " colours", error) : Value.Good(where, b => { b.PrimaryColor = p.ToUpperInvariant(); b.AccentColor = a.ToUpperInvariant(); });
        }
        if (Member(root, "logo") is XElement logo)
        {
            var (image, error) = kit.Images[TextOf(Member(logo, "file"))];
            values["logo"] = error != null ? Value.Bad(where + " logo", error) : Value.Good(where, b => b.Logo = image);
        }
        if (Member(root, "mascot") is XElement mascot) { values["mascot"] = KitMascot(kit, mascot, where); }
        if (Member(root, "support") is XElement support)
        {
            if (Kind(support) != "object")
            {
                foreach (var g in new[] { "supportText", "supportUrl", "supportPhone", "supportEmail", "links" }) { values[g] = Value.Bad(where + " support", "is not an object"); }
            }
            else
            {
                Text("supportText", Member(support, "text"), MaxSupportText, (b, v) => b.SupportText = v);
                Text("supportUrl", Member(support, "url"), MaxUrl, (b, v) => b.SupportUrl = v, CheckUrl);
                Text("supportPhone", Member(support, "phone"), MaxPhone, (b, v) => b.SupportPhone = v, CheckPhone);
                Text("supportEmail", Member(support, "email"), MaxEmail, (b, v) => b.SupportEmail = v, CheckEmail);
                if (Member(support, "links") is XElement links) { values["links"] = KitLinks(links, where + " support.links"); }
            }
        }
        if (Member(root, "texts") is XElement texts && Kind(texts) == "object")
        {
            Text("homeIntro", Member(texts, "homeIntro"), MaxHomeIntro, (b, v) => b.HomeIntro = v);
            Text("notListed", Member(texts, "notListed"), MaxNotListed, (b, v) => b.NotListedText = v);
        }
        return values;
    }

    private static Value KitLinks(XElement links, string where)
    {
        if (Kind(links) != "array") { return Value.Bad(where, "is not a list"); }
        var list = new List<BrandLinkInfo>();
        foreach (var item in links.Elements())
        {
            var link = new BrandLinkInfo { Label = TextOf(Member(item, "label"))?.Trim(), Url = TextOf(Member(item, "url"))?.Trim() };
            var error = Kind(item) != "object" ? "has an entry that is not {label, url}" : CheckLink(link);
            if (error != null) { return Value.Bad(where, error); }
            list.Add(link);
        }
        if (list.Count > MaxLinks) { return Value.Bad(where, "has more than " + MaxLinks.ToString(CultureInfo.InvariantCulture) + " links"); }
        return Value.Good(where, b => b.SupportLinks = list.Count == 0 ? null : list);
    }

    private static Value KitMascot(Kit kit, XElement mascot, string where)
    {
        where += " mascot";
        if (Kind(mascot) != "object") { return Value.Bad(where, "is not an object"); }
        var mode = TextOf(Member(mascot, "mode"))?.Trim();
        if (mode is not ("builtin" or "custom" or "none")) { return Value.Bad(where, "has a mode that is not builtin, custom or none"); }
        var nameNode = Member(mascot, "name");
        var name = nameNode == null ? "" : TextOf(nameNode)?.Trim();
        if (name == null || (name.Length > 0 && CheckText(name, MaxMascotName) != null)) { return Value.Bad(where, "has a name that is not text of at most " + MaxMascotName.ToString(CultureInfo.InvariantCulture) + " characters"); }
        if (mode != "custom") { return Value.Good(where, b => { b.MascotMode = mode; b.MascotName = name.Length > 0 ? name : null; }); }
        var images = Member(mascot, "images");
        if (images == null || Kind(images) != "object" || Member(images, "idle") == null) { return Value.Bad(where, "is custom without an idle image"); }
        var list = new List<BrandImageInfo>();
        foreach (var mood in Moods)
        {
            if (Member(images, mood) is not XElement reference) { continue; }
            var (image, error) = kit.Images[TextOf(Member(reference, "file"))];
            if (error != null) { return Value.Bad(where, "has a " + mood + " image that " + error); }
            list.Add(new BrandImageInfo { Mood = mood, Path = image.Path, Sha256 = image.Sha256 });
        }
        return Value.Good(where, b => { b.MascotMode = "custom"; b.MascotName = name.Length > 0 ? name : null; b.MascotImages = list; });
    }

    // --- The JSON reader's XML form ------------------------------------------------------------

    internal static string Kind(XElement node) => (string)node?.Attribute("type") ?? "string";

    internal static string KeyOf(XElement node) => (string)node.Attribute("item") ?? node.Name.LocalName;

    /// <summary>A member of an object, matched exactly, or null.</summary>
    internal static XElement Member(XElement node, string name)
        => node == null || Kind(node) != "object" ? null : node.Elements().FirstOrDefault(e => string.Equals(KeyOf(e), name, StringComparison.Ordinal));

    /// <summary>The text of a JSON string; null for any other kind.</summary>
    internal static string TextOf(XElement node) => node != null && Kind(node) == "string" ? node.Value : null;

    internal static bool HasDuplicateKeys(XElement node)
    {
        if (Kind(node) == "object" && node.Elements().GroupBy(KeyOf, StringComparer.Ordinal).Any(g => g.Count() > 1)) { return true; }
        return node.Elements().Any(HasDuplicateKeys);
    }
}

/// <summary>
/// Checks that a text is strict JSON (RFC 8259) without building anything: the reader that builds the
/// tree also accepts some text that is not JSON, such as a cut-off object.
/// </summary>
internal static class StrictJson
{
    private const int MaxDepth = 16;

    public static bool IsValid(string text)
    {
        var at = 0;
        if (!Value(text, ref at, 0)) { return false; }
        Space(text, ref at);
        return at == text.Length;
    }

    private static void Space(string t, ref int at)
    {
        while (at < t.Length && (t[at] == ' ' || t[at] == '\t' || t[at] == '\n' || t[at] == '\r')) { at++; }
    }

    private static bool Value(string t, ref int at, int depth)
    {
        Space(t, ref at);
        if (at >= t.Length) { return false; }
        switch (t[at])
        {
            case '{': return depth < MaxDepth && Members(t, ref at, depth + 1, '}', true);
            case '[': return depth < MaxDepth && Members(t, ref at, depth + 1, ']', false);
            case '"': return Text(t, ref at);
            case 't': return Word(t, ref at, "true");
            case 'f': return Word(t, ref at, "false");
            case 'n': return Word(t, ref at, "null");
            default: return Number(t, ref at);
        }
    }

    /// <summary>The members of an object (name, colon, value) or the elements of an array, up to its closing bracket.</summary>
    private static bool Members(string t, ref int at, int depth, char close, bool named)
    {
        at++;
        Space(t, ref at);
        if (at < t.Length && t[at] == close) { at++; return true; }
        while (true)
        {
            if (named)
            {
                Space(t, ref at);
                if (at >= t.Length || t[at] != '"' || !Text(t, ref at)) { return false; }
                Space(t, ref at);
                if (at >= t.Length || t[at] != ':') { return false; }
                at++;
            }
            if (!Value(t, ref at, depth)) { return false; }
            Space(t, ref at);
            if (at >= t.Length) { return false; }
            if (t[at] == close) { at++; return true; }
            if (t[at] != ',') { return false; }
            at++;
        }
    }

    private static bool Text(string t, ref int at)
    {
        at++;
        while (at < t.Length)
        {
            var c = t[at++];
            if (c == '"') { return true; }
            if (c < ' ') { return false; }
            if (c != '\\') { continue; }
            if (at >= t.Length) { return false; }
            var escaped = t[at++];
            if (escaped == 'u')
            {
                for (var i = 0; i < 4; i++, at++) { if (at >= t.Length || !Uri.IsHexDigit(t[at])) { return false; } }
            }
            else if ("\"\\/bfnrt".IndexOf(escaped) < 0) { return false; }
        }
        return false;
    }

    private static bool Word(string t, ref int at, string word)
    {
        if (string.CompareOrdinal(t, at, word, 0, word.Length) != 0) { return false; }
        at += word.Length;
        return true;
    }

    private static bool Digits(string t, ref int at)
    {
        var start = at;
        while (at < t.Length && t[at] >= '0' && t[at] <= '9') { at++; }
        return at > start;
    }

    private static bool Number(string t, ref int at)
    {
        if (at < t.Length && t[at] == '-') { at++; }
        if (at < t.Length && t[at] == '0') { at++; }
        else if (!Digits(t, ref at)) { return false; }
        if (at < t.Length && t[at] == '.')
        {
            at++;
            if (!Digits(t, ref at)) { return false; }
        }
        if (at < t.Length && (t[at] == 'e' || t[at] == 'E'))
        {
            at++;
            if (at < t.Length && (t[at] == '+' || t[at] == '-')) { at++; }
            if (!Digits(t, ref at)) { return false; }
        }
        return true;
    }
}
