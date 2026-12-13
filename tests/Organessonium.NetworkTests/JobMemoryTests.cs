using System.Diagnostics;
using Organessonium.Services;

namespace Organessonium.NetworkTests;

internal static partial class Program
{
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

            for (var index = 0; index < 7; index++) parts[index].Dispose();
            RequireSync(!nextPart.IsCompleted && !nextWorker.IsCompleted, "uma nova parte iniciou antes de respeitar os limites normais");
            parts[7].Dispose();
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
