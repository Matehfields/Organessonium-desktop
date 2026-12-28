using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;

namespace Organessonium.Services;

internal readonly record struct HardwareDefaults(int Workers, long TransferMemoryBytes)
{
    private const long MiB = 1024L * 1024;

    internal static HardwareDefaults Current { get; } = Calculate(
        Environment.ProcessorCount,
        GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
        RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.X86 && !Avx.IsSupported);

    internal static HardwareDefaults Calculate(int logicalProcessors, long memoryBytes, bool olderX86)
    {
        var limitedMemory = memoryBytes > 0 && memoryBytes <= 4096 * MiB;
        var limitedCpu = logicalProcessors <= 2 || (olderX86 && logicalProcessors <= 4);
        var workers = Math.Clamp(logicalProcessors, 1, limitedMemory || limitedCpu ? 2 : 4);
        return new HardwareDefaults(workers, (limitedMemory ? 384 : 512) * MiB);
    }

    internal int ParallelUploads => Math.Min(3, Workers);
    internal int PreparationWorkers => Workers < 4 ? Workers : 8;
}
