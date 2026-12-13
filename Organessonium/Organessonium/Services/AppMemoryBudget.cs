using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Organessonium.Services;

internal static class AppMemoryBudget
{
    internal const long LimitBytes = 1_000_000_000;
    internal const long AdmissionBytes = 800L * 1024 * 1024;
    internal const long NativeHeadroomBytes = 64L * 1024 * 1024;
    private const uint ProcessMemoryLimit = 0x100;
    private const uint SilentBreakaway = 0x1000;
    private static readonly object Sync = new();
    private static SafeFileHandle? _job;
    private static SafeFileHandle? _mediaJob;
    private static int[] _webViewIds = [];
    private static int[] _mediaWorkerIds = [];
    internal static IDisposable RegisterMediaWorker(Process process)
    {
        Initialize();
        lock (Sync)
        {
            if (_job != null)
            {
                if (!IsProcessInJob(process.Handle, _job, out var attached)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (!attached && !AssignProcessToJobObject(_job, process.Handle)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (_mediaJob == null)
                    _mediaJob = CreateMemoryJob(new ExtendedLimits
                    {
                        Basic = new BasicLimits { Flags = ProcessMemoryLimit },
                        ProcessMemory = (UIntPtr)LimitBytes
                    });
                if (!IsProcessInJob(process.Handle, _mediaJob, out var mediaAttached) ||
                    (!mediaAttached && !AssignProcessToJobObject(_mediaJob, process.Handle)))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            _mediaWorkerIds = [.. _mediaWorkerIds, process.Id];
        }
        return new MediaWorkerRegistration(process.Id);
    }

    private sealed class MediaWorkerRegistration(int id) : IDisposable
    {
        public void Dispose()
        {
            lock (Sync) _mediaWorkerIds = _mediaWorkerIds.Where(value => value != id).ToArray();
        }
    }

    internal static void Initialize()
    {
        if (!OperatingSystem.IsWindows()) return;
        lock (Sync)
        {
            if (_job != null) return;
            // Keep measuring the backend without imposing a process-wide ceiling on transfer buffers.
            var job = CreateMemoryJob(new ExtendedLimits { Basic = new BasicLimits { Flags = SilentBreakaway } });
            try
            {
                using var process = Process.GetCurrentProcess();
                if (!AssignProcessToJobObject(job, process.Handle)) throw new Win32Exception(Marshal.GetLastWin32Error());
                _job = job;
            }
            catch { job.Dispose(); throw; }
        }
    }

    private static SafeFileHandle CreateMemoryJob(ExtendedLimits limits)
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        if (!job.IsInvalid && SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>())) return job;
        var error = Marshal.GetLastWin32Error();
        job.Dispose();
        throw new Win32Exception(error);
    }

    internal static void RegisterWebViewProcesses(IEnumerable<int> processIds)
    {
        Initialize();
        Volatile.Write(ref _webViewIds, processIds.Distinct().ToArray());
    }

    internal static long CommittedBytes()
    {
        // The backend and explicitly registered media workers share admission accounting.
        // Browser processes are observed separately.
        var job = _job;
        if (job != null && QueryJobMemory(job, 28, out var usage, (uint)Marshal.SizeOf<MemoryUsage>(), IntPtr.Zero))
            return checked((long)usage.Current);
        using var current = Process.GetCurrentProcess();
        var bytes = OperatingSystem.IsWindows() ? current.PrivateMemorySize64 : current.WorkingSet64;
        foreach (var id in Volatile.Read(ref _mediaWorkerIds).Distinct())
        {
            if (id == current.Id) continue;
            try { using var child = Process.GetProcessById(id); bytes += OperatingSystem.IsWindows() ? child.PrivateMemorySize64 : child.WorkingSet64; }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
        }
        return bytes;
    }

    internal static long WebViewCommittedBytes()
    {
        long bytes = 0;
        foreach (var id in Volatile.Read(ref _webViewIds))
        {
            try { using var process = Process.GetProcessById(id); bytes += process.PrivateMemorySize64; }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
        }
        return bytes;
    }

    internal static long ApplicationPrivateWorkingSetBytes()
    {
        using var process = Process.GetCurrentProcess();
        if (!OperatingSystem.IsWindows()) return process.WorkingSet64;
        var size = (uint)Marshal.SizeOf<ProcessMemoryCounters>();
        var counters = new ProcessMemoryCounters { Size = size };
        return GetProcessMemoryInfo(process.Handle, ref counters, size)
            ? checked((long)counters.PrivateWorkingSet.ToUInt64()) : process.WorkingSet64;
    }

    internal static long PeakCommittedBytes
    {
        get
        {
            Initialize();
            if (_job == null)
            {
                using var process = Process.GetCurrentProcess();
                return process.PeakWorkingSet64;
            }
            if (!QueryInformationJobObject(_job!, 9, out var limits, (uint)Marshal.SizeOf<ExtendedLimits>(), IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return checked((long)limits.PeakJobMemory.ToUInt64());
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryUsage { public ulong Current, Peak; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCounters
    {
        public uint Size, PageFaults;
        public UIntPtr PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool, PeakNonPagedPool, NonPagedPool,
            Pagefile, PeakPagefile, PrivateUsage, PrivateWorkingSet;
        public ulong SharedCommit;
    }

    [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessMemoryInfo(IntPtr process, ref ProcessMemoryCounters counters, uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public UIntPtr MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcesses;
        public UIntPtr Affinity;
        public uint Priority, Scheduling;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters { public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref ExtendedLimits value, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int type, out ExtendedLimits value, uint size, IntPtr returnedLength);
    [DllImport("kernel32.dll", EntryPoint = "QueryInformationJobObject", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryJobMemory(SafeFileHandle job, int type, out MemoryUsage value, uint size, IntPtr returnedLength);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessInJob(IntPtr process, SafeFileHandle job, [MarshalAs(UnmanagedType.Bool)] out bool result);
}
