using System.Globalization;
using System.Text;
using System.Text.Json;
using TemanBicaraAPI.Commons.Exceptions;

namespace TemanBicaraAPI.Commons.Sync;

internal sealed record SyncBatch(Guid BatchId, SyncRecord[] Records);
internal abstract record SyncRecord(string OperationId, Guid Id, DateTime CreatedAt, DateTime UpdatedAt);
internal sealed record SyncSession(string OperationId, Guid Id, DateTime CreatedAt, DateTime UpdatedAt,
    DateTime StartedAt, DateTime? EndedAt) : SyncRecord(OperationId, Id, CreatedAt, UpdatedAt);
internal sealed record SyncAsset(string OperationId, Guid Id, DateTime CreatedAt, DateTime UpdatedAt,
    bool Delete, string AssetName, string DefaultName) : SyncRecord(OperationId, Id, CreatedAt, UpdatedAt);
internal sealed record SyncEvent(string OperationId, Guid Id, DateTime CreatedAt, DateTime UpdatedAt,
    Guid SessionId, string EventType, string Payload, Guid[] AssetIds) : SyncRecord(OperationId, Id, CreatedAt, UpdatedAt);

internal static class SyncBatchParser
{
    public const int MaximumBytes = 512 * 1024;
    public const int MaximumOperations = 100;

    public static SyncBatch Parse(JsonElement? payload)
    {
        if (payload is not { ValueKind: JsonValueKind.Object } root
            || Encoding.UTF8.GetByteCount(root.GetRawText()) > MaximumBytes) throw Invalid();
        Fields(root, "version", "batchId", "operations");
        if (root.GetProperty("version").ValueKind != JsonValueKind.Number
            || !root.GetProperty("version").TryGetInt32(out var version) || version != 1) throw Invalid();
        var batchId = Id(root.GetProperty("batchId"));
        var operations = root.GetProperty("operations");
        if (operations.ValueKind != JsonValueKind.Array || operations.GetArrayLength() > MaximumOperations) throw Invalid();
        var records = new List<SyncRecord>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in operations.EnumerateArray())
        {
            Fields(operation, "operationId", "entity", "action", "recordId", "data");
            var operationId = Text(operation.GetProperty("operationId"));
            if (operationId.Length != 32 || operationId.Any(c => !(c is >= '0' and <= '9' or >= 'a' and <= 'f'))
                || !seen.Add(operationId)) throw Invalid();
            var entity = Text(operation.GetProperty("entity"));
            var action = Text(operation.GetProperty("action"));
            var id = Id(operation.GetProperty("recordId"));
            var data = operation.GetProperty("data");
            if (entity == "session" && action == "upsert")
            {
                Fields(data, "startedAt", "endedAt", "createdAt", "updatedAt");
                records.Add(new SyncSession(operationId, id, Time(data.GetProperty("createdAt")), Time(data.GetProperty("updatedAt")),
                    Time(data.GetProperty("startedAt")), data.GetProperty("endedAt").ValueKind == JsonValueKind.Null ? null : Time(data.GetProperty("endedAt"))));
            }
            else if (entity == "asset" && action is "upsert" or "delete")
            {
                Fields(data, "assetName", "defaultName", "sourceType", "createdAt", "updatedAt");
                if (Text(data.GetProperty("sourceType")) != "custom") throw Invalid();
                records.Add(new SyncAsset(operationId, id, Time(data.GetProperty("createdAt")), Time(data.GetProperty("updatedAt")),
                    action == "delete", Text(data.GetProperty("assetName")), Text(data.GetProperty("defaultName"), true)));
            }
            else if (entity == "event" && action == "upsert")
            {
                Fields(data, "sessionId", "eventType", "payload", "createdAt", "updatedAt");
                var kind = Text(data.GetProperty("eventType"));
                var value = data.GetProperty("payload");
                (Guid Id, string Label)[] words;
                if (kind == "asset_selected")
                {
                    Fields(value, "version", "assetId", "label");
                    words = [(Id(value.GetProperty("assetId")), Text(value.GetProperty("label")))];
                }
                else if (kind == "message_completed")
                {
                    Fields(value, "version", "items");
                    var items = value.GetProperty("items");
                    if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() == 0) throw Invalid();
                    words = items.EnumerateArray().Select(item =>
                    {
                        Fields(item, "assetId", "label");
                        return (Id(item.GetProperty("assetId")), Text(item.GetProperty("label")));
                    }).ToArray();
                }
                else throw Invalid();
                if (value.GetProperty("version").ValueKind != JsonValueKind.Number
                    || !value.GetProperty("version").TryGetInt32(out var payloadVersion) || payloadVersion != 1) throw Invalid();
                var snapshot = kind == "asset_selected"
                    ? JsonSerializer.Serialize(new { version = 1, assetId = words[0].Id, label = words[0].Label })
                    : JsonSerializer.Serialize(new { version = 1, items = words.Select(word => new { assetId = word.Id, label = word.Label }) });
                records.Add(new SyncEvent(operationId, id, Time(data.GetProperty("createdAt")), Time(data.GetProperty("updatedAt")),
                    Id(data.GetProperty("sessionId")), kind, snapshot, words.Select(word => word.Id).Distinct().ToArray()));
            }
            else throw Invalid();
        }
        return new(batchId, records.ToArray());
    }

    private static void Fields(JsonElement value, params string[] expected)
    {
        if (value.ValueKind != JsonValueKind.Object) throw Invalid();
        var properties = value.EnumerateObject().Select(property => property.Name).ToArray();
        if (properties.Length != expected.Length || properties.Distinct(StringComparer.Ordinal).Count() != properties.Length
            || properties.Any(name => !expected.Contains(name, StringComparer.Ordinal))) throw Invalid();
    }

    private static string Text(JsonElement value, bool empty = false)
    {
        if (value.ValueKind != JsonValueKind.String) throw Invalid();
        var text = value.GetString()!;
        if ((!empty && string.IsNullOrWhiteSpace(text)) || text.Contains('\0')) throw Invalid();
        return text;
    }

    private static Guid Id(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String || !value.TryGetGuid(out var id) || id == Guid.Empty) throw Invalid();
        return id;
    }

    private static DateTime Time(JsonElement value)
    {
        var text = Text(value);
        if (!text.Contains('T') || !(text.EndsWith('Z') || text.EndsWith("+00:00", StringComparison.Ordinal))
            || !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            || time.Offset != TimeSpan.Zero) throw Invalid();
        var ticks = time.UtcTicks - time.UtcTicks % 10;
        return new DateTime(ticks, DateTimeKind.Unspecified);
    }

    private static ApiProblem Invalid() =>
        new(400, new("invalid_input", "Batch sinkronisasi tidak valid. Periksa data yang dikirim."));
}
