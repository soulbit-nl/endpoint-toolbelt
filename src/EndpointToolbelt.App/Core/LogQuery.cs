using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace EndpointToolbelt.App.Core;

/// <summary>
/// The log viewer's search. Plain words must all appear (in any order); OR between words keeps an
/// entry that has either side; a word with a minus in front (or NOT before it) must not appear;
/// a minus before a number is part of it, so a negative error code is found; "quoted words" are one phrase; component:, type: (or level:), id: and line: look in that field
/// only; /pattern/ is a regular expression. Case is ignored everywhere. One plain word works as it
/// always did: the entry's text, ID or component contains it.
/// </summary>
public sealed class LogQuery
{
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(250);

    /// <summary>The longest search read; the rest is left out and the search says so.</summary>
    public const int MaxLength = 1000;

    /// <summary>The most words and patterns in one search.</summary>
    public const int MaxTerms = 32;

    /// <summary>The longest regular expression accepted.</summary>
    public const int MaxPatternLength = 300;

    /// <summary>How long one pass over the entries may take before the search stops and says so.</summary>
    public static readonly TimeSpan PassBudget = TimeSpan.FromSeconds(3);


    // Groups joined by OR; within a group every term must hold.
    private readonly List<List<Term>> _groups = new();

    private LogQuery(string text)
    {
        Text = text;
    }

    /// <summary>The search as typed.</summary>
    public string Text { get; }

    /// <summary>True when the search keeps every entry.</summary>
    public bool IsEmpty => _groups.All(g => g.Count == 0);

    /// <summary>Why the search could not be read in full (a bad pattern), or empty.</summary>
    public string Problem { get; private set; } = "";

    /// <summary>
    /// Starts one matching job: a pass over entries with its own time budget, so a filter or a
    /// find that runs later never inherits an earlier job's clock or its stop.
    /// </summary>
    public LogQueryPass Begin() => new(this);

    private sealed class Term
    {
        public bool Not;
        public string Field = "";
        public string Value = "";
        public Regex Pattern;
    }

    public static LogQuery Parse(string text)
    {
        text ??= "";
        var query = new LogQuery(text.Length > MaxLength ? text.Substring(0, MaxLength) : text);
        if (text.Length > MaxLength) { query.Problem = "Only the first " + MaxLength + " characters of the search are used."; }
        var terms = 0;
        var group = new List<Term>();
        query._groups.Add(group);
        var negate = false;
        foreach (var token in Tokens(query.Text))
        {
            if (!token.Quoted && token.Value == "OR")
            {
                if (group.Count > 0)
                {
                    group = new List<Term>();
                    query._groups.Add(group);
                }
                continue;
            }
            if (!token.Quoted && token.Value == "NOT")
            {
                negate = true;
                continue;
            }
            if (!token.Quoted && token.Value == "AND") { continue; }
            if (++terms > MaxTerms)
            {
                query.Problem = "Only the first " + MaxTerms + " words of the search are used.";
                break;
            }
            var term = new Term { Not = negate };
            negate = false;
            var value = token.Value;
            if (!token.Quoted && value.Length > 1 && value[0] == '-' && (char.IsLetter(value[1]) || value[1] == '/'))
            {
                term.Not = !term.Not;
                value = value.Substring(1);
            }
            if (!token.Quoted && value.Length > MaxPatternLength + 2 && value[0] == '/' && value[value.Length - 1] == '/')
            {
                query.Problem = "A pattern longer than " + MaxPatternLength + " characters is searched as text.";
            }
            else if (!token.Quoted && value.Length > 2 && value[0] == '/' && value[value.Length - 1] == '/')
            {
                try
                {
                    term.Pattern = new Regex(value.Substring(1, value.Length - 2), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Limit);
                }
                catch (ArgumentException)
                {
                    query.Problem = "The pattern " + value + " is not a valid regular expression; it is searched as text.";
                }
            }
            if (term.Pattern == null && !token.Quoted)
            {
                var colon = value.IndexOf(':');
                if (colon > 0 && colon < value.Length - 1)
                {
                    var field = value.Substring(0, colon).ToLowerInvariant();
                    if (field is "component" or "type" or "level" or "id" or "line")
                    {
                        term.Field = field == "level" ? "type" : field;
                        value = value.Substring(colon + 1);
                    }
                }
            }
            term.Value = value;
            if (value.Length > 0 || term.Pattern != null) { group.Add(term); }
        }
        query._groups.RemoveAll(g => g.Count == 0);
        if (query._groups.Count == 0) { query._groups.Add(new List<Term>()); }
        return query;
    }

    /// <summary>Whether the entry matches the search.</summary>
    /// <summary>Whether the entry matches, without a time budget (one entry, or a test).</summary>
    public bool Matches(LogEntry entry) => Begin().Matches(entry);

