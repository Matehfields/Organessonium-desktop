using System.Diagnostics;
using System.Runtime.Intrinsics.X86;
using System.Security.Cryptography;
using Organessonium.Models;
using Organessonium.Services;

namespace Organessonium.NetworkTests;

internal static partial class Program
{
    private static Task<TestOutcome> CompatibleHardwareDefaultsAsync()
    {
        const long mib = 1024 * 1024;
        var limited = HardwareDefaults.Calculate(4, 4096 * mib, olderX86: true);
        var modern = HardwareDefaults.Calculate(16, 32768 * mib, olderX86: false);
        var dualCore = HardwareDefaults.Calculate(2, 8192 * mib, olderX86: false);
        RequireSync(limited.Workers == 2 && limited.ParallelUploads == 2 && limited.PreparationWorkers == 2 && limited.TransferMemoryBytes == 384 * mib,
            "os recursos padrão excederam o perfil de um computador com 4 GB e quatro threads sem AVX");
        RequireSync(modern.Workers == 4 && modern.ParallelUploads == 3 && modern.PreparationWorkers == 8 && modern.TransferMemoryBytes == 512 * mib &&
            dualCore.Workers == 2 && dualCore.TransferMemoryBytes == 512 * mib,
            "o perfil de hardware alterou os limites normais em um computador moderno");

        var settings = new AppSettings();
        var current = HardwareDefaults.Current;
        RequireSync(settings.UploadThreads == current.Workers && settings.DownloadThreads == current.Workers &&
            settings.PreviewThreads == current.Workers && settings.SearchWorkers == current.Workers &&
            settings.MaxParallelUploads == current.ParallelUploads &&
            new WebAppSettings().NormalTransferMemoryMiB * mib == current.TransferMemoryBytes,
            "a configuração inicial divergiu dos recursos disponíveis");
        settings.UploadThreads = 11;
        settings.DownloadThreads = 12;
        RequireSync(settings.EffectiveUploadThreads == 11 && settings.EffectiveDownloadThreads == 12,
            "a preferência já configurada foi limitada indevidamente");
        settings.ForceDownloadParallelism = settings.ForceUploadParallelism = true;
        RequireSync(settings.EffectiveDownloadThreads == 16 && settings.EffectiveUploadThreads == 16 &&
            RamUploadBudget.ForcedTransferBytes == 1024 * mib, "o modo forçado foi alterado");

        if (Environment.GetEnvironmentVariable("ORGANESSONIUM_TEST_RESTRICTED_CPU") == "1")
        {
            RequireSync(!Avx.IsSupported && !Avx2.IsSupported && !System.Runtime.Intrinsics.X86.Aes.IsSupported && !Pclmulqdq.IsSupported &&
                !Fma.IsSupported && !Bmi1.IsSupported && !Bmi2.IsSupported && AesGcm.IsSupported,
                "o runtime de teste não desativou as extensões ou não oferece AES-GCM");
            RequireSync(current.Workers == 2 && current.TransferMemoryBytes == 384 * mib,
                "o ambiente de teste restrito não reproduziu o perfil de recursos esperado");
        }
        Console.WriteLine($"HARDWARE_DEFAULTS cores={Environment.ProcessorCount} avx={Avx.IsSupported} managedMemory={GC.GetGCMemoryInfo().TotalAvailableMemoryBytes} workers={current.Workers} transferMiB={current.TransferMemoryBytes / mib}");
        return Task.FromResult(TestOutcome.Pass());
    }

