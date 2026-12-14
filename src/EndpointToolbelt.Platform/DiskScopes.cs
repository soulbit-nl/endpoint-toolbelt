using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace EndpointToolbelt.Platform
{
    /// <summary>
    /// The folders the disk space analysis never opens for a user, whatever the user's rights: the
    /// other users' profiles and the profile storage of FSLogix. The analysis shows such a folder
    /// by its name and size only. The app and the engine use the same list, so both draw the
    /// same line.
    /// </summary>
    public static class DiskScopes
    {
        // The FSLogix settings that can name a folder holding profile data: the container locations
        // under the Profiles and ODFC keys, and the Cloud Cache's local cache, write cache and proxy
        // folders, which its two services keep under their own Parameters keys, and the folder of
        // its logs, which name the users whose profiles it loaded.
        internal static readonly string[] StorageKeys =
        {
            @"SOFTWARE\FSLogix\Profiles", @"SOFTWARE\Policies\FSLogix\ODFC", @"SOFTWARE\FSLogix\Apps", @"SOFTWARE\FSLogix\Logging",
            @"SYSTEM\CurrentControlSet\Services\frxccd\Parameters", @"SYSTEM\CurrentControlSet\Services\frxccds\Parameters",
        };
        internal static readonly string[] StorageValues = { "VHDLocations", "CCDLocations", "CacheDirectory", "WriteCacheDirectory", "ProxyDirectory", "ProfileDirectory", "DiffDiskParentFolderPath", "LogDir" };
        private static readonly TimeSpan RegexLimit = TimeSpan.FromSeconds(1);

        /// <summary>
        /// The closed folders for the user with <paramref name="ownSid"/>: every profile in the
        /// profile list but the user's own, every folder of the profiles' folder but the user's own
        /// and Public, and the FSLogix storage folders. Full paths without a trailing backslash.
        /// </summary>
        /// <exception cref="DiskScopesUnreadableException">Windows refused a read of the profile list or of the FSLogix settings.</exception>
        public static HashSet<string> Closed(string ownSid) => Closed(ownSid, MachineSubKeys, MachineValue);

        internal const string ProfileListKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";

        /// <summary>
        /// As <see cref="Closed(string)"/>, with the reads of the local machine's registry handed in:
        /// <paramref name="subKeys"/> gives a key's subkey names (null when the key is missing) and
        /// <paramref name="value"/> a value (null when it is missing), expanded or raw. A read that
        /// Windows refuses ends the list: without it the folders of other users cannot be told apart,
        /// so the caller scans and measures nothing rather than open one of them.
        /// </summary>
        internal static HashSet<string> Closed(string ownSid, Func<string, string[]> subKeys, Func<string, string, bool, object> value)
        {
            try
            {
                return ClosedFrom(ownSid, subKeys, value);
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                throw new DiskScopesUnreadableException(ex);
            }
        }

        private static string[] MachineSubKeys(string key)
        {
            using var opened = Registry.LocalMachine.OpenSubKey(key);
            return opened?.GetSubKeyNames();
        }

        private static object MachineValue(string key, string name, bool expand)
        {
            using var opened = Registry.LocalMachine.OpenSubKey(key);
            return opened?.GetValue(name, null, expand ? RegistryValueOptions.None : RegistryValueOptions.DoNotExpandEnvironmentNames);
        }

        private static HashSet<string> ClosedFrom(string ownSid, Func<string, string[]> subKeys, Func<string, string, bool, object> value)
        {
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sids = subKeys(ProfileListKey);
            string own = null;
            if (sids != null)
            {
                foreach (var sid in sids)
                {
                    if (!(value(ProfileListKey + @"\" + sid, "ProfileImagePath", true) is string path) || path.Length == 0) { continue; }
                    var full = Normal(Environment.ExpandEnvironmentVariables(path));
                    if (full == null) { continue; }
                    if (string.Equals(sid, ownSid, StringComparison.OrdinalIgnoreCase)) { own = full; }
                    else { roots.Add(full); }
                }
                if (value(ProfileListKey, "ProfilesDirectory", true) is string parent && Normal(Environment.ExpandEnvironmentVariables(parent)) is string folder && Directory.Exists(folder))
                {
                    var shared = Normal(Environment.GetEnvironmentVariable("PUBLIC") ?? "");
                    try
                    {
                        foreach (var sibling in Directory.GetDirectories(folder))
                        {
                            var full = Normal(sibling);
                            if (full == null || string.Equals(full, own, StringComparison.OrdinalIgnoreCase) || string.Equals(full, shared, StringComparison.OrdinalIgnoreCase)) { continue; }
                            roots.Add(full);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
            AddStorageSettings(roots, (key, name) => value(key, name, false));
            var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (programData.Length > 0) { roots.Add(Normal(Path.Combine(programData, "FSLogix"))); }
            roots.Remove(null);
            return roots;
        }

        /// <summary>
        /// Adds the local folders the FSLogix settings name. <paramref name="read"/> gives the raw
        /// value (a string, a list of strings, or null) of a value name under a key of the local
        /// machine, without expanding its variables.
        /// </summary>
        internal static void AddStorageSettings(HashSet<string> roots, Func<string, string, object> read)
        {
            foreach (var key in StorageKeys)
            {
                foreach (var name in StorageValues)
                {
                    var raw = read(key, name);
                    foreach (var value in raw as string[] ?? (raw is string single ? new[] { single } : Array.Empty<string>()))
                    {
                        AddStorageRoots(roots, value);
                    }
                }
            }
        }

        /// <summary>
        /// Adds the local folders an FSLogix location setting names (several separated by ";", a
        /// cloud-cache entry as "type=...,connectionString=..."). A location below a per-user
        /// variable adds its fixed parent; a network or cloud location adds nothing.
        /// </summary>
        public static void AddStorageRoots(HashSet<string> roots, string value)
        {
            if (roots == null || string.IsNullOrWhiteSpace(value)) { return; }
            foreach (var part in Split(value, ';'))
            {
                var location = StoragePath(part);
                if (string.IsNullOrEmpty(location) || location.StartsWith("|", StringComparison.Ordinal)) { continue; }
                foreach (var variable in new[] { "ProgramData", "SystemDrive", "SystemRoot" })
                {
                    var replacement = Environment.GetEnvironmentVariable(variable) ?? "";
                    location = Regex.Replace(location, "%" + variable + "%", _ => replacement, RegexOptions.IgnoreCase, RegexLimit);
                }
                var variableIndex = location.IndexOf('%');
                if (variableIndex >= 0)
                {
                    var separator = location.LastIndexOf('\\', variableIndex);
                    if (separator < 0) { continue; }
                    location = location.Substring(0, separator + 1);
                }
                if (location.StartsWith(@"\\", StringComparison.Ordinal) || !Path.IsPathRooted(location)) { continue; }
                var full = Normal(location);
                if (full != null && full.Length > 3) { roots.Add(full); }
            }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        private static extern uint GetLongPathNameW(string shortPath, [System.Runtime.InteropServices.Out] char[] longPath, uint length);

        private static string LongName(string path)
        {
            var buffer = new char[1024];
            var length = GetLongPathNameW(path, buffer, (uint)buffer.Length);
            return length > 0 && length < buffer.Length ? new string(buffer, 0, (int)length) : path;
        }

        /// <summary>A full local path without a trailing backslash (a drive root keeps it); null when it is not one.</summary>
        public static string Normal(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) { return null; }
            try
            {
                var full = Path.GetFullPath(path.Trim().Trim('"'));
                // A short (8.3) name in the registry would not match the long name a listing returns.
                if (full.IndexOf('~') >= 0) { full = LongName(full); }
                return full.Length > 3 ? full.TrimEnd('\\') : full;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
            {
                return null;
            }
        }

        private static IEnumerable<string> Split(string value, char delimiter)
        {
            var start = 0;
            var quoted = false;
            for (var i = 0; i < value.Length; i++)
            {
                if (value[i] == '"') { quoted = !quoted; }
                else if (!quoted && value[i] == delimiter)
                {
                    yield return value.Substring(start, i - start).Trim();
                    start = i + 1;
                }
            }
            yield return value.Substring(start).Trim();
        }

        private static string StoragePath(string entry)
        {
            if (!entry.StartsWith("type=", StringComparison.OrdinalIgnoreCase) &&
                !entry.StartsWith("connectionString=", StringComparison.OrdinalIgnoreCase) &&
                !entry.StartsWith("name=", StringComparison.OrdinalIgnoreCase))
            {
                return entry.Trim('"');
            }
            string provider = null, location = null;
            foreach (var field in Split(entry, ','))
            {
                var equals = field.IndexOf('=');
                if (equals < 0) { continue; }
                var key = field.Substring(0, equals).Trim();
                var value = field.Substring(equals + 1).Trim().Trim('"');
                if (key.Equals("type", StringComparison.OrdinalIgnoreCase)) { provider = value; }
                if (key.Equals("connectionString", StringComparison.OrdinalIgnoreCase)) { location = value; }
            }
            return string.Equals(provider, "azure", StringComparison.OrdinalIgnoreCase) ? null : location;
        }

        /// <summary>True when <paramref name="path"/> is one of the closed folders.</summary>
        public static bool IsClosed(HashSet<string> closed, string path) => closed != null && path != null && closed.Contains(path.Length > 3 ? path.TrimEnd('\\') : path);

        /// <summary>The drive root of a drive letter ("C" gives "C:\"); null for anything that is no single letter.</summary>
        public static string RootOf(string letter) =>
            letter != null && letter.Length == 1 && char.IsLetter(letter[0]) && letter[0] < 128 ? char.ToUpperInvariant(letter[0]) + @":\" : null;

        /// <summary>The fixed local drives the analysis offers, by root ("C:\").</summary>
        public static IReadOnlyList<DriveInfo> FixedDrives() =>
            DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && Ready(d)).ToList();

        private static bool Ready(DriveInfo drive)
        {
            try { return drive.IsReady; }
            catch (IOException) { return false; }
        }
    }

    /// <summary>
    /// Windows refused a read of the profile list or of the FSLogix settings, so the folders that
    /// belong to other users or to profile storage are not known. The disk space analysis then
    /// scans and measures nothing.
    /// </summary>
    public sealed class DiskScopesUnreadableException : Exception
    {
        public DiskScopesUnreadableException(Exception inner)
            : base("The list of folders that belong to other users could not be read.", inner)
        {
        }
    }
}