    internal bool Matches(LogEntry entry, LogQueryPass pass)
    {
        if (entry == null || pass.Stopped) { return false; }
        if (IsEmpty) { return true; }
        if (pass.Elapsed > PassBudget)
        {
            pass.Stop("The search took longer than " + PassBudget.TotalSeconds + " seconds and stopped, so the results are incomplete; make it narrower.");
            return false;
        }
        return _groups.Any(g => g.Count > 0 && g.All(t => Holds(t, entry, pass) != t.Not));
    }

    private static bool Holds(Term term, LogEntry entry, LogQueryPass pass)
    {
        if (term.Pattern != null)
        {
            if (pass.Stopped) { return false; }
            try
            {
                return term.Pattern.IsMatch(entry.FullText) || term.Pattern.IsMatch(entry.Component) || term.Pattern.IsMatch(entry.Id);
            }
            catch (RegexMatchTimeoutException)
            {
                pass.Stop("The pattern /" + term.Pattern + "/ took too long on one entry, so the search stopped and the results are incomplete; make the pattern simpler.");
                return false;
            }
        }
        switch (term.Field)
        {
            case "component":
                return Contains(entry.Component, term.Value);
            case "type":
                return string.Equals(entry.Word, term.Value, StringComparison.OrdinalIgnoreCase)
                    || (term.Value.Equals("warn", StringComparison.OrdinalIgnoreCase) && entry.Kind == LogKind.Warning)
                    || (term.Value.Equals("err", StringComparison.OrdinalIgnoreCase) && entry.Kind == LogKind.Error);
            case "id":
                return Contains(entry.Id, term.Value);
            case "line":
                return entry.Line > 0 && entry.Line.ToString(System.Globalization.CultureInfo.InvariantCulture) == term.Value;
            default:
                return Contains(entry.FullText, term.Value) || Contains(entry.Id, term.Value) || Contains(entry.Component, term.Value);
        }
    }

    private static bool Contains(string text, string value) => (text ?? "").IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;

    private readonly struct Token
    {
        public Token(string value, bool quoted)
        {
            Value = value;
            Quoted = quoted;
        }

        public string Value { get; }
        public bool Quoted { get; }
    }

    private static IEnumerable<Token> Tokens(string text)
    {
        var at = 0;
        while (at < text.Length)
        {
            while (at < text.Length && char.IsWhiteSpace(text[at])) { at++; }
            if (at >= text.Length) { yield break; }
            var negate = text[at] == '-' && at + 1 < text.Length && text[at + 1] == '"';
            var start = negate ? at + 1 : at;
            if (text[start] == '"')
            {
                var end = text.IndexOf('"', start + 1);
                var phrase = end < 0 ? text.Substring(start + 1) : text.Substring(start + 1, end - start - 1);
                at = end < 0 ? text.Length : end + 1;
                if (negate) { yield return new Token("NOT", false); }
                yield return new Token(phrase, true);
                continue;
            }
            var sb = new StringBuilder();
            if (text[at] == '/')
            {
                // A pattern runs to its closing slash, spaces included.
                var close = text.IndexOf('/', at + 1);
                if (close > at + 1)
                {
                    yield return new Token(text.Substring(at, close - at + 1), false);
                    at = close + 1;
                    continue;
                }
            }
            while (at < text.Length && !char.IsWhiteSpace(text[at])) { sb.Append(text[at++]); }
            yield return new Token(sb.ToString(), false);
        }
    }
}

/// <summary>
/// One matching job of a <see cref="LogQuery"/>: its own clock and its own stop. A pass that stops
/// (out of time, or a pattern too slow) matches nothing more and says why; its results are incomplete.
/// </summary>
public sealed class LogQueryPass
{
    private readonly LogQuery _query;
    // The time this pass spent matching, and nothing else: other passes and other work in between do not count.
    private readonly System.Diagnostics.Stopwatch _clock = new();

    internal LogQueryPass(LogQuery query)
    {
        _query = query;
    }

    public bool Stopped { get; private set; }

    /// <summary>Why the pass stopped; empty while it runs.</summary>
    public string Problem { get; private set; } = "";

    internal TimeSpan Elapsed => _clock.Elapsed;

    // A pass that ran out of time matches nothing more: a NOT term must not count an unread entry as a match.
    public bool Matches(LogEntry entry)
    {
        if (Stopped) { return false; }
        _clock.Start();
        try
        {
            return _query.Matches(entry, this) && !Stopped;
        }
        finally
        {
            _clock.Stop();
        }
    }

    internal void Stop(string why)
    {
        Stopped = true;
        Problem = why;
    }
}
