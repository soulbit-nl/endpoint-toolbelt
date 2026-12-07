using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EndpointToolbelt.Platform;

namespace EndpointToolbelt.App.Core;

/// <summary>
/// What the disk analysis may scan: a fixed local drive, or a folder on one. A folder that belongs
/// to another user, or to the profile storage Windows keeps apart, is never a target: the analysis
/// shows such a folder's size, never what is in it.
/// </summary>
internal static class DiskTarget
{
    /// <summary>The most folder names suggested while a path is typed.</summary>
    public const int MaxSuggestions = 200;

    /// <summary>
    /// The folder to scan for what the user typed or picked: a drive root as "C:\", a folder without
    /// a trailing backslash. Null with the reason, in the user's words, when it cannot be scanned.
    /// </summary>
    public static string Resolve(string typed, IEnumerable<string> fixedRoots, HashSet<string> closed, out string problem)
    {
        problem = null;
        var text = typed?.Trim().Trim('"');
        if (string.IsNullOrEmpty(text))
        {
            problem = "Choose a drive, or type the path of a folder.";
            return null;
        }
        if (text.Length == 2 && text[1] == ':') { text += "\\"; }
        if (text.StartsWith(@"\\", StringComparison.Ordinal) || text.Length < 3 || text[1] != ':' || text[2] != '\\')
        {
            problem = @"Type a full path on a local drive, such as C:\Users\Public.";
            return null;
        }
        var path = DiskScopes.Normal(text);
        var root = path == null ? null : Path.GetPathRoot(path);
        if (path == null || root == null || !(fixedRoots ?? Enumerable.Empty<string>()).Any(r => string.Equals(r, root, StringComparison.OrdinalIgnoreCase)))
        {
            problem = "Only folders on this device's own fixed drives can be scanned.";
            return null;
        }
        if (IsClosedOrInside(closed, path))
        {
            problem = "This folder belongs to another user or to Windows' profile storage. Scan the whole drive to see its size.";
            return null;
        }
        return path;
    }

    /// <summary>True when the path is a closed folder or lies inside one.</summary>
    public static bool IsClosedOrInside(HashSet<string> closed, string path)
    {
        if (closed == null || string.IsNullOrEmpty(path)) { return false; }
        var trimmed = path.Length > 3 ? path.TrimEnd('\\') : path;
        foreach (var folder in closed)
        {
            if (string.Equals(folder, trimmed, StringComparison.OrdinalIgnoreCase)) { return true; }
            var prefix = folder.EndsWith("\\", StringComparison.Ordinal) ? folder : folder + "\\";
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { return true; }
        }
        return false;
    }

    /// <summary>
    /// The folders to offer while a path is typed: the folders in the typed path's folder whose name
    /// starts with what follows its last backslash. None inside a closed folder, judged on the
    /// folder the typed path names on its long names, reached without passing a link; a closed folder itself is offered
    /// by name (the scan shows it too), with nothing below it. A path with "/" or ".." offers nothing.
    /// </summary>
    /// <param name="finalPath">
    /// The folder a path names, spelled with its long names and reached without passing a link, or null
    /// when that fails (nothing is offered then). Without it the path is judged as typed.
    /// </param>
    public static List<string> Suggest(string typed, HashSet<string> closed, Func<string, IEnumerable<string>> folderNames, Func<string, string> finalPath = null)
    {
        var result = new List<string>();
        var text = typed?.TrimStart('"');
        if (string.IsNullOrEmpty(text) || folderNames == null) { return result; }
        if (text.IndexOf('/') >= 0 || text.IndexOf("..", StringComparison.Ordinal) >= 0) { return result; }
        var cut = text.LastIndexOf('\\');
        if (cut < 2 || text[1] != ':' || text[2] != '\\') { return result; }
        var parent = text.Substring(0, cut + 1);
        var start = text.Substring(cut + 1);
        if (IsClosedOrInside(closed, parent) || IsClosedOrInside(closed, DiskScopes.Normal(parent))) { return result; }
        if (finalPath != null)
        {
            string real;
            try
            {
                real = finalPath(parent);
                if (real != null && real.StartsWith(@"\\?\", StringComparison.Ordinal)) { real = real.Substring(4); }
                real = real != null && real.Length >= 3 && real[1] == ':' ? DiskScopes.Normal(real) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return result;
            }
            if (real == null || IsClosedOrInside(closed, real)) { return result; }
        }
        IEnumerable<string> names;
        try { names = folderNames(parent) ?? Enumerable.Empty<string>(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return result;
        }
        foreach (var name in names.Where(n => n.StartsWith(start, StringComparison.OrdinalIgnoreCase)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            result.Add(parent + name);
            if (result.Count >= MaxSuggestions) { break; }
        }
        return result;
    }

    /// <summary>The names of the folders in a folder, under the user's own rights; links are left out.</summary>
    public static IEnumerable<string> FolderNames(string folder)
    {
        var info = new DirectoryInfo(folder);
        return info.EnumerateDirectories()
            .Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0)
            .Select(d => d.Name)
            .ToList();
    }
}
