using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace EndpointToolbelt.App.Core;

/// <summary>
/// The "Device registration" section of the device report, for IT support: the dsregcmd facts
/// behind a hard join or sign-in problem that the health checks do not turn into a verdict, each
/// with one sentence on what it means and what to check. The device's own key and its proof to
/// Microsoft Entra ID always; the last failed attempt to get the sign-in token only when there is
/// no sign-in token. A value is shown only in a form it is expected to have (a status word, a
/// code), so nothing that names a user, a tenant or an endpoint reaches the report.
/// </summary>
public static class DeviceRegistration
{
    public const string Heading = "Device registration";

    private static readonly TimeSpan RegexLimit = TimeSpan.FromSeconds(1);
    private static readonly Regex Aadsts = new(@"\bAADSTS[0-9]{1,9}\b", RegexOptions.CultureInvariant, RegexLimit);
    private static readonly Regex HexCode = new(@"\A(0x)?[0-9A-Fa-f]{1,8}\z", RegexOptions.CultureInvariant, RegexLimit);
    private static readonly Regex Number = new(@"\A[0-9]{1,4}\z", RegexOptions.CultureInvariant, RegexLimit);
    private static readonly Regex ErrorWord = new(@"\A[A-Za-z_]{1,40}\z", RegexOptions.CultureInvariant, RegexLimit);
    private static readonly Regex Words = new(@"\A[A-Za-z ]{1,30}\z", RegexOptions.CultureInvariant, RegexLimit);

    /// <summary>The AADSTS code in Entra ID's error description ("AADSTS50126"); "" when there is none. The rest of the description is never kept.</summary>
    public static string AadstsCode(string description)
    {
        var match = Aadsts.Match(description ?? "");
        return match.Success ? match.Value : "";
    }

    /// <summary>The section's lines, each "Label : value. What it means."; empty when dsregcmd showed none of these facts.</summary>
    public static List<string> Lines(DsregInfo dsreg)
    {
        var lines = new List<string>();
        if (dsreg == null) { return lines; }
        Add(lines, "Device auth", DeviceAuth(dsreg.DeviceAuthStatus));
        Add(lines, "TPM key", Tpm(dsreg.TpmProtected));
        Add(lines, "Key provider", Provider(dsreg.KeyProvider));
        Add(lines, "Key sign test", SignTest(dsreg.KeySignTest));
        Add(lines, "Key recovery", Recovery(dsreg.AadRecoveryEnabled));
        if (Is(dsreg.AzureAdPrt, "NO"))
        {
            Add(lines, "Token attempt", Attempt(dsreg.PrtAttemptStatus));
            Add(lines, "Token credential", Credential(dsreg.PrtCredentialType));
            Add(lines, "Token network", Network(dsreg.PrtHttpError, dsreg.PrtHttpStatus));
            Add(lines, "Token answer", Answer(dsreg.PrtServerErrorCode, dsreg.PrtAadsts));
        }
        return lines;
    }

    private static void Add(List<string> lines, string label, string text)
    {
        if (!string.IsNullOrEmpty(text)) { lines.Add(label.PadRight(16) + " : " + text); }
    }

    private static bool Is(string value, string word) => string.Equals((value ?? "").Trim(), word, StringComparison.OrdinalIgnoreCase);

    private static bool StartsWith(string value, string word) => (value ?? "").Trim().StartsWith(word, StringComparison.OrdinalIgnoreCase);

    internal static string DeviceAuth(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) { return null; }
        if (Is(value, "SUCCESS")) { return "SUCCESS. The device proved itself to Microsoft Entra ID with its device key."; }
        if (StartsWith(value, "FAILED") && value.IndexOf("ERROR", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            // "FAILED. ERROR": the test could not run, which says nothing about the device object.
            return "not tested. dsregcmd could not run the test, which needs a connection to Microsoft Entra ID as the system account. "
                + "Check the proxy and firewall for the system account (not only the user's proxy).";
        }
        if (StartsWith(value, "FAILED"))
        {
            return "FAILED. The device could not prove itself to Microsoft Entra ID, most often because its device object there is disabled or deleted. "
                + "Check the device in the Microsoft Entra admin center; a deleted device has to join again.";
        }
        return "not SUCCESS. Microsoft Entra ID did not accept the device's proof; check the device in the Microsoft Entra admin center.";
    }

