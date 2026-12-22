using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.Platform;
using Xunit;

namespace EndpointToolbelt.Tests;

public class LogSourcesTests
{
    [Fact]
    public void An_issue_known_by_its_title_says_it_once_and_a_named_one_keeps_its_name()
    {
        var sync = new EndpointToolbelt.Protocol.DiagnosisIssue { Type = "mdmSync", State = "lastFailedStateUnknown", Title = "The device management sync failed." };
        Assert.Equal("MDM sync: FAILED, STATE NOW UNKNOWN. The device management sync failed.", LogSources.IssueLine(sync));
        var app = new EndpointToolbelt.Protocol.DiagnosisIssue { Type = "win32Install", State = "failing", Title = "The install failed.", Name = "Contoso Agent" };
        Assert.Equal("Contoso Agent: FAILING. Win32 app install: The install failed.", LogSources.IssueLine(app));
    }

    [Fact]
    public void An_event_becomes_one_entry_with_its_fields_under_it()
    {
        var ev = new EventText
        {
            Provider = "Microsoft-Windows-DeviceManagement-Enterprise-Diagnostics-Provider",
            Channel = PackageCards.AdminChannel,
            Id = 404,
            Level = 2,
            RecordId = 77,
            TimeCreatedUtc = new DateTime(2026, 12, 18, 9, 15, 4, DateTimeKind.Utc),
            Fields = new List<KeyValuePair<string, string>> { new("Message", "(null)"), new("CSPURI", "./Device/Vendor/MSFT/Policy/Config/Contoso/Setting"), new("HRESULT", "0x82B00006") },
        };
        var entry = LogSources.FromEvents(new[] { ev }).Single();
        Assert.Equal(LogKind.Error, entry.Kind);
        Assert.Equal("Event 404", entry.Id);
        Assert.Equal("DeviceManagement-Enterprise-Diagnostics-Provider", entry.Component);
        Assert.Equal("CSPURI: ./Device/Vendor/MSFT/Policy/Config/Contoso/Setting; HRESULT: 0x82B00006", entry.Message);
        Assert.Contains("Record 77 in " + PackageCards.AdminChannel, entry.Details);
        Assert.Equal("this PC's time zone", entry.Zone);
        Assert.Equal(new DateTime(2026, 12, 18, 9, 15, 4, DateTimeKind.Utc).ToLocalTime().ToString("HH:mm:ss"), entry.Time);
    }

    [Fact]
    public void A_package_shows_its_cards_then_its_files_which_open()
    {
        var package = new PackageInventoryResult
        {
            Cards = PackageCards.Evaluate(new PackageEvidence()),
            Items = new[] { new PackageItem { Path = "MDMDiagnostics.zip/MDMDiagReport.xml", Length = 2048, Format = "XML" } },
            Notes = new[] { "A note." },
        };
        var entries = LogSources.FromPackage(package);
        Assert.Equal(4, entries.Count(e => e.Component == "Package check"));
        Assert.All(entries.Where(e => e.Component == "Package check"), e => Assert.Contains("NOT PROVEN", e.Message));
        // Without evidence there is nothing to do, so the row is information; only a warning or a problem stands out.
        Assert.All(entries.Where(e => e.Component == "Package check"), e => Assert.Equal(LogKind.Info, e.Kind));
        foreach (var (state, kind) in new[] { (CardState.Ok, LogKind.Ok), (CardState.NotPresent, LogKind.Info), (CardState.LeftOut, LogKind.Info), (CardState.Warning, LogKind.Warning), (CardState.Problem, LogKind.Error) })
        {
            Assert.Equal(kind, LogSources.FromPackage(new PackageInventoryResult { Cards = new[] { new AreaCard { Area = "Sync", State = state } } })[0].Kind);
        }
        var file = entries.Last();
        Assert.Equal("MDMDiagnostics.zip/MDMDiagReport.xml", file.Opens);
        Assert.Equal("MDMDiagnostics.zip/MDMDiagReport.xml  (2 KB)", file.Message);
        Assert.Contains(entries, e => e.Kind == LogKind.Marker);
    }

    [Fact]
    public void A_file_in_the_inner_mdm_package_is_read_by_its_listed_path()
    {
        static byte[] Zip(string name, byte[] data)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var output = zip.CreateEntry(name).Open();
                output.Write(data, 0, data.Length);
            }
            return stream.ToArray();
        }
        var path = Path.Combine(Path.GetTempPath(), "tb-sources-" + Guid.NewGuid().ToString("N") + ".zip");
        File.WriteAllBytes(path, Zip("MDMDiagnostics.zip", Zip("notes.txt", Encoding.UTF8.GetBytes("line one\r\nline two"))));
        try
        {
            Assert.Equal(new[] { "line one", "line two" }, LogSources.Lines(LogSources.ReadFromPackage(path, "MDMDiagnostics.zip/notes.txt")).ToArray());
            Assert.Null(LogSources.ReadFromPackage(path, "missing.txt"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
