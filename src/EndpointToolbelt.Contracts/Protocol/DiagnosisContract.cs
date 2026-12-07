using System;
using System.Text.RegularExpressions;

namespace EndpointToolbelt.Protocol;

public static class DiagnosisContract
{
    public const string SchemaVersion = "1.1";
    public const string RulesVersion = "1";
    public const int MaxDiagnosisBytes = 256 * 1024;
    public const int MaxEvidenceBytes = 128 * 1024;
    public const int MaxPackageBytes = 4 * 1024 * 1024;
    public const int MaxPageEvents = 100;

    public static bool SupportsSchema(string version) =>
        version != null && Regex.IsMatch(version, @"\A1\.[0-9]+\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
}
