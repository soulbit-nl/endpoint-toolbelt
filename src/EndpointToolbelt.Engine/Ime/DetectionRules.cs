using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using EndpointToolbelt.Platform;

namespace EndpointToolbelt.Engine.Ime;

/// <summary>The detection rules of one app as the IME's newest policy list on this device holds them.</summary>
public sealed class DetectionPolicy
{
    public string AppId { get; set; } = "";

    /// <summary>When the IME wrote the policy list (UTC). The policy's version does not change when a rule changes; this time does.</summary>
    public DateTime Utc { get; set; }

    /// <summary>Each rule: its DetectionType (0 registry, 1 MSI, 2 file or folder, 3 script) and its parsed DetectionText (null when it could not be read).</summary>
    public List<(int Type, JsonNode Body)> Rules { get; } = new();
}

/// <summary>What one detection rule found on this device.</summary>
public sealed class DetectionRuleResult
{
    /// <summary>The rule's place in the app's list, from 1.</summary>
    public int Index { get; set; }

    /// <summary>registry, file, msi, script or other.</summary>
    public string Kind { get; set; } = "other";

    /// <summary>What the rule asks, in words (with the rule's own value where it compares one).</summary>
    public string What { get; set; } = "";

    /// <summary>pass, fail or notChecked.</summary>
    public string Result { get; set; } = DetectionRules.NotChecked;

    /// <summary>What was found, in words; the actual value only for the exact key and value the rule names.</summary>
    public string Found { get; set; } = "";

    /// <summary>Existing keys, paths or value names a typo away from the rule's (names only, best first, each with its typos).</summary>
    public List<string> NearMisses { get; } = new();

    /// <summary>"key", "path" or "value name": what the near misses are.</summary>
    public string NearMissWord { get; set; } = "key";

    /// <summary>The rule fails and nothing it looks for exists: no key, folder or file, or a product Windows Installer does not know, and no near miss.</summary>
    public bool NothingThere { get; set; }

    /// <summary>A registry or file rule whose key or path is missing, and so is the key or folder it lies in.</summary>
    public bool ParentMissing { get; set; }
}

/// <summary>The detection rule check of one app.</summary>
public sealed class DetectionCheck
{
    public string AppId { get; set; } = "";

    /// <summary>When the IME wrote the policy list the rules come from (UTC); null when none was found.</summary>
    public DateTime? ListUtc { get; set; }

    /// <summary>How many rules the app has (at most <see cref="DetectionRules.MaxRules"/> are checked).</summary>
    public int Total { get; set; }

    public List<DetectionRuleResult> Rules { get; } = new();

    /// <summary>Why no rule was checked; empty when they were.</summary>
    public string Problem { get; set; } = "";

    /// <summary>The time or count limit cut a near miss search short.</summary>
    public bool CutShort { get; set; }

    /// <summary>Every rule was checked, every one fails and nothing any of them looks for exists on this device.</summary>
    public bool NothingFound => !CutShort && Rules.Count > 0 && Rules.Count == Total && Rules.All(r => r.NothingThere);

    /// <summary>
    /// <see cref="NothingFound"/>, and every registry and file rule's key or folder is missing too:
    /// nothing of the app is near where its rules look.
    /// </summary>
    public bool NothingNear => NothingFound && Rules.All(r => r.Kind is not ("registry" or "file") || r.ParentMissing);

    /// <summary>One sentence per rule ("Rule 2 of 3 fails: ..."), in the rules' order.</summary>
    public List<string> Lines() => Rules.Select(r => DetectionRules.Line(r, Total)).ToList();
}

/// <summary>
/// Why a Win32 app that installed is not detected, per detection rule, read-only. The rules come
/// from the IME's own policy list in its logs (the newest "Get policies" line that names the app);
/// each rule is then checked on this device as SYSTEM: HKLM in the view the rule asks for, a file
/// or folder without following a link, Windows Installer's product state. A detection script is
/// never read or run: its last run in the IME log stands for it. Where a key, folder, file or value
/// does not exist, existing names a typo or two away are listed (names only, never data), within
/// hard limits of time, folders and keys opened, and depth.
/// </summary>
public static class DetectionRules
{
    public const string Pass = "pass";
    public const string Fail = "fail";
    public const string NotChecked = "notChecked";

    /// <summary>At most this many rules of one app are checked and shown.</summary>
    public const int MaxRules = 10;

    /// <summary>Every text of a rule result is at most this long.</summary>
    public const int MaxText = 300;

    /// <summary>At most this many near misses per rule, best first.</summary>
    public const int MaxNearMisses = 5;

    /// <summary>A name may differ by at most this many typos per level of a path ...</summary>
    public const int MaxEditsPerName = 2;

    /// <summary>... or by one for a name of at most this many characters.</summary>
    public const int ShortName = 4;

    /// <summary>A near miss differs from the rule's path by at most this many typos over all its levels.</summary>
    public const int MaxEditsInPath = 4;

    /// <summary>A path deeper than this gets no near miss search.</summary>
    public const int MaxDepth = 16;

    /// <summary>At most this many keys or folders are listed for one app's near miss searches.</summary>
    public const int MaxOpenedPerApp = 400;

    /// <summary>The time one app's checks may take, and all apps' together.</summary>
    public static readonly TimeSpan PerApp = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan Total = TimeSpan.FromSeconds(10);

    /// <summary>The time reading the IME logs for the policy lists may take, before the checks.</summary>
    public static readonly TimeSpan ReadTime = TimeSpan.FromSeconds(5);

    /// <summary>At most this many apps are checked in one run (only apps installed but not detected are).</summary>
    public const int MaxApps = 20;

    /// <summary>The days of IME log read for the policy lists.</summary>
    public const int Days = 7;

    /// <summary>The text after which the IME writes its policy list.</summary>
    private const string ListMarker = "Get policies = ";

