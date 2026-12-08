using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;

namespace EndpointToolbelt.Protocol;

/// <summary>
/// The closed list of area ids a diagnosis may carry. A reader may rely on it: adding an id is a
/// minor schema change, removing or renaming one a major change.
/// </summary>
public static class DiagnosisAreaIds
{
    /// <summary>How the device is joined: Microsoft Entra joined, hybrid joined, domain only or not joined.</summary>
    public const string Join = "join";

    /// <summary>The Intune Management Extension service: running, stopped or not installed.</summary>
    public const string ImeService = "imeService";

    /// <summary>The Intune MDM device certificate and the days it has left.</summary>
    public const string MdmCertificate = "mdmCertificate";

    /// <summary>The last successful MDM sync session and its age.</summary>
    public const string LastSync = "lastSync";

    /// <summary>BitLocker on the operating system volume.</summary>
    public const string BitLocker = "bitLocker";

    /// <summary>The TPM.</summary>
    public const string Tpm = "tpm";

    /// <summary>UEFI Secure Boot.</summary>
    public const string SecureBoot = "secureBoot";

    /// <summary>Windows Firewall, per profile.</summary>
    public const string Firewall = "firewall";

    /// <summary>The clock against its Windows Time source.</summary>
    public const string Clock = "clock";

    /// <summary>Free space on the system drive.</summary>
    public const string FreeSpace = "freeSpace";

    /// <summary>A restart Windows servicing or a repair of this product waits for.</summary>
    public const string RestartPending = "restartPending";

    /// <summary>The user's single sign-on token (PRT); read in the user's context.</summary>
    public const string SignInToken = "signInToken";

    /// <summary>Windows Hello for Business for the user; read in the user's context.</summary>
    public const string WindowsHello = "windowsHello";

    /// <summary>The device management connection through the user's route; read in the user's context.</summary>
    public const string Connectivity = "connectivity";

    public static readonly IReadOnlyList<string> All = new[]
    {
        Join, ImeService, MdmCertificate, LastSync, BitLocker, Tpm, SecureBoot, Firewall, Clock, FreeSpace, RestartPending,
        SignInToken, WindowsHello, Connectivity,
    };
}

/// <summary>The closed list of area verdicts. Adding a value is a minor schema change.</summary>
public static class DiagnosisVerdicts
{
    /// <summary>The area is as expected.</summary>
    public const string Ok = "ok";

    /// <summary>Needs attention: not as expected, not yet a fault.</summary>
    public const string Warning = "warning";

    /// <summary>A fault that stops management or sign-in from working as intended.</summary>
    public const string Problem = "problem";

    /// <summary>The source was read, and what it said allows no verdict.</summary>
    public const string Unknown = "unknown";

    /// <summary>The source was not read here: it could not be collected, or another context reads it.</summary>
    public const string NotCollected = "notCollected";

    public static readonly IReadOnlyList<string> All = new[] { Ok, Warning, Problem, Unknown, NotCollected };
}

/// <summary>The closed list of issue types. Adding a type is a minor schema change.</summary>
public static class DiagnosisIssueTypes
{
    public const string Win32Install = "win32Install";
    public const string Win32Removal = "win32Removal";
    public const string Win32Detection = "win32Detection";
    public const string ImeCheckIn = "imeCheckIn";
    public const string MdmSync = "mdmSync";
    public const string ConfigurationSetting = "configurationSetting";
    public const string MsiInstall = "msiInstall";
    public const string MsixInstall = "msixInstall";
    public const string Remediation = "remediation";
    public const string Esp = "esp";

    public static readonly IReadOnlyList<string> All = new[]
    {
        Win32Install, Win32Removal, Win32Detection, ImeCheckIn, MdmSync, ConfigurationSetting, MsiInstall, MsixInstall, Remediation, Esp,
    };
}

