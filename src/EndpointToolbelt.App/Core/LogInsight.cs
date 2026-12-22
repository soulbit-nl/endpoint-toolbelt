using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using EndpointToolbelt.Platform;

namespace EndpointToolbelt.App.Core;

/// <summary>
/// What the log viewer can say about a line on its own: the codes in it from the shared code table,
/// what the Intune Management Extension's own wording means where that is known, and whether the line is
/// known noise. It explains; it never decides that something failed, and a code without a documented
/// meaning is named as undocumented, never guessed.
/// </summary>
public static class LogInsight
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);

    private static readonly Regex HexCode = new(@"\b0[xX][0-9A-Fa-f]{8}\b", RegexOptions.CultureInvariant, Limit);

    // A negative decimal is how the IME writes an HRESULT in some lines ("ErrorCode: -2016215017").
    private static readonly Regex NegativeCode = new(@"(?<![\w.-])-(?:2\d{9}|1\d{9})\b", RegexOptions.CultureInvariant, Limit);

    private static readonly Regex AppId = new(@"\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Limit);

    private static readonly Regex OutputLength = new(@"\blength of out=(\d{1,9})\b", RegexOptions.CultureInvariant, Limit);
    private static readonly Regex ErrorLength = new(@"\blength of error=(\d{1,9})\b", RegexOptions.CultureInvariant, Limit);

    /// <summary>One rule of known noise: where it is anchored, and why it is normal.</summary>
    private sealed class NoiseRule
    {
        public NoiseRule(string pattern, string reason)
        {
            Pattern = new Regex(pattern, RegexOptions.CultureInvariant, Limit);
            Reason = reason;
        }

        public Regex Pattern { get; }
        public string Reason { get; }
    }

    /// <summary>
    /// Lines the IME writes as errors or warnings on healthy devices. Each rule is anchored to the start
    /// of the IME's own fixed wording, so a line that only resembles it is never hidden.
    /// </summary>
    private static readonly NoiseRule[] Noise =
    {
        new(@"^\[Win32App\] Found native machine from WoW64 process: 34404\b",
            "The IME notes the processor type: 34404 is 0x8664, the x64 machine type. Written as an error, it is information."),
        new(@"^(?:\[Proxy Poller\] )?LogonUser failed with error code : 1008\b",
            "Error 1008 (no token) for one session: normal for a session that is disconnected or not signed in. It is a problem only when no session gets a token."),
        new(@"^Not registering the new Channel URI as the previous channel is yet to expire\b",
            "The IME keeps its notification channel until it expires: normal."),
        new(@"^\[Flighting\d?\] CheckEnabledFlights: ",
            "The IME lists its enabled feature flights: information, written as an error."),
    };

    /// <summary>Why a line is known noise, or null when it is not.</summary>
    public static string NoiseReason(string message)
    {
        var text = (message ?? "").TrimStart();
        foreach (var rule in Noise)
        {
            try
            {
                if (rule.Pattern.IsMatch(text)) { return rule.Reason; }
            }
            catch (RegexMatchTimeoutException) { }
        }
        return null;
    }

    /// <summary>The app IDs (GUIDs) a line names, lowercase, in order and once each.</summary>
    public static IReadOnlyList<string> AppIds(string text)
    {
        try
        {
            return AppId.Matches(text ?? "").Cast<Match>().Select(m => m.Value.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToList();
        }
        catch (RegexMatchTimeoutException) { return Array.Empty<string>(); }
    }

    /// <summary>
    /// What is known about a line: each code in it with its meaning from the shared table (or that its
    /// meaning is not documented), and the meaning of the IME's own wording where it misleads.
    /// </summary>
    public static IReadOnlyList<string> Explain(string text)
    {
        var notes = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) { return notes; }
        foreach (var code in Codes(text)) { notes.Add(CodeNote(code)); }
        var noise = NoiseReason(text);
        if (noise != null) { notes.Add("Known noise. " + noise); }
        Wording(text, notes);
        return notes;
    }

    private static IEnumerable<string> Codes(string text)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        List<string> found;
        try
        {
            found = HexCode.Matches(text).Cast<Match>().Select(m => m.Value)
                .Concat(NegativeCode.Matches(text).Cast<Match>().Select(m => ToHex(m.Value)).Where(h => h != null)).ToList();
        }
        catch (RegexMatchTimeoutException) { yield break; }
        foreach (var code in found)
        {
            var key = "0x" + code.Substring(2).ToUpperInvariant();
            if (seen.Add(key)) { yield return key; }
        }
    }

    /// <summary>A negative decimal HRESULT as 0x plus eight hex digits; null when it is no 32-bit value.</summary>
    internal static string ToHex(string value)
    {
        if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) || number < int.MinValue || number >= 0) { return null; }
        return "0x" + unchecked((uint)(int)number).ToString("X8", CultureInfo.InvariantCulture);
    }

    private static string CodeNote(string code)
    {
        var entry = CodeKnowledge.Get(code);
        if (entry != null) { return code + " (" + entry.Name + "): " + entry.Meaning; }
        if (code.StartsWith("0x87D", StringComparison.OrdinalIgnoreCase))
        {
            return code + ": an Intune code that Microsoft does not describe. Its meaning is not known; the lines before it show what happened.";
        }
        if (code.StartsWith("0xCAA", StringComparison.OrdinalIgnoreCase))
        {
            return code + ": a code of the Windows sign-in broker (Web Account Manager). Microsoft does not describe each of these codes; where the line has an AADSTS code, that is Microsoft Entra ID's own answer and says what went wrong.";
        }
        return code + ": not in this product's code table.";
    }

    private static void Wording(string text, List<string> notes)
    {
        if (text.IndexOf("RemediationExitCode", StringComparison.Ordinal) >= 0 && text.IndexOf("LastDetectExitCode", StringComparison.Ordinal) >= 0)
        {
            notes.Add("When the detection ran again after the remediation, the IME's RemediationExitCode repeats that detection's exit code (LastDetectExitCode); it is not the remediation script's own. AgentExecutor.log has the script's own exit code.");
        }
        if (text.IndexOf("applicationDetectedByCurrentRule", StringComparison.Ordinal) >= 0 && text.IndexOf(" as system", StringComparison.Ordinal) >= 0)
        {
            notes.Add("\"as system\" is fixed text of the IME. Which session ran the script is in the line \"Launch powershell executor in ... session\" before it.");
        }
        if (text.IndexOf("Launch powershell executor in user session", StringComparison.Ordinal) >= 0)
        {
            notes.Add("The script runs in the signed-in user's session, with the user's credentials: for a requirement script, the rule's option to run it with the logged on credentials is on. Group Policy's execution policy then applies, which -ExecutionPolicy Bypass does not override.");
        }
        if (text.IndexOf("is not digitally signed", StringComparison.Ordinal) >= 0)
        {
            notes.Add("Windows PowerShell refused the script because it is not signed and a policy allows only signed scripts. The script never ran, so its exit code says nothing about the app.");
        }
        if (TryLength(OutputLength, text) is int output && output <= 2)
        {
            notes.Add("The script wrote no output (2 characters or fewer is a line break at most). Intune reads a detection script without output as not detected.");
        }
        if (TryLength(ErrorLength, text) is int error && error <= 2)
        {
            notes.Add("The script wrote no error: 2 characters or fewer is a line break at most.");
        }
    }

    private static int? TryLength(Regex pattern, string text)
    {
        try
        {
            var m = pattern.Match(text);
            return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
        }
        catch (RegexMatchTimeoutException) { return null; }
    }

    /// <summary>
    /// The time a log covers, in one line: so "nothing found" is never read as "nothing happened" for a
    /// period the file no longer holds. <paramref name="first"/> and <paramref name="last"/> are the
    /// times of its first and last entry as the viewer shows them; empty when an entry has none.
    /// </summary>
    public static string Coverage(string name, string first, string last, int entries, bool cutOff)
    {
        var span = first.Length > 0 && last.Length > 0 ? "from " + first + " to " + last : "time not known";
        var text = name + ": " + TextFormat.Count(entries, "entry", "entries") + ", " + span + ".";
        return cutOff ? text + " The file is longer: only its end is shown, so older entries are not in this view." : text;
    }

    /// <summary>
    /// The lines to send to IT, as they stand in the log: one per entry, with its time, type, component
    /// and text, under the file's name. Nothing is left out or masked: the proof stays in the
    /// organisation, and IT needs the IDs to find the app or the policy.
    /// </summary>
    public static string Proof(string source, IEnumerable<(string Time, string Type, string Component, string Text)> lines)
    {
        var text = new StringBuilder();
        text.Append("Proof from ").Append(source).AppendLine(":");
        foreach (var (time, type, component, body) in lines ?? Enumerable.Empty<(string, string, string, string)>())
        {
            text.Append(time).Append("  ").Append(type);
            if (!string.IsNullOrEmpty(component)) { text.Append("  ").Append(component); }
            text.Append("  ").AppendLine((body ?? "").Replace("\r\n", " ").Replace('\n', ' '));
        }
        return text.ToString();
    }
}