    private static readonly char[] KeySeparator = { '\\' };

    /// <summary>Near misses collected before the best are taken.</summary>
    private const int MaxCollected = 20;

    /// <summary>Variables that name a user's own folders: a rule with one is a per-user rule, which the service (SYSTEM) does not check.</summary>
    private static readonly string[] PerUserVariables = { "USERPROFILE", "APPDATA", "LOCALAPPDATA", "HOMEDRIVE", "HOMEPATH", "USERNAME", "TEMP", "TMP", "ONEDRIVE", "ONEDRIVECOMMERCIAL" };

    // --- The policy lists ---------------------------------------------------------------------

    /// <summary>The newest IME log files per pattern read for the policy lists.</summary>
    private const int PolicyFiles = 3;

    /// <summary>The bytes of one log file scanned for policy lines (from its end).</summary>
    private const long PolicyBytesPerFile = 32L * 1024 * 1024;

    /// <summary>The newest policy lines kept per file: the IME writes one list per check-in and scope.</summary>
    private const int PolicyLinesPerFile = 4;

    /// <summary>
    /// The newest policy list per app of <paramref name="appIds"/> in the IME's logs: the newest
    /// files per pattern of the last <see cref="Days"/> days, each streamed (by handle, no link
    /// followed) for the lines that hold the list, within <paramref name="maxSeconds"/> in all.
    /// The IME writes a whole list as one line, which in a tenant with many apps is several MB,
    /// so the lines are found by a scan of the file rather than in a fixed tail. Never throws.
    /// </summary>
    public static Dictionary<string, DetectionPolicy> ReadPolicies(RunContext run, IEnumerable<string> appIds, int maxSeconds = 10)
    {
        var wanted = new HashSet<string>((appIds ?? Enumerable.Empty<string>()).Where(i => !string.IsNullOrEmpty(i)).Select(i => i.ToLowerInvariant()), StringComparer.Ordinal);
        if (wanted.Count == 0) { return new Dictionary<string, DetectionPolicy>(StringComparer.Ordinal); }
        try
        {
            var started = run.Services.Clock.Elapsed;
            TimeSpan Elapsed() => run.Services.Clock.Elapsed - started;
            IReadOnlyList<string> patterns;
            try { patterns = ImeLog.Rules(run.Services.ImePaths.PatternFile).AssignmentFiles; }
            catch (Exception) { patterns = Array.Empty<string>(); }
            if (patterns.Count == 0) { patterns = new[] { "AppWorkload*.log" }; }
            var notBefore = run.Services.Clock.UtcNow.AddDays(-Days);
            var records = new List<CmTraceRecord>();
            foreach (var pattern in patterns)
            {
                FileInfo[] files;
                try
                {
                    files = new DirectoryInfo(run.Services.ImePaths.LogsFolder).GetFiles(pattern)
                        .Where(f => (f.Attributes & FileAttributes.ReparsePoint) == 0 && f.LastWriteTimeUtc >= notBefore)
                        .OrderByDescending(f => f.LastWriteTimeUtc).Take(PolicyFiles).ToArray();
                }
                catch (Exception) { continue; }
                foreach (var file in files)
                {
                    if (Elapsed().TotalSeconds >= maxSeconds) { break; }
                    IReadOnlyList<string> lines;
                    try { lines = SafeFileReader.FindLines(file.FullName, ListMarker, PolicyBytesPerFile, PolicyLinesPerFile); }
                    catch (Exception) { continue; }
                    foreach (var line in lines)
                    {
                        try { records.AddRange(CmTraceReader.ParseText(line, notBefore, file.Name, Elapsed, maxSeconds)); }
                        catch (Exception) { }
                    }
                }
            }
            return Policies(records, wanted);
        }
        catch (Exception)
        {
            return new Dictionary<string, DetectionPolicy>(StringComparer.Ordinal);
        }
    }

    /// <summary>The newest policy list per wanted app in the records (separate so it can be tested without files).</summary>
    internal static Dictionary<string, DetectionPolicy> Policies(IEnumerable<CmTraceRecord> records, ISet<string> wanted)
    {
        var result = new Dictionary<string, DetectionPolicy>(StringComparer.Ordinal);
        foreach (var record in records ?? Enumerable.Empty<CmTraceRecord>())
        {
            var message = record?.Message ?? "";
            var at = message.IndexOf(ListMarker, StringComparison.Ordinal);
            if (at < 0) { continue; }
            var text = message.Substring(at + ListMarker.Length).Trim();
            if (!text.StartsWith("[", StringComparison.Ordinal) || !text.EndsWith("]", StringComparison.Ordinal)) { continue; }
            JsonNode list;
            try { list = JsonNode.Parse(text); }
            catch (Exception) { continue; }
            foreach (var policy in list.Items.Where(p => p.Kind == JsonNode.NodeKind.Map))
            {
                var id = (policy.Get("Id")?.AsText() ?? "").ToLowerInvariant();
                if (!wanted.Contains(id)) { continue; }
                if (result.TryGetValue(id, out var known) && known.Utc > record.Utc) { continue; }
                var parsed = new DetectionPolicy { AppId = id, Utc = record.Utc };
                parsed.Rules.AddRange(ParseRules(policy.Get("DetectionRule")));
                result[id] = parsed;
            }
        }
        return result;
    }

