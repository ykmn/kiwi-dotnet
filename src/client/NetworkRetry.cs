using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;

internal sealed class RetryDeferredException : IOException
{
    public RetryDeferredException() : base("Connection retry is deferred") { }
}

internal sealed class RetrySchedule
{
    private long failureStart = -1;
    private long nextAttempt;
    private bool probing;
    private bool suspended;
    private bool wakePending;
    private bool wakeInFlight;
    private bool expediteAfterProbe;
    private bool shutdown;

    public bool IsSuspended(long now)
    {
        if (shutdown) return false;
        if (failureStart >= 0 && now - failureStart >= 10800000) suspended = true;
        return suspended;
    }

    public bool TryBegin(long now, bool settingsProbe = true)
    {
        if (IsSuspended(now))
        {
            if (!settingsProbe || !wakePending || probing) return false;
            wakePending = false;
            wakeInFlight = true;
            probing = true;
            return true;
        }
        if (failureStart >= 0 && (probing || now < nextAttempt)) return false;
        if (failureStart >= 0) probing = true;
        return true;
    }

    public void Failed(long now)
    {
        if (failureStart < 0) failureStart = now;
        if (IsSuspended(now)) { probing = false; wakePending = false; wakeInFlight = false; return; }
        long elapsed = now - failureStart;
        nextAttempt = now + (shutdown ? 15000 : elapsed < 10000 ? 1000 : elapsed < 310000 ? 15000 : 1800000);
        probing = false;
        if (expediteAfterProbe) { nextAttempt = now; expediteAfterProbe = false; }
    }

    public void Succeeded() { failureStart = -1; nextAttempt = 0; probing = false; suspended = false; wakePending = false; wakeInFlight = false; expediteAfterProbe = false; }
    public bool WakeInFlight { get { return wakeInFlight; } }
    public void Wake(long now)
    {
        if (IsSuspended(now)) { if (!probing) wakePending = true; }
        else if (failureStart >= 0) { if (probing) expediteAfterProbe = true; else nextAttempt = now; }
    }
    public void BeginShutdown(long now)
    {
        shutdown = true;
        suspended = false;
        wakePending = wakeInFlight = probing = expediteAfterProbe = false;
        nextAttempt = now;
    }
    public int Delay(long now)
    {
        if (IsSuspended(now)) return wakePending && !probing ? 0 : Int32.MaxValue;
        long remaining = Math.Max(0, nextAttempt - now);
        if (failureStart >= 0) remaining = Math.Min(remaining, Math.Max(0, failureStart + 10800000 - now));
        return (int)Math.Min(Int32.MaxValue, remaining);
    }
    public bool IsOffline { get { return failureStart >= 0; } }
}

internal static class NetworkRetry
{
    private static readonly object Gate = new object();
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly RetrySchedule Schedule = new RetrySchedule();
    private static bool enabled;
#if KIWI_TESTING
    private static long testOffset;
    public static void AdvanceForTesting(long milliseconds) { lock (Gate) { testOffset += milliseconds; } }
    private static long Now { get { return Clock.ElapsedMilliseconds + testOffset; } }
#else
    private static long Now { get { return Clock.ElapsedMilliseconds; } }
#endif

    public static void Enable() { lock (Gate) { Schedule.Succeeded(); enabled = true; } }
    public static bool IsOffline { get { lock (Gate) { return enabled && Schedule.IsOffline; } } }
    public static bool IsSuspended { get { lock (Gate) { return enabled && Schedule.IsSuspended(Now); } } }
    public static void Wake() { lock (Gate) { if (enabled) Schedule.Wake(Now); } }
    public static void BeginShutdown() { lock (Gate) { if (enabled) Schedule.BeginShutdown(Now); } }
    public static void Complete() { lock (Gate) { if (enabled && !Schedule.IsSuspended(Now)) Schedule.Succeeded(); } }
    public static bool WakeInFlight { get { lock (Gate) { return enabled && Schedule.WakeInFlight; } } }
    public static void SettingsSucceeded() { lock (Gate) { if (enabled && (!Schedule.IsSuspended(Now) || Schedule.WakeInFlight)) Schedule.Succeeded(); } }
    public static void Failed() { lock (Gate) { if (enabled) Schedule.Failed(Now); } }

    public static void Connect(TcpClient client, string host, int port, bool settingsProbe = false)
    {
        lock (Gate) { if (enabled && !Schedule.TryBegin(Now, settingsProbe)) throw new RetryDeferredException(); }
        var pending = client.BeginConnect(host, port, null, null);
        using (pending.AsyncWaitHandle)
            if (!pending.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(5))) throw new IOException("Connection timed out");
        client.EndConnect(pending);
    }
}