    internal static string Tpm(string value)
    {
        if (Is(value, "YES")) { return "YES. The device key is kept in the TPM."; }
        if (Is(value, "NO"))
        {
            return "NO. The device key is a software key, not in a TPM. Normal on a virtual machine without a virtual TPM; "
                + "on a physical device check that the TPM is on in the firmware and ready in tpm.msc.";
        }
        return null;
    }

    internal static string Provider(string value)
    {
        if (Is(value, "Microsoft Platform Crypto Provider")) { return "Microsoft Platform Crypto Provider. The TPM holds the device key."; }
        if (Is(value, "Microsoft Software Key Storage Provider")) { return "Microsoft Software Key Storage Provider. Windows holds the device key in software."; }
        return string.IsNullOrWhiteSpace(value) ? null : "another provider. The device key is held by a key provider other than the TPM's or Windows' own.";
    }

    internal static string SignTest(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) { return null; }
        if (Is(value, "PASSED")) { return "PASSED. A test signature with the device key worked."; }
        if (Is(value, "FAILED"))
        {
            return "FAILED. A test signature with the device key failed: the key cannot be used, most often a TPM problem. "
                + "The device has to register again; check the TPM first.";
        }
        if (value.IndexOf("elevated", StringComparison.OrdinalIgnoreCase) >= 0) { return "not tested. dsregcmd tests the device key only when it runs as an administrator."; }
        return "no result. dsregcmd did not say whether a test signature with the device key worked.";
    }

    internal static string Recovery(string value)
    {
        if (Is(value, "NO")) { return "NO. The device's keys are not marked for recovery."; }
        if (Is(value, "YES"))
        {
            return "YES. The device's keys cannot be used and are marked for recovery: the next sign-in should register the device again. "
                + "If it stays YES after a sign-in, check the device in the Microsoft Entra admin center.";
        }
        return null;
    }

    internal static string Attempt(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) { return null; }
        var code = Code(value);
        if (code == null) { return "shown in a form this report does not show. The status of the last attempt to get the sign-in token."; }
        return code + (code == "0x0" ? ". The last attempt to get the sign-in token ended without a status error; see the answer below."
            : ". The status of the last attempt to get the sign-in token; look the code up in Microsoft's troubleshooting of the Primary Refresh Token.");
    }

    internal static string Credential(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) { return null; }
        var shown = Words.IsMatch(value.Trim()) ? value.Trim() : "another kind";
        return shown + ". The credential the last attempt used (a password, or NGC for Windows Hello for Business).";
    }

    internal static string Network(string error, string status)
    {
        var code = string.IsNullOrWhiteSpace(error) ? null : Code(error);
        var http = string.IsNullOrWhiteSpace(status) ? null : Number.IsMatch(status.Trim()) ? status.Trim() : null;
        if (code == null && http == null) { return null; }
        var text = "HTTP error " + (code ?? "not shown") + ", status " + (http ?? "not shown") + ". ";
        if (code != null && code != "0x0") { return text + "The request did not get through to Microsoft Entra ID: check the proxy, the firewall and name resolution for login.microsoftonline.com."; }
        if (http != null && int.Parse(http, System.Globalization.CultureInfo.InvariantCulture) >= 400) { return text + "Microsoft Entra ID received the request and refused it; its answer below says why."; }
        return text + "The request reached Microsoft Entra ID.";
    }

    internal static string Answer(string serverCode, string aadsts)
    {
        var word = string.IsNullOrWhiteSpace(serverCode) ? null : ErrorWord.IsMatch(serverCode.Trim()) ? serverCode.Trim() : "another error";
        var code = string.IsNullOrEmpty(aadsts) ? null : aadsts;
        if (word == null && code == null) { return null; }
        var shown = word == null ? code : code == null ? word : word + " (" + code + ")";
        return shown + ". Microsoft Entra ID's reason for refusing the sign-in token" + (code != null ? "; look the AADSTS code up in Microsoft's list of sign-in error codes." : ".");
    }

    /// <summary>A status code as "0x..." in lower case; null when the value is not a code.</summary>
    private static string Code(string value)
    {
        var text = (value ?? "").Trim();
        if (!HexCode.IsMatch(text)) { return null; }
        var digits = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text.Substring(2) : text;
        return "0x" + digits.TrimStart('0').ToLowerInvariant().PadLeft(1, '0');
    }
}