    /// <summary>
    /// The rules of a policy's DetectionRule: a JSON string that holds a list of rules, each with its
    /// DetectionType and a JSON string DetectionText (JSON in JSON). A rule whose text cannot be read
    /// keeps its type with no body.
    /// </summary>
    internal static List<(int Type, JsonNode Body)> ParseRules(JsonNode detectionRule)
    {
        var rules = new List<(int, JsonNode)>();
        if (detectionRule == null || detectionRule.Kind == JsonNode.NodeKind.Null) { return rules; }
        JsonNode list;
        try { list = detectionRule.Kind == JsonNode.NodeKind.Text ? JsonNode.Parse(detectionRule.Text) : detectionRule; }
        catch (Exception) { return rules; }
        var items = list.Kind == JsonNode.NodeKind.Map ? new[] { list } : list.Items;
        foreach (var item in items.Where(i => i.Kind == JsonNode.NodeKind.Map))
        {
            var type = Int(item, "DetectionType") ?? -1;
            JsonNode body = null;
            var text = item.Get("DetectionText");
            try
            {
                if (text?.Kind == JsonNode.NodeKind.Text) { body = JsonNode.Parse(text.Text); }
                else if (text?.Kind == JsonNode.NodeKind.Map) { body = text; }
            }
            catch (Exception) { body = null; }
            rules.Add((type, body?.Kind == JsonNode.NodeKind.Map ? body : null));
        }
        return rules;
    }

    // --- The checks ---------------------------------------------------------------------------

    /// <summary>What a check of one app needs besides its rules.</summary>
    public sealed class Context
    {
        public IDetectionProbe Probe { get; set; }

        /// <summary>An environment variable of the engine (SYSTEM); null when it is not set.</summary>
        public Func<string, string> Environment { get; set; } = _ => null;

        /// <summary>A file path as it may be shown (a user profile shortened); the path itself by default.</summary>
        public Func<string, string> ShowPath { get; set; } = p => p;

        /// <summary>The time the checks of this app may still take.</summary>
        public Func<bool> OutOfTime { get; set; } = () => false;

        /// <summary>The app's newest detection-script run in the IME log; null when none.</summary>
        public ImeDetectionRun ScriptRun { get; set; }

        /// <summary>The app's revision, for its detection-script run.</summary>
        public int Revision { get; set; } = -1;

        internal int Opened;
        internal bool CutShort;

        /// <summary>Counts one listing; false (and marks the search as cut short) once a limit is reached.</summary>
        internal bool Open()
        {
            if (Opened >= MaxOpenedPerApp || OutOfTime()) { CutShort = true; return false; }
            Opened++;
            return true;
        }
    }

    /// <summary>
    /// The detection rule check of the apps, newest policy list first, within <see cref="PerApp"/>
    /// each and <see cref="Total"/> in all, at most <see cref="MaxApps"/> apps. Never throws: an app
    /// whose check fails gets a result that says so.
    /// </summary>
    public static Dictionary<string, DetectionCheck> CheckApps(RunContext run, IReadOnlyList<(string AppId, int Revision)> apps, IReadOnlyDictionary<string, ImeDetectionRun> scriptRuns = null)
    {
        var result = new Dictionary<string, DetectionCheck>(StringComparer.Ordinal);
        var all = (apps ?? Array.Empty<(string, int)>()).Where(a => !string.IsNullOrEmpty(a.AppId))
            .GroupBy(a => a.AppId.ToLowerInvariant()).Select(g => (AppId: g.Key, g.First().Revision)).ToList();
        // The apps beyond the cap say why they have no rules.
        foreach (var (appId, _) in all.Skip(MaxApps)) { result[appId] = new DetectionCheck { AppId = appId, Problem = "not checked: more apps than one diagnosis checks" }; }
        var wanted = all.Take(MaxApps).ToList();
        if (wanted.Count == 0) { return result; }
        var clock = run.Services.Clock;
        // The policy lists have their own share of time; the checks then have theirs.
        var policies = ReadPolicies(run, wanted.Select(w => w.AppId), (int)ReadTime.TotalSeconds);
        var started = clock.Elapsed;
        Defender.ProfilePaths profiles;
        try { profiles = Defender.DefenderBlocksCheck.ReadProfiles(run.Services, run.CallerSid); }
        catch (Exception) { profiles = new Defender.ProfilePaths(); }
        foreach (var (appId, revision) in wanted)
        {
            var appStart = clock.Elapsed;
            var context = new Context
            {
                Probe = run.Services.DetectionProbe,
                Environment = run.Services.GetEnvironmentVariable,
                ShowPath = path => Defender.DefenderBlocksCheck.CleanPath(path, profiles),
                OutOfTime = () => clock.Elapsed - appStart >= PerApp || clock.Elapsed - started >= Total,
                Revision = revision,
            };
            if (scriptRuns != null && scriptRuns.TryGetValue(appId, out var script)) { context.ScriptRun = script; }
            try
            {
                result[appId] = policies.TryGetValue(appId, out var policy) ? Check(policy, context) : new DetectionCheck { AppId = appId, Problem = "no policy list of this app in the IME logs of the last " + Days.ToString(CultureInfo.InvariantCulture) + " days" };
            }
            catch (Exception ex)
            {
                result[appId] = new DetectionCheck { AppId = appId, Problem = "the check failed (" + ex.GetType().Name + ")" };
            }
        }
        return result;
    }

    /// <summary>Checks the rules of one policy (at most <see cref="MaxRules"/>).</summary>
    public static DetectionCheck Check(DetectionPolicy policy, Context context)
    {
        var check = new DetectionCheck { AppId = policy.AppId, ListUtc = policy.Utc, Total = policy.Rules.Count };
        if (policy.Rules.Count == 0) { check.Problem = "the app's policy holds no detection rule this check can read"; return check; }
        var index = 0;
        foreach (var (type, body) in policy.Rules.Take(MaxRules))
        {
            index++;
            DetectionRuleResult result;
            if (body == null && type != 3) { result = new DetectionRuleResult { Kind = KindOf(type), What = KindOf(type) + " rule", Found = "the rule could not be read" }; }
            else
            {
                result = type switch
                {
                    0 => Registry(body, context),
                    1 => Msi(body, context),
                    2 => File(body, context),
                    3 => Script(context),
                    _ => new DetectionRuleResult { Kind = "other", What = "rule type " + type.ToString(CultureInfo.InvariantCulture), Found = "a rule type this check does not know" },
                };
            }
            result.Index = index;
            result.What = Cut(result.What);
            result.Found = Cut(result.Found);
            for (var i = 0; i < result.NearMisses.Count; i++) { result.NearMisses[i] = Cut(result.NearMisses[i]); }
            check.Rules.Add(result);
        }
        check.CutShort = context.CutShort;
        return check;
    }

