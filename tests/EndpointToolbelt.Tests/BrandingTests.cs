using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using EndpointToolbelt.Protocol;
using EndpointToolbelt.Service.Configuration;
using Xunit;

namespace EndpointToolbelt.Tests;

public sealed class BrandingTests
{
    private const string Root = @"C:\ProgramData\EndpointToolbelt\Branding";
    private const string Managed = Root + @"\Managed";
    private const string Install = Root + @"\Install";

    private sealed class Registry : IRegistryReader
    {
        public Dictionary<string, object> Policy { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, object> Config { get; } = new(StringComparer.OrdinalIgnoreCase);

        public object GetValue(string subKey, string name)
        {
            var values = subKey == ProductInfo.PolicyKey ? Policy : subKey == ProductInfo.ConfigKey ? Config : null;
            return values != null && values.TryGetValue(name, out var value) ? value : null;
        }
    }

    /// <summary>Kit folders and files in memory; a folder or file can be refused as the machine check would.</summary>
    private sealed class Files : IBrandFiles
    {
        public string BrandingFolder => Root;
        public HashSet<string> Folders { get; } = new(StringComparer.OrdinalIgnoreCase) { @"C:\ProgramData\EndpointToolbelt", Root };
        public Dictionary<string, byte[]> Content { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Refused { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Called before each read, with the path: a writer working while the kit is read.</summary>
        public Action<string> BeforeRead { get; set; }

        public string CheckFolder(string path)
        {
            if (Refused.TryGetValue(path, out var reason)) { return reason; }
            return Folders.Contains(path) ? null : "missing";
        }

        public byte[] Read(string path, long maxBytes, out string problem)
        {
            BeforeRead?.Invoke(path);
            problem = null;
            if (Refused.TryGetValue(path, out var reason)) { problem = reason; return null; }
            if (!Content.TryGetValue(path, out var bytes)) { problem = "missing"; return null; }
            if (bytes.Length > maxBytes) { problem = "larger than " + maxBytes + " bytes"; return null; }
            return bytes;
        }

        /// <summary>Puts an image in a kit folder under its content-addressed name and returns the name.</summary>
        public string Image(string folder, string kind, byte[] png)
        {
            Folders.Add(folder);
            var name = kind + "-" + BrandingLoader.Sha256Hex(png) + ".png";
            Content[Path.Combine(folder, name)] = png;
            return name;
        }

        public void Json(string folder, string json)
        {
            Folders.Add(folder);
            Content[Path.Combine(folder, "brand.json")] = Encoding.UTF8.GetBytes(json);
        }
    }

    /// <summary>The header of a PNG (signature, IHDR, IEND), which is all the service reads.</summary>
    private static byte[] Png(int width, int height, byte colourType = 6, int seed = 0)
    {
        var bytes = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' };
        bytes.AddRange(BigEndian(width));
        bytes.AddRange(BigEndian(height));
        bytes.AddRange(new byte[] { 8, colourType, 0, 0, 0 });
        bytes.AddRange(BigEndian(seed));
        bytes.AddRange(new byte[] { 0, 0, 0, 0, (byte)'I', (byte)'E', (byte)'N', (byte)'D', 0xAE, 0x42, 0x60, 0x82 });
        return bytes.ToArray();
    }

    private static byte[] BigEndian(int value) => new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value };

    private static string Ref(string file) => "{\"file\":\"" + file + "\",\"sha256\":\"" + file.Substring(file.IndexOf('-') + 1, 64) + "\"}";

    private static string Source(BrandingInfo b, string group) => b.Sources.Single(s => s.StartsWith(group + "=", StringComparison.Ordinal)).Split('=')[1];

    private static (BrandingInfo Branding, List<string> Warnings) Load(Registry registry, Files files, BrandingLoader loader = null)
    {
        var warnings = new List<string>();
        return ((loader ?? new BrandingLoader(files)).Load(registry, warnings), warnings);
    }

