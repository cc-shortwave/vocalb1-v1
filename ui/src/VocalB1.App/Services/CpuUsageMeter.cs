using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VocalB1.App.Services;

/// <summary>
/// Samples system-wide CPU utilization (all cores) through GetSystemTimes, plus the CPU load of this
/// application including its Python engine/worker child processes, so the render overlay can show both
/// without pulling in a performance-counter or WMI dependency.
/// </summary>
public sealed class CpuUsageMeter
{
    private const uint Th32CsSnapProcess = 0x00000002;

    private ulong _lastIdle;
    private ulong _lastTotal;

    private Dictionary<int, TimeSpan> _previousTreeCpu = [];
    private DateTime _lastTreeSampleAt;

    /// <summary>Resets the baselines so the next samples measure from now on.</summary>
    public void Reset()
    {
        _lastIdle = 0;
        _lastTotal = 0;
        _previousTreeCpu = [];
        _lastTreeSampleAt = default;
    }

    /// <summary>CPU usage since the previous sample in percent (0..100); the first sample after a reset is 0.</summary>
    public double Sample()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
            return 0;

        var idleTicks = ToUInt64(idle);
        var totalTicks = ToUInt64(kernel) + ToUInt64(user);
        if (_lastTotal == 0 || totalTicks <= _lastTotal)
        {
            _lastIdle = idleTicks;
            _lastTotal = totalTicks;
            return 0;
        }

        var idleDelta = idleTicks - _lastIdle;
        var totalDelta = totalTicks - _lastTotal;
        _lastIdle = idleTicks;
        _lastTotal = totalTicks;
        return totalDelta == 0 ? 0 : Math.Clamp(100.0 * (totalDelta - idleDelta) / totalDelta, 0, 100);
    }

    /// <summary>
    /// CPU usage of this application process and all of its descendants (the Python bridge plus any
    /// worker processes it spawns), in percent of the whole machine; the first sample after a reset is 0.
    /// </summary>
    public double SampleProcessTree()
    {
        var now = DateTime.UtcNow;
        var current = new Dictionary<int, TimeSpan>();
        foreach (var pid in CollectProcessTree())
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                process.Refresh();
                current[pid] = process.TotalProcessorTime;
            }
            catch
            {
                // A process that exited between the snapshot and the query simply drops out.
            }
        }

        if (_lastTreeSampleAt == default)
        {
            _previousTreeCpu = current;
            _lastTreeSampleAt = now;
            return 0;
        }

        var wall = (now - _lastTreeSampleAt).TotalSeconds;
        double used = 0;
        foreach (var (pid, cpu) in current)
        {
            if (_previousTreeCpu.TryGetValue(pid, out var before))
                used += Math.Max(0, (cpu - before).TotalSeconds);
        }

        _previousTreeCpu = current;
        _lastTreeSampleAt = now;
        return wall <= 0 ? 0 : Math.Clamp(100.0 * used / (wall * Environment.ProcessorCount), 0, 100);
    }

    /// <summary>Snapshot of the process tree: this process plus every descendant found via parent PIDs.</summary>
    private static HashSet<int> CollectProcessTree()
    {
        var parents = new Dictionary<int, int>();
        var snapshot = CreateToolhelp32Snapshot(Th32CsSnapProcess, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
            return [Environment.ProcessId];

        try
        {
            var entry = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>() };
            if (Process32FirstW(snapshot, ref entry))
            {
                do
                {
                    parents[(int)entry.ProcessId] = (int)entry.ParentProcessId;
                }
                while (Process32NextW(snapshot, ref entry));
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }

        var tree = new HashSet<int> { Environment.ProcessId };
        var added = true;
        while (added)
        {
            added = false;
            foreach (var (pid, parent) in parents)
            {
                if (tree.Contains(parent) && tree.Add(pid))
                    added = true;
            }
        }

        return tree;
    }

    private static ulong ToUInt64(FileTime time) =>
        ((ulong)(uint)time.High << 32) | (uint)time.Low;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public int Low;
        public int High;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint Size;
        public uint CntUsage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint CntThreads;
        public uint ParentProcessId;
        public int PriClassBase;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
