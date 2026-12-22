using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using EndpointToolbelt.App.Core;
using Xunit;

namespace EndpointToolbelt.Tests;

public class SafeZipReaderTests
{
    private static byte[] Zip(params (string Name, byte[] Data)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                using var output = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                output.Write(data, 0, data.Length);
            }
        }
        return stream.ToArray();
    }

    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public void Entries_are_listed_and_read_by_path_or_name()
    {
        using var reader = SafeZipReader.Open(Zip(("logs/agent.log", Text("hello")), ("dsregcmd_status.txt", Text("AzureAdJoined : YES"))));
        Assert.Equal(2, reader.Entries.Count);
        Assert.Equal("hello", Encoding.UTF8.GetString(reader.ReadBytes(reader.Find("agent.log"))));
        Assert.NotNull(reader.Find(@"logs\agent.log"));
        Assert.Null(reader.Find("other.log"));
        Assert.Equal(5, reader.BytesRead);
    }

    [Theory]
    [InlineData("../outside.txt", "leaves the package")]
    [InlineData("logs/../../outside.txt", "leaves the package")]
    [InlineData("/rooted.txt", "rooted")]
    [InlineData("C:/rooted.txt", "rooted")]
    public void Names_that_leave_the_package_are_refused_and_not_read(string name, string reason)
    {
        using var reader = SafeZipReader.Open(Zip((name, Text("x"))));
        var entry = reader.Entries.Single();
        Assert.Contains(reason, entry.Refused);
        Assert.Null(reader.ReadBytes(entry));
    }

    [Fact]
    public void A_large_entry_that_packs_too_well_is_refused()
    {
        using var reader = SafeZipReader.Open(Zip(("bomb.log", new byte[SafeZipReader.RatioFloor + 1024])));
        Assert.Contains("times its packed size", reader.Entries.Single().Refused);
    }

    [Fact]
    public void A_small_repetitive_log_is_read()
    {
        using var reader = SafeZipReader.Open(Zip(("small.log", new byte[1024 * 1024])));
        Assert.Empty(reader.Entries.Single().Refused);
    }

    [Fact]
    public void Only_the_first_entries_are_listed()
    {
        var entries = Enumerable.Range(0, SafeZipReader.MaxEntries + 1).Select(i => ("f" + i + ".txt", Text("x"))).ToArray();
        using var reader = SafeZipReader.Open(Zip(entries));
        Assert.Equal(SafeZipReader.MaxEntries, reader.Entries.Count);
        Assert.True(reader.Truncated);
    }

    [Fact]
    public void A_read_stops_at_its_limit_whatever_the_package_declares()
    {
        using var reader = SafeZipReader.Open(Zip(("big.log", Text(new string('a', 5000)))));
        Assert.Equal(100, reader.ReadBytes(reader.Entries.Single(), 100).Length);
    }

    [Fact]
    public void A_package_inside_a_package_is_read_from_memory()
    {
        var inner = Zip(("MDMDiagReport.xml", Text("<MDMEnterpriseDiagnosticsReport/>")));
        using var outer = SafeZipReader.Open(Zip(("MDMDiagnostics.zip", inner)));
        using var reader = SafeZipReader.Open(outer.ReadBytes(outer.Find("MDMDiagnostics.zip")));
        Assert.Equal("MDMDiagReport.xml", reader.Entries.Single().Name);
    }

    [Fact]
    public void Only_an_event_log_is_written_to_disk_under_a_name_of_its_own_and_removed_after()
    {
        var evtx = new byte[64];
        Encoding.ASCII.GetBytes("ElfFile\0").CopyTo(evtx, 0);
        using var reader = SafeZipReader.Open(Zip(("..evil\\Admin.evtx", evtx), ("notes.txt", Text("not an event log"))));
        string folderPath;
        using (var folder = TempFolder.Create())
        {
            folderPath = folder.Path;
            var path = reader.ExtractEventLog(reader.Find("..evil\\Admin.evtx") ?? reader.Entries[0], folder, EvtxFileReader.MaxFileBytes);
            Assert.NotNull(path);
            Assert.Equal(folder.Path, Path.GetDirectoryName(path));
            Assert.Equal("entry1.evtx", Path.GetFileName(path));
            Assert.Null(reader.ExtractEventLog(reader.Find("notes.txt"), folder, EvtxFileReader.MaxFileBytes));
        }
        Assert.False(Directory.Exists(folderPath));
    }

    [Fact]
    public void An_event_log_is_known_by_its_signature_and_size()
    {
        var head = Encoding.ASCII.GetBytes("ElfFile\0");
        Assert.True(EvtxFileReader.HasSignature(head));
        Assert.Empty(EvtxFileReader.Refusal(1024, head));
        Assert.Contains("larger than", EvtxFileReader.Refusal(EvtxFileReader.MaxFileBytes + 1, head));
        Assert.Contains("not a saved event log", EvtxFileReader.Refusal(1024, Encoding.ASCII.GetBytes("PK\u0003\u0004xxxx")));
    }

    [Fact]
    public void Clashing_names_streams_and_links_are_refused()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in new[] { "logs/agent.log", "LOGS/agent.log.", "notes.txt:hidden", "link" })
            {
                var entry = zip.CreateEntry(name);
                if (name == "link") { entry.ExternalAttributes = unchecked((int)(0xA1FFu << 16)); }
                using var output = entry.Open();
                output.Write(new byte[] { 1 }, 0, 1);
            }
        }
        using var reader = SafeZipReader.Open(stream.ToArray());
        Assert.Equal(string.Empty, reader.Entries[0].Refused);
        Assert.Contains("same name", reader.Entries[1].Refused);
        Assert.Contains("cannot have", reader.Entries[2].Refused);
        Assert.Contains("link", reader.Entries[3].Refused);
    }

    [Fact]
    public void A_package_inside_a_package_shares_its_budget()
    {
        var inner = Zip(("a.log", Text("inner")));
        using var outer = SafeZipReader.Open(Zip(("MDMDiagnostics.zip", inner), ("b.log", Text("outer"))));
        var bytes = outer.ReadBytes(outer.Find("MDMDiagnostics.zip"));
        using var nested = outer.OpenInner(bytes);
        nested.ReadBytes(nested.Find("a.log"));
        Assert.Equal(bytes.Length + 5, outer.BytesRead);
        Assert.Equal(outer.BytesRead, nested.BytesRead);
    }

    [Fact]
    public void A_package_that_declares_too_many_entries_is_not_opened()
    {
        var entries = Enumerable.Range(0, SafeZipReader.MaxDeclaredEntries + 1).Select(i => ("f" + i + ".txt", Array.Empty<byte>())).ToArray();
        Assert.Throws<InvalidDataException>(() => SafeZipReader.Open(Zip(entries)));
        Assert.Throws<InvalidDataException>(() => SafeZipReader.Open(Text("not a zip at all")));
    }

    [Fact]
    public void The_temporary_folder_deletes_only_its_own_files()
    {
        var root = Path.Combine(Path.GetTempPath(), "tb-zip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string folderPath;
            using (var folder = TempFolder.Create(root))
            {
                folderPath = folder.Path;
                Assert.Null(folder.WriteEventLog(_ => false));
                Assert.Empty(Directory.GetFiles(folderPath));
                folder.WriteEventLog(new byte[] { 1 });
                File.WriteAllText(Path.Combine(folderPath, "other.txt"), "not ours");
            }
            Assert.Equal(new[] { "other.txt" }, Directory.GetFiles(folderPath).Select(Path.GetFileName));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
