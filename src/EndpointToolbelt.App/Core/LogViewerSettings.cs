using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Threading;

namespace EndpointToolbelt.App.Core;

/// <summary>The tones a highlight rule can give a row.</summary>
public enum HighlightTone
{
    Red,
    Orange,
    Green,
    Blue,
    Purple,
}

/// <summary>A row the search <see cref="Search"/> matches is shown in <see cref="Tone"/>.</summary>
public sealed class HighlightRule
{
    public string Search { get; set; } = "";

    public HighlightTone Tone { get; set; }

    private LogQuery _query;

    /// <summary>The rule's search, read once.</summary>
    public LogQuery Query => _query ??= LogQuery.Parse(Search);

    public bool Same(HighlightRule other) => other != null && other.Tone == Tone && string.Equals(other.Search, Search, StringComparison.Ordinal);

    public override string ToString() => Tone + ": " + Search;
}

/// <summary>A log that was open in a tab, to open it again in the next session.</summary>
public sealed class LogTabState
{
    public string Path { get; set; } = "";

    /// <summary>The encoding chosen: 0 automatic, then UTF-8, UTF-16 LE, UTF-16 BE and the system code page.</summary>
    public int Encoding { get; set; }

    /// <summary>The part of a large file shown, from 0; -1 for its end, which is followed.</summary>
    public int Page { get; set; } = -1;

    public string Filter { get; set; } = "";

    public bool FindMode { get; set; }

    public string Search { get; set; } = "";

    /// <summary>The file lines of the bookmarked entries.</summary>
    public List<int> Bookmarks { get; } = new();
}

/// <summary>
/// What the log viewer keeps between sessions for this user: the highlight rules, the tabs that
/// were open and the files opened last. One line per item, fields separated by tabs, in the user's own data folder; a line
/// that cannot be read is skipped, and limits keep the file small.
/// </summary>
public sealed class LogViewerSettings
{
    public const string FileName = "logviewer.txt";

    public const int MaxRules = 50;

    public const int MaxTabs = 16;

    public const int MaxBookmarks = 200;

    public const int MaxRecent = 10;

    private const int MaxField = LogQuery.MaxLength;

    public List<HighlightRule> Rules { get; } = new();

    public List<LogTabState> Tabs { get; } = new();

    /// <summary>The files the user opened last, newest first.</summary>
    public List<string> Recent { get; } = new();

