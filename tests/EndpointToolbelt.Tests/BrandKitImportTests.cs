using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using EndpointToolbelt.Protocol;
using EndpointToolbelt.Service.Configuration;
using Xunit;

namespace EndpointToolbelt.Tests;

public sealed class BrandKitImportTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "contoso-brandkit-" + Guid.NewGuid().ToString("N"));
    private readonly string _branding;
    private readonly string _source;
    private readonly Disk _disk;

    public BrandKitImportTests()
    {
        _branding = Path.Combine(_temp, "EndpointToolbelt", "Branding");
        _source = Path.Combine(_temp, "rollout");
        Directory.CreateDirectory(_temp);
        Directory.CreateDirectory(_source);
        _disk = new Disk(_branding);
    }

    public void Dispose()
    {
        try { Directory.Delete(_temp, true); } catch (IOException) { }
    }

    /// <summary>Real files in a temporary folder; the folder and file checks of the machine are left out here.</summary>
    private sealed class Disk : IBrandFiles
    {
        public Disk(string branding) { BrandingFolder = branding; }

        public string BrandingFolder { get; }
        public HashSet<string> Refused { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string CheckFolder(string path) => Refused.Contains(path) ? "writable by other principals" : Directory.Exists(path) ? null : "missing";

        public byte[] Read(string path, long maxBytes, out string problem)
        {
            problem = null;
            if (!File.Exists(path)) { problem = "missing"; return null; }
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length > maxBytes) { problem = "larger than " + maxBytes + " bytes"; return null; }
            return bytes;
        }
    }

    private sealed class NoRegistry : IRegistryReader
    {
        public object GetValue(string subKey, string name) => null;
    }

    private static byte[] Png(int width, int height, int seed)
    {
        var bytes = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' };
        foreach (var value in new[] { width, height }) { bytes.AddRange(new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value }); }
        bytes.AddRange(new byte[] { 8, 6, 0, 0, 0, (byte)seed, 0, 0, 0 });
        return bytes.ToArray();
    }

    private string Install => Path.Combine(_branding, "Install");

    private string Run(BrandKitImport.Sources sources) => BrandKitImport.Run(sources, _branding, _disk, f => Directory.CreateDirectory(f));

    private BrandingInfo Read() => new BrandingLoader(_disk).Load(new NoRegistry(), new List<string>());

    [Fact]
    public void A_kit_with_plain_names_becomes_a_content_addressed_install_kit()
    {
        File.WriteAllBytes(Path.Combine(_source, "logo.png"), Png(200, 80, 1));
        File.WriteAllBytes(Path.Combine(_source, "pixel.png"), Png(128, 128, 2));
        File.WriteAllBytes(Path.Combine(_source, "pixel-done.png"), Png(128, 128, 3));
        File.WriteAllText(Path.Combine(_source, "brand.json"),
            "{\"schema\":1,\"displayName\":\"Contoso IT\",\"logo\":{\"file\":\"logo.png\"},\"mascot\":{\"mode\":\"custom\",\"name\":\"Pixel\",\"images\":{\"idle\":{\"file\":\"pixel.png\"},\"done\":{\"file\":\"pixel-done.png\"}}},"
            + "\"support\":{\"links\":[{\"label\":\"Portal\",\"url\":\"https://portal.contoso.example\"}]},\"future\":[1,true,null,\"x\\\"y\"]}", new UTF8Encoding(false));

        Assert.Null(Run(new BrandKitImport.Sources { KitFolder = _source }));

        var names = Directory.GetFiles(Install).Select(Path.GetFileName).OrderBy(n => n).ToList();
        Assert.Equal(4, names.Count);
        Assert.Contains("brand.json", names);
        Assert.All(names.Where(n => n != "brand.json"), n => Assert.Matches("^(logo|mascot)-[0-9a-f]{64}\\.png$", n));
        var b = Read();
        Assert.Equal("Contoso IT", b.DisplayName);
        Assert.NotNull(b.Logo);
        Assert.Equal("custom", b.MascotMode);
        Assert.Equal("Pixel", b.MascotName);
        Assert.Equal(new[] { "done", "idle" }, b.MascotImages.Select(i => i.Mood).OrderBy(m => m, StringComparer.Ordinal));
        Assert.Equal("Portal", Assert.Single(b.SupportLinks).Label);
        Assert.All(b.Sources.Where(s => s.StartsWith("displayName", StringComparison.Ordinal)), s => Assert.EndsWith("=installation", s));
    }

    [Fact]
    public void A_logo_and_mascot_passed_on_their_own_override_the_kit()
    {
        File.WriteAllBytes(Path.Combine(_source, "brand-logo.png"), Png(300, 100, 3));
        File.WriteAllBytes(Path.Combine(_source, "bit.png"), Png(256, 256, 4));
        File.WriteAllBytes(Path.Combine(_source, "bit-error.png"), Png(256, 256, 5));

        Assert.Null(Run(new BrandKitImport.Sources
        {
            LogoPath = Path.Combine(_source, "brand-logo.png"),
            MascotPath = Path.Combine(_source, "bit.png"),
            MascotName = "Bitsy",
        }));

        var b = Read();
        Assert.NotNull(b.Logo);
        Assert.Equal("custom", b.MascotMode);
        Assert.Equal(new[] { "idle", "error" }, b.MascotImages.Select(i => i.Mood));
        Assert.Equal("Bitsy", b.MascotName);
    }

    [Fact]
    public void A_new_rollout_replaces_the_kit_and_removes_images_it_no_longer_names()
    {
        File.WriteAllBytes(Path.Combine(_source, "a.png"), Png(100, 50, 6));
        Assert.Null(Run(new BrandKitImport.Sources { LogoPath = Path.Combine(_source, "a.png") }));
        var first = Read().Logo.Path;

        File.WriteAllBytes(Path.Combine(_source, "b.png"), Png(100, 50, 7));
        Assert.Null(Run(new BrandKitImport.Sources { LogoPath = Path.Combine(_source, "b.png") }));
        var second = Read().Logo.Path;

        Assert.NotEqual(first, second);
        Assert.False(File.Exists(first));
        Assert.True(File.Exists(second));
        Assert.DoesNotContain(Directory.GetFiles(Install), f => f.EndsWith(".new", StringComparison.Ordinal));

        // A rollout with branding but no kit, logo or mascot removes the kit; the Config values carry the rest.
        Assert.Null(Run(new BrandKitImport.Sources()));
        Assert.Empty(Directory.GetFiles(Install));
        Assert.Null(Read().Logo);
    }

    [Fact]
    public void A_kit_that_cannot_be_used_leaves_the_old_one()
    {
        File.WriteAllBytes(Path.Combine(_source, "a.png"), Png(100, 50, 8));
        Assert.Null(Run(new BrandKitImport.Sources { LogoPath = Path.Combine(_source, "a.png") }));
        var kept = Read().Logo.Sha256;

        File.WriteAllText(Path.Combine(_source, "brand.json"), "{\"schema\":1,\"logo\":{\"file\":\"../a.png\"}}");
        Assert.Contains("file name", Run(new BrandKitImport.Sources { KitFolder = _source }));
        File.WriteAllText(Path.Combine(_source, "brand.json"), "{\"schema\":1,\"logo\":{\"file\":\"a.png\",\"sha256\":\"" + new string('0', 64) + "\"}}");
        Assert.Contains("sha256", Run(new BrandKitImport.Sources { KitFolder = _source }));
        var filler = new string('x', BrandingLoader.MaxKitJsonBytes - 80);
        File.WriteAllText(Path.Combine(_source, "brand.json"), "{\"schema\":1,\"logo\":{\"file\":\"a.png\"},\"future\":\"" + filler + "\"}");
        Assert.True(new FileInfo(Path.Combine(_source, "brand.json")).Length <= BrandingLoader.MaxKitJsonBytes);
        Assert.Contains("larger than", Run(new BrandKitImport.Sources { KitFolder = _source }));
        File.WriteAllText(Path.Combine(_source, "brand.json"), "{\"schema\":1,\"issuedAt\":0,\"displayName\":\"Contoso IT\"}");
        Assert.Contains("issuedAt", Run(new BrandKitImport.Sources { KitFolder = _source }));
        File.WriteAllText(Path.Combine(_source, "brand.json"), "{\"schema\":2}");
        Assert.Contains("schema 1", Run(new BrandKitImport.Sources { KitFolder = _source }));
        File.WriteAllBytes(Path.Combine(_source, "wide.png"), Png(2000, 50, 9));
        Assert.Contains("1024", Run(new BrandKitImport.Sources { LogoPath = Path.Combine(_source, "wide.png") }));

        Assert.Equal(kept, Read().Logo.Sha256);
    }

    [Fact]
    public void Only_an_administrator_or_system_can_ask_the_installer_to_replace_branding()
    {
        var wix = System.Xml.Linq.XNamespace.Get("http://wixtoolset.org/schemas/v4/wxs");
        var config = System.Xml.Linq.XDocument.Load(Path.Combine(EngineHarness.RepositoryRoot(), "installer", "Config.wxs"));
        var actions = config.Descendants(wix + "SetProperty").ToDictionary(a => (string)a.Attribute("Action"));

        // The request to replace branding is not Secure, as the branding values are not: a standard
        // user's elevated repair cannot pass it to the elevated part.
        Assert.DoesNotContain(System.Xml.Linq.XDocument.Load(Path.Combine(EngineHarness.RepositoryRoot(), "installer", "Package.wxs")).Descendants().Concat(config.Descendants()),
            e => ((string)e.Attribute("Id") == "ETBBRANDNEW" && e.Name == wix + "Property" && e.Attribute("Secure") != null)
                 || ((string)e.Attribute("Id") == "SecureCustomProperties" && ((string)e.Attribute("Value") ?? string.Empty).Contains("ETBBRANDNEW")));
        foreach (var name in new[] { "SUPPORTTEXT", "SUPPORTURL", "BRANDDISPLAYNAME", "BRANDPRIMARYCOLOR", "BRANDACCENTCOLOR", "SUPPORTPHONE", "SUPPORTEMAIL" })
        {
            Assert.Null(config.Descendants(wix + "Property").Single(p => (string)p.Attribute("Id") == name).Attribute("Secure"));
        }
        Assert.Equal("AppSearch", (string)actions["SetBrandingNew"].Attribute("Before"));
    }

    [Fact]
    public void A_folder_someone_else_can_change_is_never_written_to()
    {
        Directory.CreateDirectory(Install);
        _disk.Refused.Add(Install);
        File.WriteAllBytes(Path.Combine(_source, "a.png"), Png(100, 50, 10));
        Assert.Contains("is not written to", Run(new BrandKitImport.Sources { LogoPath = Path.Combine(_source, "a.png") }));
        Assert.Empty(Directory.GetFiles(Install));
    }

    [Fact]
    public void Uninstall_removes_the_install_kit_and_leaves_the_managed_one()
    {
        File.WriteAllBytes(Path.Combine(_source, "a.png"), Png(100, 50, 11));
        Assert.Null(Run(new BrandKitImport.Sources { LogoPath = Path.Combine(_source, "a.png") }));
        var managed = Path.Combine(_branding, "Managed");
        Directory.CreateDirectory(managed);
        File.WriteAllText(Path.Combine(managed, "brand.json"), "{\"schema\":1,\"issuedAt\":1797163200}");

        Assert.Null(BrandKitImport.RemoveInstallKit(_branding, _disk));

        Assert.False(Directory.Exists(Install));
        Assert.True(File.Exists(Path.Combine(managed, "brand.json")));
    }

    [Fact]
    public void Written_json_escapes_quotes_controls_and_bidirectional_characters()
    {
        var root = BrandingLoader.ParseRoot(Encoding.UTF8.GetBytes("{\"a\":\"q\\\"\\\\\\u0001\\u202e\",\"n\":-1.5e3,\"b\":false,\"z\":null,\"l\":[]}"), out var error);
        Assert.Null(error);
        var text = BrandKitImport.JsonText(root);
        Assert.Equal("{\"a\":\"q\\\"\\\\\\u0001\\u202e\",\"n\":-1.5e3,\"b\":false,\"z\":null,\"l\":[]}", text);
    }
}
