using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using EndpointToolbelt.Protocol;

namespace EndpointToolbelt.Engine.Support;

internal static class DiagnosisSnapshot
{
    internal static void Write(Stream destination, DiagnosisAnalysis snapshot)
    {
        var serializer = new DataContractJsonSerializer(typeof(DiagnosisAnalysis),
            new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
        // Keep the newest events when an offline snapshot exceeds the package budget.
        snapshot.Events = snapshot.Events.OrderBy(e => e.Utc, StringComparer.Ordinal).ThenBy(e => e.SourceOrder).ToList();
        using var buffer = new MemoryStream();
        while (true)
        {
            buffer.SetLength(0);
            serializer.WriteObject(buffer, snapshot);
            if (buffer.Length <= DiagnosisContract.MaxPackageBytes) break;
            if (snapshot.Events.Count > 0)
            {
                var drop = Math.Max(1, snapshot.Events.Count / 4);
                snapshot.Events.RemoveRange(0, drop);
                snapshot.Header.EventsTruncated += drop;
            }
            else if (snapshot.Issues.Count > 0)
            {
                var drop = Math.Max(1, snapshot.Issues.Count / 4);
                snapshot.Issues.RemoveRange(snapshot.Issues.Count - drop, drop);
                snapshot.Header.IssuesTruncated += drop;
            }
            else throw new InvalidDataException("Diagnosis header and coverage exceed the package limit.");
        }
        buffer.Position = 0;
        buffer.CopyTo(destination);
    }
}
