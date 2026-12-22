using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using EndpointToolbelt.Engine.Ime;
using EndpointToolbelt.Engine.Support;
using EndpointToolbelt.Protocol;
using EndpointToolbelt.Platform;

namespace EndpointToolbelt.Engine.Diagnosis;

/// <summary>
/// The issues of the support package's analysis that come from the package's own tables: MSI and
/// MSIX line-of-business apps that failed, remediations whose detection or remediation failed, and
/// Enrollment Status Page items that failed or are still in progress. The rows are already limited
/// to the device and the requesting user. Never script output: only exit codes and result codes.
/// </summary>
internal static class PackageIssues
{
    /// <summary>At most this many issues per type; the snapshot's size limit cuts further when needed.</summary>
    internal const int MaxPerType = 100;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly Regex Family = new(@"\A[A-Za-z0-9._-]{1,120}\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex HexCode = new(@"\A0x[0-9A-F]{8}\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly string[] FailedRemediation = { "DETECT-ERROR", "REMEDIATION-FAILED", "STILL-FAILING" };

    internal static List<DiagnosisIssue> Build(MsiAppReadout msi, MsixAppReadout msix, RemediationState remediations, IReadOnlyList<EspRow> esp)
    {
        var issues = new List<DiagnosisIssue>();
        issues.AddRange(Msi(msi).Take(MaxPerType));
        issues.AddRange(Msix(msix).Take(MaxPerType));
        issues.AddRange(Remediations(remediations).Take(MaxPerType));
        issues.AddRange(Esp(esp).Take(MaxPerType));
        return issues;
    }

    private static DiagnosisIssue Issue(string key, string type, string title, string name, string state, DateTime? utc, string phase, string code)
    {
        var at = utc.HasValue ? DiagnosisRules.Utc(utc.Value) : null;
        var issue = new DiagnosisIssue
        {
            SubjectKey = key, Type = type, Title = title, Name = DiagnosisAreaBounds.Clean(name), State = state,
            EvidenceLevel = "observed", Attempts = 1, AttemptsLowerBound = true, FirstFailureUtc = at, LastFailureUtc = at,
            LastFailure = new DiagnosisFailure { Utc = at, Phase = phase },
        };
        if (code != null && HexCode.IsMatch(code))
            issue.LastFailure.Codes.Add(new DiagnosisCode { Value = code, Meaning = CodeKnowledge.Get(code)?.Meaning ?? "" });
        return issue;
    }

    private static string Scope(string scope) => scope == "user" ? "user" : "device";

    internal static IEnumerable<DiagnosisIssue> Msi(MsiAppReadout readout)
    {
        foreach (var row in readout?.Rows ?? new List<MsiAppRow>())
        {
            if (row.Verdict != "RETRY-HELPS" || !Guid.TryParse(row.ProductCode, out var product)) continue;
            var code = product.ToString("D");
            var issue = Issue("msi:" + code + ":" + Scope(row.Scope), DiagnosisIssueTypes.MsiInstall,
                row.Download ? "The MSI app failed to download." : "The MSI app failed to install.",
                string.IsNullOrWhiteSpace(row.Name) ? code : row.Name, "failing", row.ObservedUtc, row.Download ? "download" : "install", row.Code);
            issue.ProductCode = code;
            issue.Intent = "install";
            issue.Next = new DiagnosisNext { Kind = DiagnosisNextKinds.Action, Action = nameof(ToolbeltAction.RetryAppsAndPolicies) };
            yield return issue;
        }
    }

    internal static IEnumerable<DiagnosisIssue> Msix(MsixAppReadout readout)
    {
        foreach (var row in readout?.Rows ?? new List<MsixAppRow>())
        {
            if (row.Verdict != "RETRY-HELPS" || !Family.IsMatch(row.PackageFamilyName ?? "")) continue;
            var issue = Issue("msix:" + row.PackageFamilyName + ":" + Scope(row.Scope), DiagnosisIssueTypes.MsixInstall,
                row.Download ? "The MSIX app failed to download." : "The MSIX app failed to install.",
                row.PackageFamilyName, "failing", row.ObservedUtc, row.Download ? "download" : "install", row.Code);
            issue.PackageFamilyName = row.PackageFamilyName;
            issue.Intent = "install";
            issue.Next = new DiagnosisNext { Kind = DiagnosisNextKinds.Action, Action = nameof(ToolbeltAction.RetryAppsAndPolicies) };
            yield return issue;
        }
    }

    internal static IEnumerable<DiagnosisIssue> Remediations(RemediationState state)
    {
        foreach (var row in state?.Rows ?? new List<RemediationRow>())
        {
            if (!FailedRemediation.Contains(row.Verdict) || !Guid.TryParse(row.PolicyId, out var policy)) continue;
            // The exit code is the script's that decided the verdict. When the detection ran again after
            // the remediation, the IME's remediation exit code repeats that second detection's, so it
            // is never presented as the remediation script's own.
            var (phase, exit, title, next) = row.Verdict switch
            {
                "DETECT-ERROR" => ("detect", row.DetectExit, "The remediation's detection script failed.",
                    "Check the remediation's detection script in Intune; the exit code is the detection script's."),
                "REMEDIATION-FAILED" => ("remediate", row.RemediationExit, "The remediation script failed.",
                    "Check the remediation script in Intune; the exit code is the remediation script's."),
                _ => ("postDetect", row.PostDetectExit, "The remediation ran, and detection still finds the issue.",
                    "Check in Intune that the remediation script fixes what the detection script checks; the exit code is the detection script's, run again after the remediation."),
            };
            DateTime? at = DateTime.TryParse(RemediationRow.LastRunUtc(row.LastRun, null), Invariant, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc) ? utc : null;
            var id = policy.ToString("D");
            var issue = Issue("remediation:" + id, DiagnosisIssueTypes.Remediation, title, id, "failing", at, phase, row.ErrorCode);
            issue.Revision = row.Version >= 0 ? row.Version : null;
            issue.ExitCode = exit;
            issue.Next = new DiagnosisNext { Kind = DiagnosisNextKinds.Support, Text = next };
            yield return issue;
        }
    }

    internal static IEnumerable<DiagnosisIssue> Esp(IReadOnlyList<EspRow> rows)
    {
        foreach (var row in rows ?? Array.Empty<EspRow>())
        {
            if (row == null || row.State != "Error" && row.State != "In progress") continue;
            var scope = string.Equals(row.Scope, "User", StringComparison.OrdinalIgnoreCase) ? "user" : "device";
            using var sha = SHA256.Create();
            var digest = sha.ComputeHash(Encoding.UTF8.GetBytes(scope + "\\" + row.Category + "\\" + row.Item));
            var hash = BitConverter.ToString(digest, 0, 16).Replace("-", "").ToLowerInvariant();
            var failed = row.State == "Error";
            var issue = Issue("esp:" + scope + ":" + hash, DiagnosisIssueTypes.Esp,
                failed ? "An Enrollment Status Page item failed." : "An Enrollment Status Page item is still in progress.",
                row.Category.Length > 0 ? row.Category + "\\" + row.Item : row.Item, failed ? "failing" : "inProgress", null, "esp", null);
            if (!failed) issue.Attempts = 0;
            issue.Next = failed
                ? new DiagnosisNext { Kind = DiagnosisNextKinds.Support, Text = "Check the item's assignment and its own install result in Intune; the Enrollment Status Page waits for it." }
                : new DiagnosisNext();
            yield return issue;
        }
    }
}