/// <summary>The closed list of issue states. Adding a state is a minor schema change.</summary>
public static class DiagnosisIssueStates
{
    /// <summary>The subject's last state is a failure that still holds (a state table says so now).</summary>
    public const string Failing = "failing";

    /// <summary>A failure was seen, and no later observation says whether it still holds.</summary>
    public const string LastFailedStateUnknown = "lastFailedStateUnknown";

    /// <summary>A step was taken and its effect is not yet observed.</summary>
    public const string Waiting = "waiting";

    /// <summary>The subject was still being worked on when it was read.</summary>
    public const string InProgress = "inProgress";

    /// <summary>A later confirmed observation shows the wanted state.</summary>
    public const string Resolved = "resolved";

    /// <summary>The wanted state was confirmed after a step from this issue.</summary>
    public const string ResolvedAfterStep = "resolvedAfterStep";

    public static readonly IReadOnlyList<string> All = new[] { Failing, LastFailedStateUnknown, Waiting, InProgress, Resolved, ResolvedAfterStep };
}

/// <summary>The closed list of detection rule kinds (schema 1.2). Adding a kind is a minor schema change.</summary>
public static class DiagnosisDetectionRuleKinds
{
    public const string Registry = "registry";
    public const string File = "file";
    public const string Msi = "msi";
    public const string Script = "script";

    /// <summary>A rule type this version does not know.</summary>
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All = new[] { Registry, File, Msi, Script, Other };
}

/// <summary>The closed list of detection rule results (schema 1.2). Adding a result is a minor schema change.</summary>
public static class DiagnosisDetectionRuleResults
{
    public const string Pass = "pass";
    public const string Fail = "fail";
    public const string NotChecked = "notChecked";

    public static readonly IReadOnlyList<string> All = new[] { Pass, Fail, NotChecked };
}

/// <summary>The bounds of an issue's detection rules, and the cleaning they go through.</summary>
public static class DiagnosisDetectionRuleBounds
{
    public const int MaxRules = 10;
    public const int MaxNearMisses = 5;
    public const int MaxText = DiagnosisAreaBounds.MaxText;

    /// <summary>
    /// The rules within bounds: at most <see cref="MaxRules"/>, kinds and results from the closed
    /// lists (an unknown kind becomes other, a rule with an unknown result or an index outside 1 to
    /// <see cref="MaxRules"/> is left out), every text
    /// cleaned and cut to <see cref="MaxText"/> characters; null when none is left.
    /// </summary>
    public static List<DiagnosisDetectionRule> Clean(IEnumerable<DiagnosisDetectionRule> rules)
    {
        var clean = new List<DiagnosisDetectionRule>();
        foreach (var rule in rules ?? Array.Empty<DiagnosisDetectionRule>())
        {
            if (clean.Count >= MaxRules) break;
            if (rule == null || rule.Index < 1 || rule.Index > MaxRules || !Contains(DiagnosisDetectionRuleResults.All, rule.Result)) continue;
            var near = new List<string>();
            foreach (var name in rule.NearMisses ?? new List<string>())
            {
                if (near.Count >= MaxNearMisses) break;
                var text = DiagnosisAreaBounds.Clean(name);
                if (text.Length > 0) near.Add(text);
            }
            clean.Add(new DiagnosisDetectionRule
            {
                Index = rule.Index,
                Kind = Contains(DiagnosisDetectionRuleKinds.All, rule.Kind) ? rule.Kind : DiagnosisDetectionRuleKinds.Other,
                What = DiagnosisAreaBounds.Clean(rule.What),
                Result = rule.Result,
                Found = DiagnosisAreaBounds.Clean(rule.Found),
                NearMisses = near,
            });
        }
        return clean.Count == 0 ? null : clean;
    }

    private static bool Contains(IReadOnlyList<string> list, string value)
    {
        foreach (var item in list) { if (string.Equals(item, value, StringComparison.Ordinal)) return true; }
        return false;
    }
}

