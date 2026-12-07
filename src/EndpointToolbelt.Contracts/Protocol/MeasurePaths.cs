using System;
using System.Collections.Generic;

namespace EndpointToolbelt.Protocol;

/// <summary>
/// The folder paths one disk space measurement may name (<see cref="Request.ClosedPaths"/>). The
/// service checks them before it accepts the request, and the engine checks them again before it
/// reads anything. A path is a plain full path on the requested drive, below its root: no relative
/// path, no device or UNC path, no "." or ".." part, no empty part, no character Windows does not
/// allow in a name. A list holds no path twice.
/// </summary>
public static class MeasurePaths
{
    /// <summary>The most paths one request may name.</summary>
    public const int MaxPerRequest = 200;

    /// <summary>The longest path, in characters (the longest path Windows can open).</summary>
    public const int MaxPathChars = 32767;

    /// <summary>The path is a plain full path below the root of drive <paramref name="drive"/> ("C").</summary>
    public static bool IsValid(string drive, string path)
    {
        if (drive == null || drive.Length != 1 || path == null || path.Length < 4 || path.Length > MaxPathChars) { return false; }
        if (char.ToUpperInvariant(path[0]) != char.ToUpperInvariant(drive[0]) || path[1] != ':' || path[2] != '\\') { return false; }
        var start = 3;
        for (var i = 3; i <= path.Length; i++)
        {
            if (i < path.Length && path[i] != '\\')
            {
                var c = path[i];
                if (c < 0x20 || c == '/' || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|') { return false; }
                continue;
            }
            var length = i - start;
            // An empty part (a doubled or a trailing backslash), "." and ".." are refused.
            if (length == 0) { return false; }
            if (length <= 2 && path[start] == '.' && (length == 1 || path[start + 1] == '.')) { return false; }
            start = i + 1;
        }
        return true;
    }

    /// <summary>
    /// Null when <paramref name="paths"/> is a list a measurement may take for drive
    /// <paramref name="drive"/>: at least one path and at most <see cref="MaxPerRequest"/>, each valid,
    /// none twice. Otherwise the reason, in plain words.
    /// </summary>
    public static string Problem(string drive, IList<string> paths)
    {
        if (paths == null || paths.Count == 0) { return "Name the folders to measure."; }
        if (paths.Count > MaxPerRequest) { return "Too many folders in one request."; }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (!IsValid(drive, path)) { return "A folder to measure is not a full path on the chosen drive."; }
            if (!seen.Add(path)) { return "A folder to measure is named twice."; }
        }
        return null;
    }
}
