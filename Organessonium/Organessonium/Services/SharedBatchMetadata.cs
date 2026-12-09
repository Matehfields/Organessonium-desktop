using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Organessonium.Models;

namespace Organessonium.Services;

internal static class SharedBatchMetadata
{
    private const string Prefix = "shared:v2 batch:";

    internal static string AttachmentName(string batchId, int position) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(
            string.Create(CultureInfo.InvariantCulture, $"{batchId}:{position}"))))[..32] + ".bin";

    internal static string Encode(MetadataService metadata, StorageBatchPlan batch) => metadata.EncodeJson(
        JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            entryType = "payloadReference",
            content = Prefix + batch.BatchId,
            threadId = batch.ThreadId,
            parts = batch.Parts.Select(part => new object[]
                { part.FileId, part.VersionId, part.Role, part.Index, part.Count, part.SizeBytes })
        }, JsonOptions.Web));

    internal static StorageBatchPlan? Read(MetadataService metadata, DiscordMessageDto message, string threadId,
        IReadOnlyDictionary<string, StorageBatchPlan>? historicalPlans = null)
    {
        if (message.Attachments.Count == 0 || string.IsNullOrWhiteSpace(message.Content)) return null;
        string? label = message.Content;
        if (label.TrimStart().StartsWith('{'))
        {
            var decoded = metadata.DecodeJson(label);
            using var json = JsonDocument.Parse(decoded);
            var root = json.RootElement;
            if (!root.TryGetProperty("entryType", out var type) || type.GetString() != "payloadReference" ||
                !root.TryGetProperty("content", out var content)) return null;
            label = content.GetString();
            if (label?.StartsWith(Prefix, StringComparison.Ordinal) == true &&
                root.TryGetProperty("parts", out var parts))
            {
                var id = label[Prefix.Length..];
                if (message.Content == decoded || root.GetProperty("schemaVersion").GetInt32() != 1 ||
                    root.GetProperty("threadId").GetString() != threadId ||
                    !Guid.TryParseExact(id, "N", out _) || parts.ValueKind != JsonValueKind.Array ||
                    parts.GetArrayLength() is < 1 or > DiscordLimits.AttachmentsPerMessage)
                    throw new InvalidDataException("Mapa de anexos compartilhados inválido.");
                var plan = new StorageBatchPlan { BatchId = id, ThreadId = threadId };
                foreach (var item in parts.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() != 6)
                        throw new InvalidDataException("Parte compartilhada inválida.");
                    var part = new StorageBatchPart
                    {
                        FileId = item[0].GetString() ?? "",
                        VersionId = item[1].GetString() ?? "",
                        Role = item[2].GetString() ?? "",
                        Index = item[3].GetInt32(),
                        Count = item[4].GetInt32(),
                        SizeBytes = item[5].GetInt64(),
                        Filename = AttachmentName(id, plan.Parts.Count)
                    };
                    if (string.IsNullOrWhiteSpace(part.FileId) || string.IsNullOrWhiteSpace(part.VersionId) ||
                        part.Role is not (EncryptedPayloadRoles.Original or EncryptedPayloadRoles.Preview or EncryptedPayloadRoles.Video480p) ||
                        part.Index < 0 || part.Index >= part.Count ||
                        part.SizeBytes is < EncryptionService.EnvelopeOverheadBytes or > DiscordLimits.AttachmentBytes)
                        throw new InvalidDataException("Parte compartilhada inválida.");
                    plan.Parts.Add(part);
                }
                return plan;
            }
        }
        return label?.StartsWith(Prefix, StringComparison.Ordinal) == true &&
            historicalPlans?.TryGetValue(label[Prefix.Length..], out var old) == true && old.ThreadId == threadId ? old : null;
    }
}
