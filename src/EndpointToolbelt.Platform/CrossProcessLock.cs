using System;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace EndpointToolbelt.Platform;

/// <summary>
/// A named mutex that the service and its engines share: several engines run at once (a change
/// beside reads), each in its own process, and some state is read and written by more than one of
/// them (the cooldown stamps, the shared log file). Held for a few milliseconds around such a step.
/// <para>
/// As SYSTEM the mutex is <c>Global\</c> and only SYSTEM may open it. A mutex of that name another
/// account created first (a standard user can create a global mutex) is not trusted and not waited
/// for: the step then goes on without it, which is what it did before several engines could run,
/// so planting the name gains nothing but cannot block the service either. Outside SYSTEM (a
/// development run, the tests) the mutex is <c>Local\</c> with the default security.
/// </para>
/// </summary>
public sealed class CrossProcessLock : IDisposable
{
    private static readonly bool IsSystem = RunsAsSystem();

    private Mutex _mutex;

    private CrossProcessLock(Mutex mutex) => _mutex = mutex;

    /// <summary>The lock is held. False when it could not be had in time or was not trusted.</summary>
    public bool Held => _mutex != null;

    /// <summary>The full name of the mutex for <paramref name="name"/> (letters, digits, dots and dashes).</summary>
    public static string FullName(string name) => (IsSystem ? @"Global\" : @"Local\") + "EndpointToolbelt." + name;

    /// <summary>A name for a lock per file: the same for every spelling of the same path.</summary>
    public static string ForPath(string prefix, string path)
    {
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(Encoding.UTF8.GetBytes((path ?? "").ToUpperInvariant()));
        var sb = new StringBuilder(prefix).Append('.');
        for (var i = 0; i < 12; i++) { sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture)); }
        return sb.ToString();
    }

    /// <summary>
    /// Waits at most <paramref name="timeout"/> for the lock. Never throws: when the lock cannot be
    /// had (timeout, a mutex someone else planted, an error) the returned lock is not
    /// <see cref="Held"/> and the caller goes on without it; <paramref name="warn"/> says why.
    /// </summary>
    public static CrossProcessLock Acquire(string name, TimeSpan timeout, Action<string> warn = null)
    {
        Mutex mutex = null;
        try
        {
            mutex = Open(FullName(name), out var problem);
            if (mutex == null)
            {
                warn?.Invoke("The lock " + name + " was not used: " + problem + ".");
                return new CrossProcessLock(null);
            }
            bool owned;
            try { owned = mutex.WaitOne(timeout); }
            catch (AbandonedMutexException) { owned = true; } // its holder ended; the lock is ours now
            if (!owned)
            {
                mutex.Dispose();
                warn?.Invoke("The lock " + name + " was not free in time; going on without it.");
                return new CrossProcessLock(null);
            }
            return new CrossProcessLock(mutex);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or System.IO.IOException or ArgumentException)
        {
            mutex?.Dispose();
            warn?.Invoke("The lock " + name + " was not used: " + ex.Message);
            return new CrossProcessLock(null);
        }
    }

    private static Mutex Open(string fullName, out string problem)
    {
        problem = null;
        if (!IsSystem) { return new Mutex(false, fullName); }
        var security = new MutexSecurity();
        security.SetOwner(WellKnownSids.LocalSystem);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new MutexAccessRule(WellKnownSids.LocalSystem, MutexRights.FullControl, AccessControlType.Allow));
        var mutex = new Mutex(false, fullName, out var created, security);
        if (created) { return mutex; }
        // It existed: trusted only when SYSTEM owns it (another engine or the service made it).
        var owner = mutex.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        if (owner != null && owner.Equals(WellKnownSids.LocalSystem)) { return mutex; }
        mutex.Dispose();
        problem = "a mutex of that name belongs to another account";
        return null;
    }

    private static bool RunsAsSystem()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User != null && identity.User.Equals(WellKnownSids.LocalSystem);
        }
        catch (System.Security.SecurityException) { return false; }
    }

    public void Dispose()
    {
        var mutex = Interlocked.Exchange(ref _mutex, null);
        if (mutex == null) { return; }
        try { mutex.ReleaseMutex(); }
        catch (ApplicationException) { } // not held by this thread
        mutex.Dispose();
    }
}