/// <summary>The kinds of a next step. Adding a kind is a minor schema change.</summary>
public static class DiagnosisNextKinds
{
    public const string None = "none";
    public const string Action = "action";
    public const string Wait = "wait";
    public const string HandOver = "handOver";

    /// <summary>A step only IT support can take, said in <see cref="DiagnosisNext.Text"/> (schema 1.1).</summary>
    public const string Support = "support";

    public static readonly IReadOnlyList<string> All = new[] { None, Action, Wait, HandOver, Support };
}

/// <summary>The bounds of an area, and the cleaning every text of an area goes through.</summary>
public static class DiagnosisAreaBounds
{
    public const int MaxEvidence = 8;
    public const int MaxText = 300;

    /// <summary>The text without control characters, trimmed and cut to <see cref="MaxText"/> characters; "" for null.</summary>
    public static string Clean(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var text = new StringBuilder(Math.Min(value.Length, MaxText));
        foreach (var ch in value)
        {
            if (text.Length >= MaxText) break;
            // Control characters (also tabs and line breaks) and lone surrogate halves are left out.
            if (char.IsControl(ch) || char.IsSurrogate(ch)) continue;
            text.Append(ch);
        }
        return text.ToString().Trim();
    }

    /// <summary>Applies the bounds to an area that may have been filled without <see cref="DiagnosisArea.With"/>.</summary>
    public static DiagnosisArea Bound(DiagnosisArea area)
    {
        if (area == null) return null;
        area.Area = Clean(area.Area);
        area.Verdict = Clean(area.Verdict);
        area.Summary = Clean(area.Summary);
        var evidence = new List<DiagnosisPart>();
        foreach (var part in area.Evidence ?? new List<DiagnosisPart>())
        {
            if (evidence.Count >= MaxEvidence) break;
            var value = Clean(part?.Value);
            if (value.Length > 0) evidence.Add(new DiagnosisPart { Kind = Clean(part.Kind), Value = value });
        }
        area.Evidence = evidence;
        area.Next ??= new DiagnosisNext();
        if (area.Next.Text != null) area.Next.Text = Clean(area.Next.Text);
        return area;
    }
}

/// <summary>
/// The verdict rules that the app's health view and the diagnosis share, so a threshold lives in
/// one place.
/// </summary>
public static class DiagnosisRules
{
    /// <summary>An MDM certificate with fewer days left than this is a problem (its renewal is failing).</summary>
    public const int CertificateProblemDays = 30;

    /// <summary>An MDM certificate with fewer days left than this needs attention.</summary>
    public const int CertificateCheckDays = 60;

    /// <summary>A clock this many seconds off needs attention.</summary>
    public const double ClockCheckSeconds = 60;

    /// <summary>A clock this many seconds off is a problem (sign-in fails beyond 5 minutes).</summary>
    public const double ClockProblemSeconds = 300;

    /// <summary>Less free space on the system drive than this (GB) is a problem.</summary>
    public const double FreeSpaceProblemGB = 5;

    /// <summary>Less free space on the system drive than this (GB) needs attention.</summary>
    public const double FreeSpaceCheckGB = 15;

    /// <summary>Whole days left on a certificate; negative once it expired.</summary>
    public static int DaysLeft(DateTime expiryUtc, DateTime nowUtc) => (int)Math.Floor((expiryUtc - nowUtc).TotalDays);

    /// <summary>The MDM certificate: expired or under 30 days a problem, under 60 days a warning.</summary>
    public static string Certificate(DateTime expiryUtc, DateTime nowUtc)
    {
        var days = DaysLeft(expiryUtc, nowUtc);
        return expiryUtc <= nowUtc || days < CertificateProblemDays ? DiagnosisVerdicts.Problem
            : days < CertificateCheckDays ? DiagnosisVerdicts.Warning : DiagnosisVerdicts.Ok;
    }