    [Fact]
    public void Without_any_branding_every_value_is_built_in()
    {
        var (b, warnings) = Load(new Registry(), new Files());
        Assert.Equal("builtin", b.MascotMode);
        Assert.Null(b.DisplayName);
        Assert.Null(b.Logo);
        Assert.All(b.Sources, s => Assert.EndsWith("=builtin", s));
        Assert.Equal(BrandingLoader.Groups.Length, b.Sources.Count);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Each_value_comes_from_the_highest_source_that_has_it()
    {
        var files = new Files();
        var managedLogo = files.Image(Managed, "logo", Png(200, 80, seed: 1));
        files.Json(Managed, "{\"schema\":1,\"issuedAt\":1797163200,\"displayName\":\"Contoso Managed\",\"logo\":" + Ref(managedLogo)
            + ",\"support\":{\"phone\":\"+1 555 0100\"}}");
        var installLogo = files.Image(Install, "logo", Png(200, 80, seed: 2));
        files.Json(Install, "{\"schema\":1,\"displayName\":\"Contoso Install\",\"logo\":" + Ref(installLogo)
            + ",\"texts\":{\"homeIntro\":\"Fix it yourself.\"},\"support\":{\"email\":\"help@contoso.example\",\"phone\":\"+1 555 0199\"}}");
        var registry = new Registry();
        registry.Policy["BrandDisplayName"] = "Contoso IT Service Desk";
        registry.Config["SupportEmail"] = "desk@contoso.example";

        var (b, warnings) = Load(registry, files);

        Assert.Empty(warnings);
        Assert.Equal("Contoso IT Service Desk", b.DisplayName);
        Assert.Equal("policy", Source(b, "displayName"));
        Assert.Equal(Path.Combine(Managed, managedLogo), b.Logo.Path);
        Assert.Equal("managed", Source(b, "logo"));
        Assert.Equal("+1 555 0100", b.SupportPhone);
        Assert.Equal("managed", Source(b, "supportPhone"));
        // Within the installation the Config value comes before the Install kit.
        Assert.Equal("desk@contoso.example", b.SupportEmail);
        Assert.Equal("installation", Source(b, "supportEmail"));
        Assert.Equal("Fix it yourself.", b.HomeIntro);
        Assert.Equal("installation", Source(b, "homeIntro"));
        Assert.Equal("builtin", Source(b, "colors"));
    }

    [Fact]
    public void A_policy_can_switch_the_managed_kit_off()
    {
        var files = new Files();
        files.Json(Managed, "{\"schema\":1,\"issuedAt\":1797163200,\"displayName\":\"Contoso Managed\"}");
        files.Json(Install, "{\"schema\":1,\"displayName\":\"Contoso Install\"}");
        var registry = new Registry();
        registry.Policy[BrandingLoader.AllowManagedValue] = 0;
        Assert.Equal("Contoso Install", Load(registry, files).Branding.DisplayName);
        registry.Policy[BrandingLoader.AllowManagedValue] = 1;
        Assert.Equal("Contoso Managed", Load(registry, files).Branding.DisplayName);
    }

    [Fact]
    public void An_invalid_value_is_built_in_with_a_warning_and_never_falls_through()
    {
        var files = new Files();
        files.Json(Install, "{\"schema\":1,\"primaryColor\":\"#112233\",\"accentColor\":\"#445566\",\"displayName\":\"Contoso Install\"}");
        var registry = new Registry();
        registry.Policy["BrandPrimaryColor"] = "blue";
        registry.Policy["BrandAccentColor"] = "#00A86B";
        registry.Config["BrandDisplayName"] = "Contoso\u202Eksed";

        var (b, warnings) = Load(registry, files);

        Assert.Null(b.PrimaryColor);
        Assert.Null(b.AccentColor);
        Assert.Equal("builtin", Source(b, "colors"));
        Assert.Null(b.DisplayName);
        Assert.Equal(2, warnings.Count);
        Assert.Contains(warnings, w => w.Contains("colors") && w.Contains("#RRGGBB"));
        Assert.Contains(warnings, w => w.Contains("BrandDisplayName (config)") && w.Contains("bidirectional"));
    }

    [Fact]
    public void Colours_logo_mascot_and_links_are_one_value_each()
    {
        var files = new Files();
        var idle = files.Image(Install, "mascot", Png(128, 128, seed: 3));
        files.Json(Install, "{\"schema\":1,\"primaryColor\":\"#112233\",\"accentColor\":\"#445566\","
            + "\"mascot\":{\"mode\":\"custom\",\"name\":\"Pixel\",\"images\":{\"idle\":" + Ref(idle) + "}},"
            + "\"support\":{\"links\":[{\"label\":\"Portal\",\"url\":\"https://portal.contoso.example\"}]}}");
        var registry = new Registry();
        // Only one colour from the policy: the pair is invalid, not mixed with the Install kit's accent.
        registry.Policy["BrandPrimaryColor"] = "#0B3D91";
        registry.Policy["BrandMascotMode"] = "none";

        var (b, warnings) = Load(registry, files);

        Assert.Null(b.PrimaryColor);
        Assert.Null(b.AccentColor);
        Assert.Contains(warnings, w => w.Contains("needs both"));
        Assert.Equal("none", b.MascotMode);
        Assert.Null(b.MascotImages);
        Assert.Equal("policy", Source(b, "mascot"));
        Assert.Equal("https://portal.contoso.example", Assert.Single(b.SupportLinks).Url);
        Assert.Equal("installation", Source(b, "links"));
    }

    [Fact]
    public void A_custom_mascot_needs_idle_and_shows_only_the_moods_it_has()
    {
        var files = new Files();
        var idle = files.Image(Managed, "mascot", Png(256, 256, seed: 4));
        var done = files.Image(Managed, "mascot", Png(256, 256, seed: 5));
        files.Json(Managed, "{\"schema\":1,\"issuedAt\":1797163200,\"mascot\":{\"mode\":\"custom\",\"name\":\"Pixel\",\"images\":{\"idle\":"
            + Ref(idle) + ",\"done\":" + Ref(done) + "}}}");

        var b = Load(new Registry(), files).Branding;

        Assert.Equal("custom", b.MascotMode);
        Assert.Equal("Pixel", b.MascotName);
        Assert.Equal(new[] { "idle", "done" }, b.MascotImages.Select(i => i.Mood));
        Assert.All(b.MascotImages, i => Assert.Equal(Path.GetFileName(i.Path), "mascot-" + i.Sha256 + ".png"));

        files.Json(Managed, "{\"schema\":1,\"issuedAt\":1797163201,\"mascot\":{\"mode\":\"custom\",\"images\":{\"done\":" + Ref(done) + "}}}");
        var (none, warnings) = Load(new Registry(), files);
        Assert.Equal("builtin", none.MascotMode);
        Assert.Contains(warnings, w => w.Contains("without an idle image"));
    }

    [Theory]
    [InlineData(100, 200, 6, "is not square")]
    [InlineData(32, 32, 6, "is not 64 to 512 px a side")]
    [InlineData(600, 600, 6, "is not 64 to 512 px a side")]
    [InlineData(128, 128, 2, "has no transparency")]
    public void A_mascot_image_must_be_a_square_transparent_png_of_the_right_size(int width, int height, byte colourType, string error)
    {
        var files = new Files();
        var idle = files.Image(Install, "mascot", Png(width, height, colourType));
        files.Json(Install, "{\"schema\":1,\"mascot\":{\"mode\":\"custom\",\"images\":{\"idle\":" + Ref(idle) + "}}}");
        var (b, warnings) = Load(new Registry(), files);
        Assert.Equal("builtin", b.MascotMode);
        Assert.Contains(warnings, w => w.Contains(error));
    }

    [Fact]
    public void A_logo_larger_than_the_limits_is_refused()
    {
        var files = new Files();
        var wide = files.Image(Install, "logo", Png(2000, 100));
        files.Json(Install, "{\"schema\":1,\"logo\":" + Ref(wide) + "}");
        Assert.Contains(Load(new Registry(), files).Warnings, w => w.Contains("1024 px"));

        var heavy = files.Image(Install, "logo", Png(100, 100).Concat(new byte[BrandingLoader.MaxImageBytes]).ToArray());
        files.Json(Install, "{\"schema\":1,\"logo\":" + Ref(heavy) + "}");
        var (b, warnings) = Load(new Registry(), files);
        Assert.Null(b.Logo);
        Assert.Contains(warnings, w => w.Contains("larger than"));
    }

    [Fact]
    public void A_tampered_image_never_shows_and_the_last_whole_kit_stays()
    {
        var files = new Files();
        var loader = new BrandingLoader(files);
        var logo = files.Image(Managed, "logo", Png(200, 80, seed: 6));
        files.Json(Managed, "{\"schema\":1,\"issuedAt\":1797163200,\"displayName\":\"Contoso\",\"logo\":" + Ref(logo) + "}");
        var first = Load(new Registry(), files, loader).Branding;
        Assert.Equal(Path.Combine(Managed, logo), first.Logo.Path);

        // The file under the same name now holds other bytes: the kit no longer matches itself.
        files.Content[Path.Combine(Managed, logo)] = Png(200, 80, seed: 7);
        var (kept, warnings) = Load(new Registry(), files, loader);
        Assert.Equal(first.Logo.Sha256, kept.Logo.Sha256);
        Assert.Contains(warnings, w => w.Contains("does not match its SHA-256"));

        // A loader that never saw the whole kit shows the next source down.
        files.Json(Install, "{\"schema\":1,\"displayName\":\"Contoso Install\"}");
        var fresh = Load(new Registry(), files).Branding;
        Assert.Null(fresh.Logo);
        Assert.Equal("Contoso Install", fresh.DisplayName);
    }

    [Fact]
    public void A_kit_whose_file_names_or_hashes_do_not_match_is_refused()
    {
        var files = new Files();
        var logo = files.Image(Install, "logo", Png(200, 80));
        var sha = logo.Substring(5, 64);
        foreach (var reference in new[]
        {
            "{\"file\":\"..\\\\" + logo + "\",\"sha256\":\"" + sha + "\"}",
            "{\"file\":\"logo.png\",\"sha256\":\"" + sha + "\"}",
            "{\"file\":\"" + logo + "\"}",
            "{\"file\":\"" + logo + "\",\"sha256\":\"" + new string('0', 64) + "\"}",
            "{\"file\":\"mascot-" + sha + ".png\",\"sha256\":\"" + sha + "\"}",
        })
        {
            files.Json(Install, "{\"schema\":1,\"displayName\":\"Contoso\",\"logo\":" + reference + "}");
            var (b, warnings) = Load(new Registry(), files);
            Assert.Null(b.DisplayName);
            Assert.Contains(warnings, w => w.Contains("content-addressed"));
        }
    }

    [Fact]
    public void A_kit_being_replaced_is_read_again_and_never_mixed()
    {
        var files = new Files();
        var oldLogo = files.Image(Managed, "logo", Png(200, 80, seed: 8));
        files.Json(Managed, "{\"schema\":1,\"issuedAt\":1797163200,\"displayName\":\"Old\",\"logo\":" + Ref(oldLogo) + "}");
        var newLogo = files.Image(Managed, "logo", Png(200, 80, seed: 9));
        var newJson = "{\"schema\":1,\"issuedAt\":1797163300,\"displayName\":\"New\",\"logo\":" + Ref(newLogo) + "}";
        // The writer removes the old image and puts the new brand.json in place just after the reader took the old one.
        var swapped = false;
        files.BeforeRead = path =>
        {
            if (!swapped && path.EndsWith(oldLogo, StringComparison.Ordinal))
            {
                swapped = true;
                files.Content.Remove(Path.Combine(Managed, oldLogo));
                files.Json(Managed, newJson);
            }
        };

        var (b, warnings) = Load(new Registry(), files);

        Assert.Empty(warnings);
        Assert.Equal("New", b.DisplayName);
        Assert.Equal(Path.Combine(Managed, newLogo), b.Logo.Path);
    }

    [Fact]
    public void An_older_managed_kit_never_replaces_a_newer_one()
    {
        var files = new Files();
        var loader = new BrandingLoader(files);
        files.Json(Managed, "{\"schema\":1,\"issuedAt\":1797163300,\"displayName\":\"Newer\"}");
        Assert.Equal("Newer", Load(new Registry(), files, loader).Branding.DisplayName);
        files.Json(Managed, "{\"schema\":1,\"issuedAt\":1797163200,\"displayName\":\"Older\"}");
        var (b, warnings) = Load(new Registry(), files, loader);
        Assert.Equal("Newer", b.DisplayName);
        Assert.Contains(warnings, w => w.Contains("older"));

        files.Json(Managed, "{\"schema\":1,\"displayName\":\"No date\"}");
        Assert.Contains(Load(new Registry(), files).Warnings, w => w.Contains("no issuedAt"));
    }

    [Fact]
    public void A_kit_folder_that_users_can_change_or_that_is_a_link_is_not_read()
    {
        var files = new Files();
        files.Json(Managed, "{\"schema\":1,\"issuedAt\":1797163200,\"displayName\":\"Contoso Managed\"}");
        files.Json(Install, "{\"schema\":1,\"displayName\":\"Contoso Install\"}");
        files.Refused[Managed] = "writable by other principals";

        var (b, warnings) = Load(new Registry(), files);

        Assert.Equal("Contoso Install", b.DisplayName);
        Assert.Contains(warnings, w => w.Contains("Managed kit is not read") && w.Contains("writable by other principals"));

        files.Refused[Root] = "reparse point in path";
        var (none, linkWarnings) = Load(new Registry(), files);
        Assert.Null(none.DisplayName);
        Assert.Equal(2, linkWarnings.Count(w => w.Contains("reparse point")));
    }

    [Fact]
    public void A_refused_or_broken_brand_json_refuses_the_kit()
    {
        var files = new Files();
        files.Json(Install, "{\"schema\":1,\"displayName\":\"Contoso\"}");
        files.Refused[Path.Combine(Install, "brand.json")] = "unexpected owner";
        Assert.Contains(Load(new Registry(), files).Warnings, w => w.Contains("unexpected owner"));
        files.Refused.Clear();

        foreach (var json in new[] { "{\"schema\":2}", "{\"schema\":1,\"schema\":1}", "[1]", "{\"schema\":1,", "{\"schema\":\"1\"}" })
        {
            files.Json(Install, json);
            var (b, warnings) = Load(new Registry(), files);
            Assert.All(b.Sources, s => Assert.EndsWith("=builtin", s));
            Assert.True(warnings.Count == 1, json);
        }

        files.Content[Path.Combine(Install, "brand.json")] = new byte[BrandingLoader.MaxKitJsonBytes + 1];
        Assert.Contains(Load(new Registry(), files).Warnings, w => w.Contains("larger than"));
    }

    [Fact]
    public void Unknown_keys_are_ignored_and_texts_are_checked()
    {
        var files = new Files();
        files.Json(Install, "{\"schema\":1,\"future\":{\"x\":1},\"support\":{\"text\":\"Contoso IT, ext. 5555\",\"url\":\"http://contoso.example\","
            + "\"phone\":\"call us\",\"email\":\"two@contoso.example,three@contoso.example\"},\"texts\":{\"homeIntro\":\"" + new string('x', 161) + "\"}}");
        var (b, warnings) = Load(new Registry(), files);
        Assert.Equal("Contoso IT, ext. 5555", b.SupportText);
        Assert.Null(b.SupportUrl);
        Assert.Null(b.SupportPhone);
        Assert.Null(b.SupportEmail);
        Assert.Null(b.HomeIntro);
        Assert.Equal(4, warnings.Count);
    }

    [Fact]
    public void Registry_links_are_label_bar_url_lines()
    {
        var registry = new Registry();
        registry.Policy["SupportLinks"] = new[] { "Portal|https://portal.contoso.example", "", "Status | https://status.contoso.example" };
        var b = Load(registry, new Files()).Branding;
        Assert.Equal(new[] { "Portal", "Status" }, b.SupportLinks.Select(l => l.Label));
        Assert.Equal("policy", Source(b, "links"));

        registry.Policy["SupportLinks"] = Enumerable.Range(1, 5).Select(i => "L" + i + "|https://contoso.example/" + i).ToArray();
        Assert.Contains(Load(registry, new Files()).Warnings, w => w.Contains("more than 4"));
        registry.Policy["SupportLinks"] = "Portal|https://portal.contoso.example";
        Assert.Contains(Load(registry, new Files()).Warnings, w => w.Contains("multi-string"));
    }

    [Fact]
    public void A_registry_mascot_takes_its_moods_from_files_beside_the_idle_image()
    {
        var files = new Files();
        const string Folder = @"C:\Program Files\Contoso\Brand";
        files.Folders.Add(Folder);
        files.Content[Folder + @"\pixel.png"] = Png(128, 128, seed: 10);
        files.Content[Folder + @"\pixel-error.png"] = Png(128, 128, seed: 11);
        var registry = new Registry();
        registry.Policy["BrandMascotMode"] = "custom";
        registry.Policy["BrandMascotPath"] = Folder + @"\pixel.png";

        var b = Load(registry, files).Branding;

        Assert.Equal(new[] { "idle", "error" }, b.MascotImages.Select(i => i.Mood));
        Assert.Equal(BrandingLoader.Sha256Hex(files.Content[Folder + @"\pixel.png"]), b.MascotImages[0].Sha256);

        files.Refused[Folder + @"\pixel-error.png"] = "writable by other principals";
        var (refused, warnings) = Load(registry, files);
        Assert.Equal("builtin", refused.MascotMode);
        Assert.Contains(warnings, w => w.Contains("error image") && w.Contains("writable by other principals"));

        registry.Policy["BrandMascotPath"] = @"\\server\share\pixel.png";
        Assert.Contains(Load(registry, files).Warnings, w => w.Contains("full local path"));
    }

    [Fact]
    public void An_update_keeps_the_installation_branding_and_a_new_rollout_replaces_it()
    {
        // An upgrade keeps the Config values and the Install kit as they are: the look stays the same.
        var files = new Files();
        var logo = files.Image(Install, "logo", Png(200, 80, seed: 12));
        files.Json(Install, "{\"schema\":1,\"logo\":" + Ref(logo) + "}");
        var registry = new Registry();
        registry.Config["BrandDisplayName"] = "Contoso IT";
        var before = Load(registry, files).Branding;
        var after = Load(registry, files).Branding;
        Assert.Equal(before.Logo.Sha256, after.Logo.Sha256);
        Assert.Equal("Contoso IT", after.DisplayName);

        // A rollout with its own kit adds the new image, replaces brand.json and removes the old image.
        var newLogo = files.Image(Install, "logo", Png(200, 80, seed: 13));
        files.Json(Install, "{\"schema\":1,\"logo\":" + Ref(newLogo) + "}");
        files.Content.Remove(Path.Combine(Install, logo));
        var replaced = Load(registry, files).Branding;
        Assert.Equal(Path.Combine(Install, newLogo), replaced.Logo.Path);
    }

    [Fact]
    public void The_support_text_and_link_keep_their_place_in_the_status()
    {
        var files = new Files();
        files.Json(Managed, "{\"schema\":1,\"issuedAt\":1797163200,\"support\":{\"text\":\"Contoso IT Service Desk\",\"url\":\"https://support.contoso.example\"}}");
        var registry = new Registry();
        registry.Config["SupportText"] = "Installed text";
        var config = ConfigLoader.Load(registry, new BrandingLoader(files));
        Assert.Equal("Contoso IT Service Desk", config.SupportText);
        Assert.Equal("https://support.contoso.example", config.SupportUrl);
        Assert.Equal("Contoso IT Service Desk", config.Branding.SupportText);
    }

    [Fact]
    public void The_png_header_reader_never_reads_past_the_bytes()
    {
        Assert.Null(BrandPng.Read(null));
        Assert.Null(BrandPng.Read(new byte[10]));
        var png = Png(64, 64, colourType: 3);
        Assert.False(BrandPng.Read(png).Transparent);
        // A chunk length that points far beyond the end stops the walk.
        var cut = png.Take(33).Concat(new byte[] { 0x7F, 0xFF, 0xFF, 0xFF, (byte)'t', (byte)'E', (byte)'X', (byte)'t' }).ToArray();
        Assert.False(BrandPng.Read(cut).Transparent);
        var withTrns = png.Take(33).Concat(new byte[] { 0, 0, 0, 1, (byte)'t', (byte)'R', (byte)'N', (byte)'S', 0, 0, 0, 0, 0 }).ToArray();
        Assert.True(BrandPng.Read(withTrns).Transparent);
    }
}