    private static string KindOf(int type) => type switch { 0 => "registry", 1 => "msi", 2 => "file", 3 => "script", _ => "other" };

    // --- Registry -----------------------------------------------------------------------------

    private static readonly Dictionary<int, string> RegistryTypes = new() { [1] = "exists", [2] = "does not exist", [3] = "string", [4] = "integer", [5] = "version" };

    private static DetectionRuleResult Registry(JsonNode body, Context context)
    {
        var result = new DetectionRuleResult { Kind = "registry" };
        var path = Text(body, "Path").Trim();
        var valueName = Text(body, "KeyName");
        var type = Int(body, "DetectionType") ?? 0;
        var op = Int(body, "Operator") ?? 0;
        var want = Text(body, "DetectionValue");
        var view32 = Bool(body, "Check32BitOn64System") && context.Probe.Is64BitWindows;
        if (path.StartsWith("Registry::", StringComparison.OrdinalIgnoreCase)) { path = path.Substring("Registry::".Length); }
        var cut = path.IndexOf('\\');
        var hive = (cut < 0 ? path : path.Substring(0, cut)).ToUpperInvariant();
        var rest = cut < 0 ? "" : path.Substring(cut + 1).Trim('\\');
        var shownHive = hive switch { "HKEY_LOCAL_MACHINE" or "HKLM" => "HKLM", "HKEY_CURRENT_USER" or "HKCU" => "HKCU", _ => hive };
        var shown = shownHive + (rest.Length > 0 ? "\\" + rest : "");
        var typeWord = RegistryTypes.TryGetValue(type, out var word) ? word : "type " + type.ToString(CultureInfo.InvariantCulture);
        result.What = "registry " + shown + (valueName.Length > 0 ? ", value " + valueName : "") + " (" + typeWord
            + (type >= 3 && type <= 5 ? " " + Operator(op) + " " + want : "") + ")" + (view32 ? " [32-bit view]" : "");
        if (shownHive == "HKCU") { result.Found = "not checked: a per-user rule"; return result; }
        if (shownHive != "HKLM") { result.Found = "not checked: a registry hive this check does not read"; return result; }
        if (!RegistryTypes.ContainsKey(type)) { result.Found = "not checked: a rule type this check does not know"; return result; }

        var probe = context.Probe;
        var exists = probe.KeyExists(view32, rest);
        if (exists == null) { result.Found = "not checked: the key could not be read"; return result; }
        if (exists == false)
        {
            result.Found = "the key does not exist";
            result.Result = type == 2 ? Pass : Fail;
            if (result.Result == Pass) { return result; }
            result.NearMissWord = "key";
            var segments = rest.Split(KeySeparator, StringSplitOptions.RemoveEmptyEntries);
            var parent = segments.Length > 1 ? string.Join("\\", segments.Take(segments.Length - 1)) : null;
            result.ParentMissing = parent != null && probe.KeyExists(view32, parent) == false
                && (!probe.Is64BitWindows || probe.KeyExists(!view32, parent) == false);
            if (context.Probe.Is64BitWindows && probe.KeyExists(!view32, rest) == true)
            {
                result.NearMisses.Add(shown + " in the " + (view32 ? "64-bit" : "32-bit") + " view (check the rule's 32-bit setting)");
            }
            foreach (var view in context.Probe.Is64BitWindows ? new[] { view32, !view32 } : new[] { view32 })
            {
                if (result.NearMisses.Count >= MaxNearMisses) { break; }
                foreach (var hit in Near(segments, (chosen, _) => context.Open() ? probe.SubKeyNames(view, string.Join("\\", chosen)) : null, context))
                {
                    if (result.NearMisses.Count >= MaxNearMisses) { break; }
                    var hitPath = string.Join("\\", hit.Names);
                    var holds = valueName.Length > 0 && probe.Value(view, hitPath, valueName) is DetectionValue held ? ", holds the value " + valueName + " (" + held.Kind + ")" : "";
                    result.NearMisses.Add("HKLM\\" + hitPath + (view != view32 ? " in the " + (view ? "32-bit" : "64-bit") + " view" : "") + " (" + Typos(hit.Cost) + holds + ")");
                }
            }
            result.NothingThere = result.NearMisses.Count == 0;
            return result;
        }

        var names = probe.ValueNames(view32, rest) ?? Array.Empty<string>();
        var hasValue = valueName.Length == 0 || names.Contains(valueName, StringComparer.OrdinalIgnoreCase);
        switch (type)
        {
            case 1:
                result.Result = hasValue ? Pass : Fail;
                result.Found = valueName.Length == 0 ? "the key exists" : hasValue ? "the value exists" : "the key exists, the value does not";
                if (!hasValue) { SimilarValues(result, probe, view32, rest, names, valueName); }
                return result;
            case 2:
                result.Result = hasValue ? Fail : Pass;
                result.Found = valueName.Length == 0 ? "the key exists" : hasValue ? "the value exists" : "the key exists, the value does not";
                return result;
        }
        if (valueName.Length == 0 && !names.Contains(""))
        {
            // A comparing rule without a value name reads the key's default value.
            result.Result = Fail;
            result.Found = "the key's default value is not set";
            return result;
        }
        if (!hasValue)
        {
            result.Result = Fail;
            result.Found = "the key exists, the value does not";
            SimilarValues(result, probe, view32, rest, names, valueName);
            return result;
        }
        var value = probe.Value(view32, rest, valueName);
        if (value == null) { result.Found = "the value could not be read"; return result; }
        result.Found = "the value is " + Show(value.Data) + " (" + value.Kind + ")";
        var (outcome, note) = Compare(type, op, value, want);
        result.Result = outcome;
        if (note.Length > 0) { result.Found += "; " + note; }
        return result;
    }

