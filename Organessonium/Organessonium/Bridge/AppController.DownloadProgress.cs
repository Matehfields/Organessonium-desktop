using Organessonium.Models;
using Organessonium.Services;

namespace Organessonium.Bridge;

public sealed partial class AppController
{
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
