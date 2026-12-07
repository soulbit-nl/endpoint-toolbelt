using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace EndpointToolbelt.Protocol;

public static class DiagnosisParameters
{
    private const string GuidPattern = "[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}";
    private static readonly Regex Subject = new(@"\A(app:" + GuidPattern + ":(device|user)|imeCheckIn:device|mdmSync:" +
        GuidPattern + "|setting:" + GuidPattern + @":[0-9a-f]{32}:(add|replace|delete|exec|get))\z",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public static bool IsImeFileName(string name) =>
        name != null && name.Length <= 100 && Regex.IsMatch(name,
            @"\A(?:IntuneManagementExtension|AppWorkload)(?:[-_.][0-9._-]{1,60})?\.log\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public static bool IsAnalysisId(string value) =>
        value?.Length == 32 && Regex.IsMatch(value, @"\A[0-9a-f]{32}\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public static bool IsValidEvidenceRequest(Request request)
    {
        if (request == null || !IsAnalysisId(request.AnalysisId) ||
            (!string.IsNullOrEmpty(request.Cursor) && !IsOpaque(request.Cursor, 512)))
            return false;

        if (!string.IsNullOrEmpty(request.SubjectKey))
            return request.SubjectKey.Length <= 200 && Subject.IsMatch(request.SubjectKey) &&
                (request.EventIds == null || request.EventIds.Count == 0);

        return request.EventIds != null && request.EventIds.Count > 0 &&
            request.EventIds.Count <= DiagnosisContract.MaxPageEvents && request.EventIds.All(id => IsOpaque(id, 64));
    }

    private static bool IsOpaque(string value, int limit) =>
        !string.IsNullOrEmpty(value) && value.Length <= limit &&
        Regex.IsMatch(value, @"\A[A-Za-z0-9_-]+\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
}
