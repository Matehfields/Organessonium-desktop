using Organessonium.Models;
using Organessonium.Services;

namespace Organessonium.Bridge;

public sealed partial class AppController
{
    private Task ReportDownloadStatusAsync(string operationId, string message, string prefix = "")
    {
        if (message == NetworkRetryPolicy.WaitingMessage)
            return OpsUpdateAsync(operationId, "waiting", prefix + message);
        return NetworkRetryPolicy.IsWaitingForNetwork ? Task.CompletedTask : OpsUpdateAsync(operationId, "active", prefix + message);
    }

    private Task ReportDownloadProgressAsync(string operationId, int percent, string message) =>
        NetworkRetryPolicy.IsWaitingForNetwork ? Task.CompletedTask : OpsProgressAsync(operationId, percent, message);

    private bool ReportDownloadCheck(string operationId, DownloadProgress progress)
    {
        if (progress.Verification == DownloadVerificationStage.None) return false;
        _ = _bridge.CallAsync("_opsDownloadCheck", operationId,
            progress.Verification == DownloadVerificationStage.Resume ? "resume" : "final",
            progress.DownloadedBytes, progress.TotalBytes, progress.VerificationComplete);
        return true;
    }

    private Task ShowTransferFailureAsync(string operationId, TransferState? state, string message) =>
        _bridge.CallAsync("_opsTransferFailure", operationId, state?.Status == TransferStatuses.Failed ? state.TransferId : null, message);

    private async Task DiscardFailedTransferAsync(string operationId, string transferId)
    {
        if (string.IsNullOrWhiteSpace(transferId)) return;
        await _transferManager.DiscardFailedTransferAsync(transferId, _store.Load().CleanupTempOnCancel);
        await _bridge.CallAsync("_opsRemove", operationId);
    }
}
