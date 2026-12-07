using System;
using System.Collections.Generic;
using System.Linq;
using EndpointToolbelt.Protocol;

namespace EndpointToolbelt.App.Core;

/// <summary>
/// diagnosis/user.json in the support package: the areas only the signed-in user's context can
/// read (the single sign-on token, Windows Hello, the device management connection through the
/// user's own route), in the schema of the device's analysis. Built from what the app already read
/// with its health check: no new network check and no new privileged read. It never holds the user
/// name, the sign-in name, a SID or a profile path; a part that could not be read is "notCollected".
/// </summary>
public static class UserDiagnosis
{
    public const string Entry = "diagnosis/user.json";

    private const string ManagementHost = "manage.microsoft.com";

    public static DiagnosisAnalysis Build(DsregInfo dsreg, IReadOnlyList<HealthResult> health, DateTime? healthCheckedUtc, string productVersion, DateTime nowUtc)
    {
        var rows = health ?? new List<HealthResult>();
        var measured = healthCheckedUtc.HasValue ? DiagnosisRules.Utc(healthCheckedUtc.Value) : null;
        var read = dsreg != null && dsreg.Lines.Length > 0;
        var areas = new List<DiagnosisArea>
        {
            SignInToken(read ? dsreg : null, measured),
            WindowsHello(read ? dsreg : null, rows.FirstOrDefault(r => r?.Name == HealthChecks.WindowsHello), measured),
            Connectivity(rows.FirstOrDefault(r => r?.Name == HealthChecks.Connectivity), measured),
        };
        foreach (var area in areas) DiagnosisAreaBounds.Bound(area);
        return new DiagnosisAnalysis
        {
            Header = new DiagnosisHeader
            {
                ProductVersion = productVersion ?? "", AnalysisId = Guid.NewGuid().ToString("N"), MeasuredUtc = DiagnosisRules.Utc(nowUtc),
                Scope = "user", Status = areas.Any(a => a.Verdict == DiagnosisVerdicts.NotCollected) ? "partial" : "complete",
            },
            Areas = areas,
        };
    }

    /// <summary>The entry's JSON; within the package limit of an entry (its areas are bounded, so it always is).</summary>
    public static byte[] Serialize(DiagnosisAnalysis analysis)
    {
        var json = DiagnosisJson.Serialize(analysis);
        if (json.Length > DiagnosisContract.MaxPackageBytes) throw new System.IO.InvalidDataException("The user diagnosis exceeds the package limit.");
        return json;
    }

    private static DiagnosisArea Area(string id, string verdict, string summary, string measured) =>
        new() { Area = id, Verdict = verdict, Summary = summary, MeasuredUtc = verdict == DiagnosisVerdicts.NotCollected ? null : measured };

    private static DiagnosisNext Support(string text) => new() { Kind = DiagnosisNextKinds.Support, Text = text };

    private static string Yes(string value) => (value ?? "").Trim().ToUpperInvariant() switch { "YES" => "yes", "NO" => "no", _ => "unknown" };

    private static string JoinId(JoinType join) => join switch
    {
        JoinType.EntraJoined => "entra",
        JoinType.HybridJoined => "hybrid",
        JoinType.Registered => "registered",
        JoinType.DomainOnly => "domainOnly",
        JoinType.NotJoined => "none",
        _ => "unknown",
    };

    internal static DiagnosisArea SignInToken(DsregInfo dsreg, string measured)
    {
        if (dsreg == null)
            return Area(DiagnosisAreaIds.SignInToken, DiagnosisVerdicts.NotCollected, "dsregcmd could not be read in the signed-in user's context when the package was saved.", measured);
        var join = FirstLineFacts.JoinOf(dsreg);
        var prt = Yes(dsreg.AzureAdPrt);
        DiagnosisArea area;
        if (join is JoinType.EntraJoined or JoinType.HybridJoined)
        {
            area = prt switch
            {
                "yes" => Area(DiagnosisAreaIds.SignInToken, DiagnosisVerdicts.Ok, "The signed-in user's single sign-on token (PRT) is present.", measured),
                "no" => Area(DiagnosisAreaIds.SignInToken, DiagnosisVerdicts.Warning, "The signed-in user's single sign-on token (PRT) is missing, so single sign-on to Microsoft 365 does not work.", measured),
                _ => Area(DiagnosisAreaIds.SignInToken, DiagnosisVerdicts.Unknown, "dsregcmd did not say whether the signed-in user has a single sign-on token (PRT).", measured),
            };
            if (prt != "yes") area.Next = Support("Have the user lock and unlock the device, or sign out and in, while online; Refresh work account sign-in in the app does the same.");
        }
        else if (join == JoinType.Unknown)
        {
            area = Area(DiagnosisAreaIds.SignInToken, DiagnosisVerdicts.Unknown, "The join state could not be read in the user's context, so whether a sign-on token is expected is not known.", measured);
        }
        else
        {
            area = Area(DiagnosisAreaIds.SignInToken, DiagnosisVerdicts.Ok,
                "No single sign-on token is expected: Windows gives one only on a Microsoft Entra joined or hybrid joined device.", measured);
        }
        area.With("azureAdPrt", prt).With("joinType", JoinId(join));
        if (dsreg.PrtUpdatedUtc.HasValue) area.With("prtUpdatedUtc", DiagnosisRules.Utc(dsreg.PrtUpdatedUtc.Value));
        if (dsreg.PrtExpiresUtc.HasValue) area.With("prtExpiresUtc", DiagnosisRules.Utc(dsreg.PrtExpiresUtc.Value));
        return area;
    }