    private static void SimilarValues(DetectionRuleResult result, IDetectionProbe probe, bool view32, string key, IReadOnlyList<string> names, string wanted)
    {
        result.NearMissWord = "value name";
        var limit = PerName(wanted);
        foreach (var (name, cost) in names.Select(n => (n, Distance(n, wanted, limit))).Where(c => c.Item2 >= 1 && c.Item2 <= limit)
            .OrderBy(c => c.Item2).ThenBy(c => c.n, StringComparer.OrdinalIgnoreCase).Take(MaxNearMisses))
        {
            var kind = probe.Value(view32, key, name)?.Kind ?? "";
            result.NearMisses.Add(name + " (" + Typos(cost) + (kind.Length > 0 ? ", " + kind : "") + ")");
        }
    }

    /// <summary>
    /// A registry rule's comparison: a string (3), an integer (4: a REG_SZ that holds a whole number
    /// is compared as a number, with a note) or a version (5: at least major.minor). Returns the
    /// result and a note.
    /// </summary>
    internal static (string Result, string Note) Compare(int type, int op, DetectionValue value, string want)
    {
        var text = Number(value.Data) ?? value.Data switch
        {
            string s => s,
            string[] many => string.Join(";", many),
            _ => null,
        };
        switch (type)
        {
            case 3:
                if (text == null) { return (NotChecked, "a value of this type is not compared as a string"); }
                return Outcome(Order(string.Compare(text, want ?? "", StringComparison.OrdinalIgnoreCase), op));
            case 4:
                if (!decimal.TryParse((want ?? "").Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var wanted) || wanted != decimal.Truncate(wanted)) { return (NotChecked, "the rule's value is not a whole number"); }
                var isNumber = value.Kind is "REG_DWORD" or "REG_QWORD";
                if (text == null || !decimal.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var actual) || actual != decimal.Truncate(actual))
                {
                    return (Fail, "the value is not a whole number");
                }
                var compared = Outcome(Order(actual.CompareTo(wanted), op));
                return isNumber ? compared : (compared.Result, "an integer rule on a " + value.Kind + " value: the number in it is compared");
            case 5:
                if (!TryVersion(want, out var wantVersion)) { return (NotChecked, "the rule's value is not a version"); }
                if (text == null || !TryVersion(text, out var actualVersion)) { return (Fail, "the value is not a version (at least major.minor)"); }
                return Outcome(Order(actualVersion.CompareTo(wantVersion), op));
            default:
                return (NotChecked, "");
        }
    }

    private static (string Result, string Note) Outcome(bool? passes) => passes switch
    {
        true => (Pass, ""),
        false => (Fail, ""),
        _ => (NotChecked, "an operator this check does not know"),
    };

    /// <summary>Whether a comparison result meets the rule's operator (1 =, 2 &lt;&gt;, 4 &gt;, 5 &gt;=, 8 &lt;, 9 &lt;=); null for another operator.</summary>
    internal static bool? Order(int comparison, int op) => op switch
    {
        1 => comparison == 0,
        2 => comparison != 0,
        4 => comparison > 0,
        5 => comparison >= 0,
        8 => comparison < 0,
        9 => comparison <= 0,
        _ => null,
    };

    internal static string Operator(int op) => op switch { 1 => "=", 2 => "<>", 4 => ">", 5 => ">=", 8 => "<", 9 => "<=", _ => "operator " + op.ToString(CultureInfo.InvariantCulture) };

    /// <summary>A version of at least major.minor; a part left out counts as 0, so 1.2 equals 1.2.0.0.</summary>
    internal static bool TryVersion(string text, out Version version)
    {
        if (!Version.TryParse((text ?? "").Trim(), out var parsed)) { version = null; return false; }
        version = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0), Math.Max(parsed.Revision, 0));
        return true;
    }

    /// <summary>
    /// A REG_DWORD or REG_QWORD as Windows stores it: unsigned (the registry API hands them over as
    /// signed int and long, so 0xFFFFFFFF would read -1); null for any other data.
    /// </summary>
    private static string Number(object data) => data switch
    {
        int i => unchecked((uint)i).ToString(CultureInfo.InvariantCulture),
        long l => unchecked((ulong)l).ToString(CultureInfo.InvariantCulture),
        _ => null,
    };

    private static string Show(object data)
    {
        var text = data switch
        {
            null => "empty",
            int or long => Number(data),
            string s => "\"" + s + "\"",
            string[] many => "\"" + string.Join("; ", many) + "\"",
            byte[] => "binary data",
            _ => "a value",
        };
        return text.Length > 100 ? text.Substring(0, 100) + "...\"" : text;
    }

    // --- File or folder -----------------------------------------------------------------------

    private static DetectionRuleResult File(JsonNode body, Context context)
    {
        var result = new DetectionRuleResult { Kind = "file", NearMissWord = "path" };
        var type = Int(body, "DetectionType") ?? 0;
        var op = Int(body, "Operator") ?? 0;
        var want = Text(body, "DetectionValue");
        var view32 = Bool(body, "Check32BitOn64System") && context.Probe.Is64BitWindows;
        var rawFolder = Text(body, "Path").Trim();
        var item = Text(body, "FileOrFolderName").Trim();
        var raw = rawFolder.TrimEnd('\\') + (item.Length > 0 ? "\\" + item : "");
        var condition = type switch
        {
            1 => "exists",
            4 => "version " + Operator(op) + " " + want,
            _ => "rule type " + type.ToString(CultureInfo.InvariantCulture),
        };
        var full = ExpandPath(raw, view32, context.Environment, out var problem);
        result.What = "file or folder " + (full == null ? raw : context.ShowPath(full)) + " (" + condition + ")" + (view32 ? " [32-bit]" : "");
        if (full == null) { result.Found = "not checked: " + problem; return result; }
        var kind = context.Probe.PathKind(full);
        switch (kind)
        {
            case DetectionPathKind.Link:
                result.Found = "not checked: the path passes a link, which is never followed";
                return result;
            case DetectionPathKind.Unreadable:
                result.Found = "not checked: the path could not be read";
                return result;
            case DetectionPathKind.Missing:
                result.Found = "it does not exist";
                if (type is not (1 or 4))
                {
                    // Only "exists" and "version" are compared: what another type number means is not verified.
                    result.Found += "; this rule type is not compared";
                    return result;
                }
                result.Result = Fail;
                if (MachineDetectionProbe.Split(full, out var root, out var parts))
                {
                    foreach (var hit in Near(parts, (chosen, last) =>
                    {
                        if (!context.Open()) { return null; }
                        var entries = context.Probe.List(root + string.Join("\\", chosen));
                        return entries?.Where(e => !e.IsLink && (last || e.IsFolder)).Select(e => e.Name).ToList();
                    }, context).Take(MaxNearMisses))
                    {
                        result.NearMisses.Add(context.ShowPath(root + string.Join("\\", hit.Names)) + " (" + Typos(hit.Cost) + ")");
                    }
                }
                result.NothingThere = result.NearMisses.Count == 0;
                var cut = full.TrimEnd('\\').LastIndexOf('\\');
                result.ParentMissing = cut > 2 && context.Probe.PathKind(full.Substring(0, cut)) == DetectionPathKind.Missing;
                return result;
        }
        result.Found = kind == DetectionPathKind.Folder ? "a folder exists" : "a file exists";
        switch (type)
        {
            case 1:
                result.Result = Pass;
                return result;
            case 4:
                if (!TryVersion(want, out var wanted)) { result.Found += "; the rule's value is not a version"; return result; }
                var read = kind == DetectionPathKind.File ? context.Probe.FileVersion(full) : null;
                if (read == null || !TryVersion(read.ToString(), out var version)) { result.Found += "; its version could not be read"; return result; }
                result.Found = "the file's version is " + version.ToString();
                result.Result = Order(version.CompareTo(wanted), op) switch { true => Pass, false => Fail, _ => NotChecked };
                return result;
            default:
                result.Found += "; this rule type is not compared";
                return result;
        }
    }

    /// <summary>
    /// A file rule's path with its environment variables expanded as the engine (SYSTEM) has them;
    /// for a 32-bit rule on 64-bit Windows as a 32-bit process sees it: %ProgramFiles% and
    /// %CommonProgramFiles% are their (x86) folders, and the system folder is redirected as WOW64
    /// redirects it (<see cref="Redirect32"/>). Null with the reason for a per-user variable or one
    /// that is not set.
    /// </summary>
    internal static string ExpandPath(string path, bool view32, Func<string, string> environment, out string problem)
    {
        problem = "";
        var text = path ?? "";
        if (view32)
        {
            text = ReplaceToken(text, "%ProgramFiles%", "%ProgramFiles(x86)%");
            text = ReplaceToken(text, "%CommonProgramFiles%", "%CommonProgramFiles(x86)%");
        }
        var expanded = Expand(text, environment, out problem);
        return expanded == null || !view32 ? expanded : Redirect32(expanded, environment);
    }

    /// <summary>The folders below System32 that WOW64 does not redirect.</summary>
    private static readonly string[] Wow64Exempt = { "catroot", "catroot2", "driverstore", "logfiles", "spool", @"drivers\etc" };

    /// <summary>
    /// A path as a 32-bit process on 64-bit Windows reaches it: the Windows folder's System32 is
    /// SysWOW64, except the folders WOW64 leaves alone (catroot, catroot2, DriverStore, drivers\etc,
    /// LogFiles, spool), and Sysnative is the real System32. Any other path is unchanged.
    /// </summary>
    internal static string Redirect32(string path, Func<string, string> environment)
    {
        var windows = (environment?.Invoke("windir") ?? environment?.Invoke("SystemRoot") ?? "").TrimEnd('\\');
        if (windows.Length == 0) { return path; }
        string Below(string folder) =>
            path.Equals(folder, StringComparison.OrdinalIgnoreCase) ? "" :
            path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase) ? path.Substring(folder.Length + 1) : null;
        if (Below(windows + @"\Sysnative") is string native) { return windows + @"\System32" + (native.Length > 0 ? "\\" + native : ""); }
        if (Below(windows + @"\System32") is not string rest) { return path; }
        if (Wow64Exempt.Any(e => rest.Equals(e, StringComparison.OrdinalIgnoreCase) || rest.StartsWith(e + "\\", StringComparison.OrdinalIgnoreCase))) { return path; }
        return windows + @"\SysWOW64" + (rest.Length > 0 ? "\\" + rest : "");
    }

    private static string Expand(string text, Func<string, string> environment, out string problem)
    {
        problem = "";
        var expanded = new StringBuilder(text.Length + 32);
        var at = 0;
        while (at < text.Length)
        {
            var open = text.IndexOf('%', at);
            var close = open < 0 ? -1 : text.IndexOf('%', open + 1);
            if (open < 0 || close < 0) { expanded.Append(text, at, text.Length - at); break; }
            expanded.Append(text, at, open - at);
            var name = text.Substring(open + 1, close - open - 1);
            if (PerUserVariables.Contains(name, StringComparer.OrdinalIgnoreCase)) { problem = "a per-user rule"; return null; }
            var value = environment?.Invoke(name);
            if (string.IsNullOrEmpty(value)) { problem = "the variable %" + name + "% is not set for the service"; return null; }
            expanded.Append(value.TrimEnd('\\'));
            at = close + 1;
        }
        return expanded.ToString();
    }

    /// <summary>Every <paramref name="token"/> in <paramref name="text"/> replaced, ignoring case.</summary>
    private static string ReplaceToken(string text, string token, string by)
    {
        var result = new StringBuilder(text.Length + 16);
        var at = 0;
        while (true)
        {
            var found = text.IndexOf(token, at, StringComparison.OrdinalIgnoreCase);
            if (found < 0) { return result.Append(text, at, text.Length - at).ToString(); }
            result.Append(text, at, found - at).Append(by);
            at = found + token.Length;
        }
    }

    // --- MSI ----------------------------------------------------------------------------------

    private static DetectionRuleResult Msi(JsonNode body, Context context)
    {
        var result = new DetectionRuleResult { Kind = "msi" };
        var code = Text(body, "ProductCode").Trim();
        var want = Text(body, "ProductVersion").Trim();
        var op = Int(body, "ProductVersionOperator") ?? 0;
        var compares = want.Length > 0 && op > 0;
        result.What = "MSI product " + code + (compares ? " (version " + Operator(op) + " " + want + ")" : " (installed)");
        var product = context.Probe.MsiProduct(code);
        if (product.State == -2) { result.Found = "not checked: the product code is not valid"; return result; }
        if (product.State != 5)
        {
            result.Result = Fail;
            result.Found = "Windows Installer: " + product.State switch
            {
                -1 => "the product is not known",
                1 => "advertised, not installed",
                2 => "installed for another user or absent",
                _ => "state " + product.State.ToString(CultureInfo.InvariantCulture),
            };
            result.NothingThere = product.State == -1;
            return result;
        }
        result.Found = "Windows Installer: installed" + (product.Version.Length > 0 ? ", version " + product.Version : "");
        if (!compares) { result.Result = Pass; return result; }
        if (!TryVersion(want, out var wanted) || !TryVersion(product.Version, out var actual)) { result.Found += "; the versions cannot be compared"; return result; }
        result.Result = Order(actual.CompareTo(wanted), op) switch { true => Pass, false => Fail, _ => NotChecked };
        return result;
    }

    // --- Script -------------------------------------------------------------------------------

    private static DetectionRuleResult Script(Context context)
    {
        // The script itself is never read or run: its newest run in the IME log stands for it.
        var result = new DetectionRuleResult { Kind = "script", What = "detection script" };
        var run = context.ScriptRun;
        if (run == null) { result.Found = "not run here; no run of it in the IME log"; return result; }
        if (run.Revision >= 0 && context.Revision >= 0 && run.Revision != context.Revision)
        {
            result.Found = "not run here; its last run in the IME log is of another revision";
            return result;
        }
        if (run.Refused)
        {
            // The script never ran: what it would find is not known. The IME runs a requirement script from
            // the same file name and its agent log does not say which one this was.
            result.Found = run.Kind == ImeDetectionRun.DetectionKind
                ? "Windows PowerShell refused to run the detection script: " + RefusalText(run.Refusal)
                : "Windows PowerShell refused to run the script from this file (the detection script, or the requirement script, which uses the same file name): " + RefusalText(run.Refusal);
            return result;
        }
        var exit = run.ExitCode is int code ? "exited with code " + code.ToString(CultureInfo.InvariantCulture) : "has no exit code in the log";
        var output = run.Output switch { true => "wrote output", false => "wrote no output", _ => "has no output in the log" };
        result.Found = "its last run " + exit + " and " + output + (run.Error == true ? ", and wrote an error" : "");
        if (run.MayBeRequirement)
        {
            // Not checked: the run may have been the requirement script's, which says nothing about the app being there.
            result.Found = "the last run from this file " + exit + " and " + output + (run.Error == true ? ", and wrote an error" : "")
                + "; the app also has a requirement script with the same file name, and the IME logs no longer say which one ran";
            return result;
        }
        if (run.NotPresent) { result.Result = Fail; }
        else if (run.ExitCode == 0 && run.Output == true) { result.Result = Pass; }
        return result;
    }

    /// <summary>Why PowerShell refused an app's script, as a sentence ending in a period.</summary>
    public static string RefusalText(string refusal) => refusal switch
    {
        "unsigned" => "the script is not signed, and a policy on this device runs only signed scripts.",
        "disabled" => "running scripts is disabled on this device.",
        "language" => "it ran in ConstrainedLanguage mode and could not finish.",
        _ => "a security policy on this device blocked it.",
    };

    // --- Near misses --------------------------------------------------------------------------

    /// <summary>A path a typo or more away from the rule's: its names from the root down and its typos in all.</summary>
    internal sealed class NearHit
    {
        public List<string> Names { get; set; }
        public int Cost { get; set; }
    }

    /// <summary>
    /// Existing paths that differ from <paramref name="wanted"/> by typos on one or more levels: per
    /// level at most <see cref="MaxEditsPerName"/> (one for a name of at most <see cref="ShortName"/>
    /// characters), <see cref="MaxEditsInPath"/> in all, best first, at most <see cref="MaxNearMisses"/>.
    /// <paramref name="names"/> lists a level's names below the chosen ones (and whether it is the last
    /// level), counting the listing against the context's limits; null stops that branch.
    /// </summary>
    internal static List<NearHit> Near(IReadOnlyList<string> wanted, Func<IReadOnlyList<string>, bool, IReadOnlyList<string>> names, Context context)
    {
        var hits = new List<NearHit>();
        if (wanted == null || wanted.Count == 0 || wanted.Count > MaxDepth) { return hits; }
        var chosen = new List<string>();
        void Walk(int cost)
        {
            if (hits.Count >= MaxCollected) { return; }
            var level = chosen.Count;
            if (level == wanted.Count)
            {
                if (cost > 0) { hits.Add(new NearHit { Names = chosen.ToList(), Cost = cost }); }
                return;
            }
            var list = names(chosen, level == wanted.Count - 1);
            if (list == null) { return; }
            var limit = Math.Min(PerName(wanted[level]), MaxEditsInPath - cost);
            var candidates = list.Select(n => (Name: n, Cost: Distance(n, wanted[level], limit)))
                .Where(c => c.Cost <= limit).OrderBy(c => c.Cost).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var candidate in candidates)
            {
                chosen.Add(candidate.Name);
                Walk(cost + candidate.Cost);
                chosen.RemoveAt(chosen.Count - 1);
                if (hits.Count >= MaxCollected || context.CutShort) { return; }
            }
        }
        Walk(0);
        return hits.OrderBy(h => h.Cost).ThenBy(h => string.Join("\\", h.Names), StringComparer.OrdinalIgnoreCase).Take(MaxNearMisses).ToList();
    }

    /// <summary>The typos a name may have: <see cref="MaxEditsPerName"/>, or one for a short name.</summary>
    internal static int PerName(string name) => (name ?? "").Length <= ShortName ? 1 : MaxEditsPerName;

    /// <summary>
    /// The typos between two names, ignoring case: a letter added, left out, changed, or two letters
    /// swapped (each one typo). Above <paramref name="max"/> it returns <paramref name="max"/> + 1.
    /// </summary>
    internal static int Distance(string a, string b, int max)
    {
        a = (a ?? "").ToLowerInvariant();
        b = (b ?? "").ToLowerInvariant();
        if (Math.Abs(a.Length - b.Length) > max) { return max + 1; }
        var before = new int[b.Length + 1];
        var previous = new int[b.Length + 1];
        var row = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) { previous[j] = j; }
        for (var i = 1; i <= a.Length; i++)
        {
            row[0] = i;
            var best = row[0];
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                var value = Math.Min(Math.Min(previous[j] + 1, row[j - 1] + 1), previous[j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) { value = Math.Min(value, before[j - 2] + 1); }
                row[j] = value;
                best = Math.Min(best, value);
            }
            if (best > max) { return max + 1; }
            var swap = before;
            before = previous;
            previous = row;
            row = swap;
        }
        return Math.Min(previous[b.Length], max + 1);
    }

    private static string Typos(int cost) => cost == 1 ? "1 typo" : cost.ToString(CultureInfo.InvariantCulture) + " typos";

    // --- Words --------------------------------------------------------------------------------

    /// <summary>
    /// One rule in a sentence: "Rule 2 of 3 fails: registry HKLM\SOFTWARE\Contoso\DetectionRule\ContosoNotes
    /// (exists): the key does not exist; a similar key exists: HKLM\SOFTWARE\Contoso\DetectionRules\ContosoNotes (1 typo)."
    /// </summary>
    public static string Line(DetectionRuleResult rule, int total)
    {
        var verb = rule.Result switch { Pass => "passes", Fail => "fails", _ => "not checked" };
        var line = string.Format(CultureInfo.InvariantCulture, "Rule {0} of {1} {2}: {3}: {4}", rule.Index, Math.Max(total, rule.Index), verb, rule.What, rule.Found);
        if (rule.NearMisses.Count == 1) { line += "; a similar " + rule.NearMissWord + " exists: " + rule.NearMisses[0]; }
        else if (rule.NearMisses.Count > 1) { line += "; similar " + Plural(rule.NearMissWord) + " exist: " + string.Join(", ", rule.NearMisses); }
        return line.TrimEnd('.') + ".";
    }

    private static string Plural(string word) => word switch { "key" => "keys", "path" => "paths", "value name" => "value names", _ => word };

    private static string Cut(string text)
    {
        var clean = RunContext.PlainText(text ?? "");
        return clean.Length > MaxText ? clean.Substring(0, MaxText - 3) + "..." : clean;
    }

    // --- JSON helpers -------------------------------------------------------------------------

    private static string Text(JsonNode node, string name) => node?.Get(name) is JsonNode n && n.Kind != JsonNode.NodeKind.Null ? n.AsText() ?? "" : "";

    private static int? Int(JsonNode node, string name)
    {
        var text = Text(node, name).Trim();
        return int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    private static bool Bool(JsonNode node, string name)
    {
        var text = Text(node, name).Trim();
        return string.Equals(text, "True", StringComparison.OrdinalIgnoreCase) || text == "1";
    }
}

