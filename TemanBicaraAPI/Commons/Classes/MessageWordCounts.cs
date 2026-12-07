using System.Text.Json;
using TemanBicaraAPI.Contracts.DTOs.Classes;

namespace TemanBicaraAPI.Commons.Classes;

public sealed class MessageWordCounts
{
    public const string Metric = "message_completed_card_occurrences";
    private readonly Dictionary<string, long> counts = new(StringComparer.Ordinal);
    public long MessageCount { get; private set; }
    public long IgnoredMessageCount { get; private set; }
    public long TotalWords { get; private set; }

    public void Add(string? payload)
    {
        var labels = ReadLabels(payload);
        if (labels is null) { IgnoredMessageCount = checked(IgnoredMessageCount + 1); return; }
        MessageCount = checked(MessageCount + 1);
        TotalWords = checked(TotalWords + labels.Count);
        foreach (var label in labels)
            counts[label] = checked(counts.GetValueOrDefault(label) + 1);
    }

    public IReadOnlyList<WordFrequencyDto> Words() => counts
        .OrderByDescending(value => value.Value).ThenBy(value => value.Key, StringComparer.Ordinal)
        .Select(value => new WordFrequencyDto(value.Key, value.Value)).ToArray();

    private static List<string>? ReadLabels(string? payload)
    {
        if (payload is null) return null;
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (!UniqueObject(root) || !root.TryGetProperty("version", out var version)
                || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != 1
                || !root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array
                || items.GetArrayLength() == 0) return null;
            var labels = new List<string>();
            foreach (var item in items.EnumerateArray())
            {
                if (!UniqueObject(item) || !item.TryGetProperty("assetId", out var assetId) || !NonblankString(assetId)
                    || !item.TryGetProperty("label", out var label) || !NonblankString(label)) return null;
                labels.Add(label.GetString()!);
            }
            return labels;
        }
        catch (JsonException) { return null; }
    }

    private static bool NonblankString(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString());

    private static bool UniqueObject(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var names = new HashSet<string>(StringComparer.Ordinal);
        return value.EnumerateObject().All(property => names.Add(property.Name));
    }
}