    internal static DiagnosisArea WindowsHello(DsregInfo dsreg, HealthResult row, string measured)
    {
        if (dsreg == null)
            return Area(DiagnosisAreaIds.WindowsHello, DiagnosisVerdicts.NotCollected, "dsregcmd could not be read in the signed-in user's context when the package was saved.", measured);
        // The health check's own row (it knows the machine kind and the Group Policy); the same rule without them otherwise.
        row ??= WorkAccountRows.Hello(dsreg, null, null);
        var detail = row.Detail ?? "";
        var verdict = HelloVerdict(dsreg, row.Status);
        var summary = verdict is DiagnosisVerdicts.Warning or DiagnosisVerdicts.Problem && !string.IsNullOrEmpty(row.Support)
            ? HealthResult.FirstSentence(row.Support)
            : "Windows Hello for Business for the signed-in user: " + (detail.Length == 0 ? "unknown" : char.ToLowerInvariant(detail[0]) + detail.Substring(1)) + ".";
        var area = Area(DiagnosisAreaIds.WindowsHello, verdict, summary, measured);
        foreach (var (kind, value) in WorkAccountRows.HelloEvidence(dsreg)) area.With(kind, value);
        if (verdict != DiagnosisVerdicts.Ok && verdict != DiagnosisVerdicts.Unknown)
            area.Next = Support(row.UserStep ? "The user sets up a PIN: " + WorkAccountRows.HelloStep : row.Support);
        return area;
    }

    /// <summary>
    /// The verdict from the check's status and dsregcmd's own values, never from the row's words:
    /// "ok" only when dsregcmd said whether Hello is set up (the evidence carries that answer); in a
    /// remote session, or without an answer, it is not known.
    /// </summary>
    internal static string HelloVerdict(DsregInfo dsreg, HealthStatus status)
    {
        if (status == HealthStatus.Warn) return DiagnosisVerdicts.Warning;
        if (status == HealthStatus.Fail) return DiagnosisVerdicts.Problem;
        if (dsreg == null || dsreg.Lines.Length == 0 || Yes(dsreg.NgcSessionIsNotRemote) == "no") return DiagnosisVerdicts.Unknown;
        return Yes(dsreg.NgcSet) == "unknown" ? DiagnosisVerdicts.Unknown : DiagnosisVerdicts.Ok;
    }

    internal static DiagnosisArea Connectivity(HealthResult row, string measured)
    {
        if (row == null || row.ServiceUnavailable)
            return Area(DiagnosisAreaIds.Connectivity, DiagnosisVerdicts.NotCollected,
                "The app had not run its quick connection check before the package was saved; it starts no new network check for the package.", measured);
        // Fixed words only: the row's own words can name a proxy or the host a network redirected to.
        var outcome = row.Outcome is "reachable" or "inspected" or "userOnly" or "redirected" or "blocked" ? row.Outcome : "unknown";
        var verdict = outcome == "unknown" ? DiagnosisVerdicts.Unknown
            : row.Status switch { HealthStatus.Pass => DiagnosisVerdicts.Ok, HealthStatus.Warn => DiagnosisVerdicts.Warning, _ => DiagnosisVerdicts.Problem };
        var area = Area(DiagnosisAreaIds.Connectivity, verdict,
            "The device management connection (" + ManagementHost + ", port 443) through the signed-in user's route: " + OutcomeSummary(outcome) + ".", measured);
        area.With("host", ManagementHost).With("port", "443").With("result", outcome);
        if (verdict != DiagnosisVerdicts.Ok) area.Next = Support("Check the network, VPN or proxy; Check Microsoft connections in the app tests each Microsoft connection and its routes.");
        return area;
    }

    private static string OutcomeSummary(string outcome) => outcome switch
    {
        "reachable" => "it answered",
        "inspected" => "it answered through a proxy that looks inside the secure connection",
        "userOnly" => "it answered for the user, not confirmed through the machine proxy",
        "redirected" => "a network sign-in page answered instead",
        "blocked" => "it could not be reached",
        _ => "the check could not confirm it",
    };
}
