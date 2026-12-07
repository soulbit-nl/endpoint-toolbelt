using System;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using EndpointToolbelt.Platform;
using EndpointToolbelt.Protocol;

namespace EndpointToolbelt.Service.Pipe;

internal static class DiagnosisReferences
{
    internal static bool Available(DiagnosisEvent item)
    {
        var source = item.SourceRef;
        if (item.Source == "appState") return true;
        try
        {
            if (item.Source == "imeLog")
            {
                if (!DiagnosisParameters.IsImeFileName(source.Name)) return false;
                var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "Microsoft", "IntuneManagementExtension", "Logs");
                using var stream = NativeFile.OpenReadNoFollow(Path.Combine(folder, source.Name), out var created);
                return created.ToString("o", CultureInfo.InvariantCulture) == source.CreationUtc && stream.Length >= source.Length;
            }
            const string channel = "Microsoft-Windows-DeviceManagement-Enterprise-Diagnostics-Provider/Admin";
            if (item.Source != "mdmAdminLog" || (source.Channel != channel && source.Channel != "Microsoft-Windows-DeviceManagement-Enterprise-Diagnostics-Provider/Sync") || !source.RecordId.HasValue) return false;
            var query = new EventLogQuery(source.Channel, PathType.LogName,
                "*[System[EventRecordID=" + source.RecordId.Value.ToString(CultureInfo.InvariantCulture) + "]]");
            using var reader = new EventLogReader(query);
            using var record = reader.ReadEvent();
            return record?.RecordId == source.RecordId && record?.TimeCreated?.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) == source.Generation;
        }
        catch (Exception) { return false; }
    }
}