    /// <summary>The age of a sync or check-in: up to a day OK, up to a week a warning, older a problem.</summary>
    public static string Age(TimeSpan age) =>
        age.TotalHours <= 24 ? DiagnosisVerdicts.Ok : age.TotalDays <= 7 ? DiagnosisVerdicts.Warning : DiagnosisVerdicts.Problem;

    /// <summary>Free space on the system drive in GB: under 5 a problem, under 15 a warning.</summary>
    public static string FreeSpace(double gigabytes) =>
        gigabytes < FreeSpaceProblemGB ? DiagnosisVerdicts.Problem : gigabytes < FreeSpaceCheckGB ? DiagnosisVerdicts.Warning : DiagnosisVerdicts.Ok;

    /// <summary>The clock's offset to its source in seconds: under a minute OK, under 5 minutes a warning, more a problem.</summary>
    public static string ClockOffset(double seconds)
    {
        var abs = Math.Abs(seconds);
        return abs < ClockCheckSeconds ? DiagnosisVerdicts.Ok : abs < ClockProblemSeconds ? DiagnosisVerdicts.Warning : DiagnosisVerdicts.Problem;
    }

    /// <summary>A device setting token ("on", "off", "ready", ...): the wanted one OK, "unknown" or none unknown, any other a warning.</summary>
    public static string Setting(string token, string wanted) =>
        token == wanted ? DiagnosisVerdicts.Ok : token == null || token == "unknown" ? DiagnosisVerdicts.Unknown : DiagnosisVerdicts.Warning;

    /// <summary>
    /// The join type from dsregcmd's flags (YES or NO; empty when not shown): "entra", "hybrid",
    /// "registered", "domainOnly", "none", or "unknown" when none of them is shown.
    /// </summary>
    public static string Join(string azureAdJoined, string domainJoined, string workplaceJoined)
    {
        static bool Yes(string value) => string.Equals((value ?? "").Trim(), "YES", StringComparison.OrdinalIgnoreCase);
        static bool Known(string value) => !string.IsNullOrWhiteSpace(value);
        if (!Known(azureAdJoined) && !Known(domainJoined) && !Known(workplaceJoined)) return "unknown";
        if (Yes(azureAdJoined)) return Yes(domainJoined) ? "hybrid" : "entra";
        if (Yes(workplaceJoined)) return "registered";
        return Yes(domainJoined) ? "domainOnly" : "none";
    }

    private static readonly string[] DsregTimeFormats = { "yyyy-MM-dd HH:mm:ss.fff", "yyyy-MM-dd HH:mm:ss" };

    /// <summary>A dsregcmd time such as "2026-10-16 10:12:34.000 UTC"; null for anything else.</summary>
    public static DateTime? DsregUtc(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Trim();
        if (text.EndsWith(" UTC", StringComparison.OrdinalIgnoreCase)) text = text.Substring(0, text.Length - 4);
        return DateTime.TryParseExact(text, DsregTimeFormats, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc) ? utc : null;
    }

    /// <summary>An instant as the diagnosis writes it: ISO 8601 in UTC.</summary>
    public static string Utc(DateTime time) =>
        (time.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(time, DateTimeKind.Utc) : time.ToUniversalTime()).ToString("o", CultureInfo.InvariantCulture);
}

/// <summary>Writes a diagnosis as the JSON of the contract.</summary>
public static class DiagnosisJson
{
    public static byte[] Serialize(DiagnosisAnalysis analysis)
    {
        var serializer = new DataContractJsonSerializer(typeof(DiagnosisAnalysis),
            new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
        using var buffer = new MemoryStream();
        serializer.WriteObject(buffer, analysis);
        return buffer.ToArray();
    }

    public static DiagnosisAnalysis Deserialize(byte[] json)
    {
        var serializer = new DataContractJsonSerializer(typeof(DiagnosisAnalysis),
            new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
        using var buffer = new MemoryStream(json);
        return (DiagnosisAnalysis)serializer.ReadObject(buffer);
    }
}