    /// <summary>Puts files in front of the recent ones, in their order; each is there once, the oldest go first.</summary>
    public void AddRecent(IEnumerable<string> paths)
    {
        var all = (paths ?? Enumerable.Empty<string>()).Concat(Recent).Where(p => (p ?? "").Trim().Length > 0 && p.Length <= MaxPath)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxRecent).ToList();
        Recent.Clear();
        Recent.AddRange(all);
    }

    /// <summary>When the user last cleared the recent files, in UTC ticks: a file opened before that stays off the list.</summary>
    public long RecentCleared { get; set; }

    /// <summary>Puts files on the recent list that were opened at <paramref name="openedUtc"/>, unless the list was cleared since.</summary>
    public void AddRecent(IEnumerable<string> paths, DateTime openedUtc)
    {
        // A moment of clearing that lies ahead comes from a clock set back since, and says nothing.
        if (openedUtc.Ticks > RecentCleared || RecentCleared > DateTime.UtcNow.Ticks) { AddRecent(paths); }
    }

    /// <summary>Empties the recent files, also of the files another viewer is still checking.</summary>
    public void ClearRecent()
    {
        Recent.Clear();
        RecentCleared = DateTime.UtcNow.Ticks;
    }

    /// <summary>
    /// The highlight rules after a change in one viewer, with what another viewer added or removed since
    /// the change began (<paramref name="before"/>) kept too.
    /// </summary>
    public static List<HighlightRule> MergeRules(IReadOnlyList<HighlightRule> before, IReadOnlyList<HighlightRule> mine, IReadOnlyList<HighlightRule> stored)
    {
        bool In(IReadOnlyList<HighlightRule> rules, HighlightRule rule) => rules.Any(r => r.Same(rule));
        return mine.Where(r => In(stored, r) || !In(before, r)).Concat(stored.Where(r => !In(before, r) && !In(mine, r))).Take(MaxRules).ToList();
    }

    /// <summary>The tab that was in front, by its place in <see cref="Tabs"/>.</summary>
    public int Current { get; set; }

    public static LogViewerSettings Parse(IEnumerable<string> lines)
    {
        var settings = new LogViewerSettings();
        foreach (var raw in lines ?? Enumerable.Empty<string>())
        {
            var fields = (raw ?? "").TrimEnd('\r').Split('\t');
            switch (fields[0])
            {
                case "highlight" when fields.Length >= 3 && settings.Rules.Count < MaxRules && IsName(fields[1])
                    && Enum.TryParse<HighlightTone>(fields[1], out var tone) && Enum.IsDefined(typeof(HighlightTone), tone) && fields[2].Trim().Length > 0:
                    settings.Rules.Add(new HighlightRule { Tone = tone, Search = Cap(fields[2]) });
                    break;
                case "tab" when fields.Length >= 7 && settings.Tabs.Count < MaxTabs && fields[1].Trim().Length > 0 && fields[1].Length <= MaxPath:
                    var tab = new LogTabState
                    {
                        Path = Cap(fields[1]),
                        Encoding = Number(fields[2], 0, 4, 0),
                        Page = Number(fields[3], -1, int.MaxValue, -1),
                        // A file has only the filters its window shows: Findings and Changes belong to a run.
                        Filter = IsName(fields[4]) && Enum.TryParse<LogFilter>(fields[4], out var filter) && filter is LogFilter.All or LogFilter.WarningsAndErrors or LogFilter.Errors ? fields[4] : "",
                        FindMode = fields[5] == "1",
                        Search = Cap(fields[6]),
                    };
                    if (fields.Length >= 8)
                    {
                        foreach (var mark in fields[7].Split(',').Take(MaxBookmarks))
                        {
                            if (int.TryParse(mark, NumberStyles.None, CultureInfo.InvariantCulture, out var line) && line > 0) { tab.Bookmarks.Add(line); }
                        }
                    }
                    settings.Tabs.Add(tab);
                    break;
                case "recent" when fields.Length >= 2 && settings.Recent.Count < MaxRecent && fields[1].Trim().Length > 0 && fields[1].Length <= MaxPath
                    && !settings.Recent.Contains(fields[1], StringComparer.OrdinalIgnoreCase):
                    settings.Recent.Add(fields[1]);
                    break;
                case "cleared" when fields.Length >= 2:
                    settings.RecentCleared = long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ? ticks : 0;
                    break;
                case "current" when fields.Length >= 2:
                    settings.Current = Number(fields[1], 0, MaxTabs - 1, 0);
                    break;
            }
        }
        if (settings.Current >= settings.Tabs.Count) { settings.Current = 0; }
        return settings;
    }

    public string Format()
    {
        var text = new StringBuilder();
        foreach (var rule in Rules.Take(MaxRules))
        {
            text.Append("highlight\t").Append(rule.Tone).Append('\t').Append(Clean(rule.Search)).Append("\r\n");
        }
        // A path longer than a saved path may be is not saved at all: a shortened path names another file.
        var saved = Tabs.Where(t => (t.Path ?? "").Length is > 0 and <= MaxPath).Take(MaxTabs).ToList();
        foreach (var tab in saved)
        {
            text.Append("tab\t").Append(Clean(tab.Path)).Append('\t')
                .Append(tab.Encoding.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(tab.Page.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(Clean(tab.Filter)).Append('\t')
                .Append(tab.FindMode ? "1" : "0").Append('\t')
                .Append(Clean(tab.Search)).Append('\t')
                .Append(string.Join(",", tab.Bookmarks.Take(MaxBookmarks).Select(b => b.ToString(CultureInfo.InvariantCulture))))
                .Append("\r\n");
        }
        // The tab in front, counted among the tabs that are saved.
        var current = Current >= 0 && Current < Tabs.Count ? saved.IndexOf(Tabs[Current]) : -1;
        if (saved.Count > 0) { text.Append("current\t").Append(Math.Max(0, current).ToString(CultureInfo.InvariantCulture)).Append("\r\n"); }
        foreach (var path in Recent.Where(p => (p ?? "").Length is > 0 and <= MaxPath).Take(MaxRecent))
        {
            text.Append("recent\t").Append(Clean(path)).Append("\r\n");
        }
        if (RecentCleared > 0) { text.Append("cleared\t").Append(RecentCleared.ToString(CultureInfo.InvariantCulture)).Append("\r\n"); }
        return text.ToString();
    }

    /// <summary>The longest file path a tab or a recent file keeps.</summary>
    public const int MaxPath = 1000;

    /// <summary>The most bytes of the settings file read.</summary>
    public const int MaxFileBytes = 1024 * 1024;

    /// <summary>Where the settings are kept; tests use a folder of their own.</summary>
    internal static string FolderOverride { get; set; }

    private static string Folder() => FolderOverride ?? UserFiles.DataFolder();

    /// <summary>The settings of this user; empty when there are none or they cannot be read.</summary>
    public static LogViewerSettings Load() => TryLoad(out var settings) ? settings : new LogViewerSettings();

    /// <summary>
    /// Reads the settings while no other viewer writes them. True with empty settings when there are none
    /// yet; false, with empty settings, when the file that is there cannot be read whole.
    /// </summary>
    public static bool TryLoad(out LogViewerSettings settings)
    {
        LogViewerSettings read = null;
        var done = Alone(() => Read(out read));
        settings = done ? read : new LogViewerSettings();
        return done;
    }

    /// <summary>
    /// Reads the settings, changes them and writes them, with every other log viewer of this user
    /// waiting meanwhile, so none of them writes back what another just changed. False, with nothing
    /// written, when the file that is there cannot be read, or another viewer holds it for too long.
    /// </summary>
    public static bool Update(Action<LogViewerSettings> change)
    {
        if (change == null) { throw new ArgumentNullException(nameof(change)); }
        return Alone(() =>
        {
            if (!Read(out var settings)) { return false; }
            change(settings);
            return settings.Save();
        });
    }

    // Runs a step on the settings file while every other viewer of this user waits; false when the step fails or another one holds the file for too long.
    private static bool Alone(Func<bool> step)
    {
        try
        {
            using var gate = new Mutex(false, "EndpointToolbelt.LogViewerSettings");
            bool held;
            try { held = gate.WaitOne(TimeSpan.FromSeconds(2)); }
            // The viewer that held it ended: its file is whole, because a save replaces it in one step.
            catch (AbandonedMutexException) { held = true; }
            if (!held) { return false; }
            try { return step(); }
            finally { gate.ReleaseMutex(); }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            return false;
        }
    }

    // True with empty settings when there is no file yet; false when the file is there and cannot be read.
    private static bool Read(out LogViewerSettings settings)
    {
        settings = new LogViewerSettings();
        try
        {
            // One handle, read within the limit, whatever the file's length says.
            using var stream = new FileStream(Path.Combine(Folder(), FileName), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var bytes = new byte[MaxFileBytes + 1];
            var got = 0;
            int n;
            while (got < bytes.Length && (n = stream.Read(bytes, got, bytes.Length - got)) > 0) { got += n; }
            // Too large, or not the text a save writes: not a file this version can change without losing some of it.
            if (got > MaxFileBytes) { return false; }
            settings = Parse(new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, 0, got).Split('\n'));
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or DecoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>
    /// Writes the settings of this user; false when the file cannot be written. The text goes to a
    /// new file of a unique name that this save creates itself, which then takes the place of the
    /// settings file, so no file that was there before is written through.
    /// </summary>
    public bool Save()
    {
        string temp = null;
        try
        {
            var folder = Folder();
            temp = Path.Combine(folder, FileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
            var bytes = new UTF8Encoding(false).GetBytes(Format());
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
            }
            var target = Path.Combine(folder, FileName);
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    if (File.Exists(target)) { File.Replace(temp, target, null); } else { File.Move(temp, target); }
                    break;
                }
                // A virus scanner or a backup holds the file for a moment.
                catch (IOException) when (attempt < 3) { Thread.Sleep(50); }
            }
            temp = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
        finally
        {
            if (temp != null)
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException) { }
            }
        }
    }

    // A plain enum name: no number and no list of names.
    private static bool IsName(string text) => text.Length > 0 && text.All(char.IsLetter);

    private static string Clean(string value) => Cap((value ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '));

    private static string Cap(string value) => value.Length > MaxField ? value.Substring(0, MaxField) : value;

    private static int Number(string text, int min, int max, int fallback)
        => int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) && n >= min && n <= max ? n : fallback;
}