/// <summary>
/// "The installer stopped at once": an install that started and ended within
/// <see cref="MaxSeconds"/> seconds with exit code 0, while every detection rule failed, nothing any
/// of them looks for exists on this device (no near miss, the search not cut short), and for every
/// registry and file rule not even the key or folder it lies in exists. Then the package may well be
/// incomplete, not only its detection rule. Kept conservative: every part must be proven, from the IME
/// log's newest attempt and the rule check; a fast installer that wrote somewhere close by is not named.
/// </summary>
public static class InstallerStoppedAtOnce
{
    /// <summary>The longest install, from its start to its success in the IME log, that counts as stopping at once.</summary>
    public const int MaxSeconds = 5;

    /// <summary>Whether the attempt and the check show an installer that stopped at once; the seconds it took when they do.</summary>
    public static int? Seconds(ImeAppAttempt attempt, DetectionCheck check)
    {
        if (attempt?.InstallStartUtc is not DateTime start || attempt.InstallDoneUtc is not DateTime done || done < start) { return null; }
        if (attempt.ExitCode != "0" || attempt.Detected == true) { return null; }
        var seconds = (done - start).TotalSeconds;
        if (seconds > MaxSeconds) { return null; }
        if (check == null || !check.NothingNear) { return null; }
        return (int)Math.Floor(seconds);
    }
}