    private static async Task<TestOutcome> TransferBudgetChangesDuringActivePartsAsync()
    {
        const long mib = 1024 * 1024;
        const long partBytes = 2L * DiscordLimits.AttachmentBytes + mib;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        AppMemoryBudget.Initialize();
        var previewPressure = AppMemoryBudget.AdmissionBytes - AppMemoryBudget.CommittedBytes() - 32 * mib;
        using var preview = await RamUploadBudget.ReserveExternalBytesAsync(previewPressure, 0, token);
        RamUploadBudget.SetForcedTransferMode(false);
        var concurrency = new DownloadConcurrencyRegistry();
        concurrency.Apply(4);
        using var gate = new AdaptiveUploadGate(4, adaptive: false);
        using var registration = concurrency.Register(gate);
        var workers = new List<AdaptiveUploadGate.Lease>();
        var parts = new List<IDisposable>();
        try
        {
            for (var index = 0; index < 4; index++)
            {
                workers.Add(await gate.EnterAsync(token));
                parts.Add(await RamUploadBudget.ReserveBytesAsync(partBytes, token));
            }
            var fifth = gate.EnterAsync(token);
            RequireSync(!fifth.IsCompleted, "o modo normal ultrapassou o limite de quatro workers configurado");

            RamUploadBudget.SetForcedTransferMode(true);
            concurrency.Apply(16);
            using var separateGate = new AdaptiveUploadGate(5, adaptive: false);
            using var separateRegistration = new DownloadConcurrencyRegistry().Register(separateGate);
            RequireSync(separateGate.CurrentLimit == 5, "a configuração de um download afetou outra instância");
            workers.Add(await fifth);
            parts.Add(await RamUploadBudget.ReserveBytesAsync(partBytes, token));
            for (var index = 5; index < 16; index++)
            {
                workers.Add(await gate.EnterAsync(token));
                parts.Add(await RamUploadBudget.ReserveBytesAsync(partBytes, token));
            }
            RequireSync(gate.CurrentLimit == 16, "o modo forçado não se aplicou durante o download");

            RamUploadBudget.SetForcedTransferMode(false);
            concurrency.Apply(4);
            var nextWorker = gate.EnterAsync(token);
            var nextPart = RamUploadBudget.ReserveBytesAsync(64 * mib, token);
            using (var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                var abandoned = RamUploadBudget.ReserveBytesAsync(partBytes, cancelled.Token);
                RequireSync(!abandoned.IsCompleted, "o limite normal admitiu memória enquanto as partes estavam em andamento");
                cancelled.Cancel();
                try { using var unexpected = await abandoned; return TestOutcome.Fail("a espera por memória ignorou o cancelamento"); }
                catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
            }

            var retained = (int)((RamUploadBudget.NormalPayloadBytes - 64 * mib) / partBytes);
            var releases = parts.Count - retained;
            for (var index = 0; index < releases - 1; index++) parts[index].Dispose();
            RequireSync(!nextPart.IsCompleted && !nextWorker.IsCompleted, "uma nova parte iniciou antes de respeitar os limites normais");
            parts[releases - 1].Dispose();
            using var resumedPart = await nextPart;
            for (var index = 0; index < 12; index++) workers[index].Dispose();
            RequireSync(!nextWorker.IsCompleted, "quatro workers ainda estavam ocupados após retomar o modo normal");
            workers[12].Dispose();
            using var resumedWorker = await nextWorker;
            return TestOutcome.Pass();
        }
        finally
        {
            foreach (var part in parts) part.Dispose();
            foreach (var worker in workers) worker.Dispose();
            RamUploadBudget.SetForcedTransferMode(false);
        }
    }

    private static async Task<TestOutcome> BrowserMemoryIsSeparateAsync()
    {
        AppMemoryBudget.Initialize();
        var before = AppMemoryBudget.CommittedBytes();
        using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
        {
            Arguments = "--memory-budget-child", UseShellExecute = false, CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardOutput = true, RedirectStandardError = true
        })!;
        try
        {
            RequireSync(await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)) == "MEMORY_READY",
                "o processo auxiliar de memória não iniciou");
            var used = AppMemoryBudget.CommittedBytes();
            AppMemoryBudget.RegisterWebViewProcesses([process.Id]);
            RequireSync(used - before < 32L * 1024 * 1024 && AppMemoryBudget.WebViewCommittedBytes() >= 80L * 1024 * 1024,
                "o processo do navegador consumiu o limite do backend ou deixou de ser observado separadamente");
            RequireSync(AppMemoryBudget.ApplicationPrivateWorkingSetBytes() > 0, "a memória residente privada do executável não foi medida");
            Console.WriteLine($"MEMORY_SEPARATE backendDelta={used - before} browserBytes={AppMemoryBudget.WebViewCommittedBytes()}");
            return TestOutcome.Pass();
        }
        finally { AppMemoryBudget.RegisterWebViewProcesses([]); if (!process.HasExited) process.Kill(true); await process.WaitForExitAsync(); }
    }
}
