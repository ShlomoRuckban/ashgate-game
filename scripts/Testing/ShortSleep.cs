using System;
using System.Runtime.InteropServices;
using Godot;

namespace Ashgate.Testing;

/// <summary>
/// Sleeps of about a millisecond, for a paced bot. On Windows a plain sleep lasts a whole timer tick (about 15.6 ms;
/// measured: one wake-up a frame, also after <c>timeBeginPeriod(1)</c>), so it waits on a high-resolution waitable
/// timer (Windows 10 1803 and later); elsewhere <c>OS.DelayUsec</c> is already fine.
/// </summary>
public sealed class ShortSleep : IDisposable
{
    private const uint HighResolution = 0x2;
    private const uint TimerAllAccess = 0x1F0003;
    private const uint Infinite = 0xFFFFFFFF;

    private IntPtr _timer;

    public ShortSleep()
    {
        if (OperatingSystem.IsWindows()) _timer = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, HighResolution, TimerAllAccess);
    }

    /// <summary>False when the high-resolution timer couldn't be made (older Windows): sleeps are then whole ticks.</summary>
    public bool Fine => !OperatingSystem.IsWindows() || _timer != IntPtr.Zero;

    public void Sleep(ulong usec)
    {
        if (_timer == IntPtr.Zero)
        {
            OS.DelayUsec((int)usec);
            return;
        }
        // Negative: relative, in 100 ns units.
        var due = -(long)usec * 10;
        if (SetWaitableTimer(_timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) WaitForSingleObject(_timer, Infinite);
        else OS.DelayUsec((int)usec);
    }

    public void Dispose()
    {
        if (_timer == IntPtr.Zero) return;
        CloseHandle(_timer);
        _timer = IntPtr.Zero;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, IntPtr name, uint flags, uint access);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(IntPtr timer, ref long dueTime, int period, IntPtr completion, IntPtr arg,
        [MarshalAs(UnmanagedType.Bool)] bool resume);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
