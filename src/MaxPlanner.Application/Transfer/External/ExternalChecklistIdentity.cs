using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using MaxPlanner.Domain.Tasks;
using MaxPlanner.Domain.Values;

namespace MaxPlanner.Application.Transfer.External;

/// <summary>
/// ADR 0027: external checklist items have no IDs of their own, so an item is identified by its text within its task,
/// never by its position. Lines added, removed, or moved around an item then leave its identity alone, and an item
/// deleted in the app is recognized for as long as the source lists it (B-05).
/// </summary>
internal static class ExternalChecklistIdentity
{
    /// <summary>One ID per text, derived from the task, the text, and which occurrence of that text it is.</summary>
    public static IReadOnlyList<Guid> DeriveIds(Guid taskId, IEnumerable<string> texts)
    {
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        var ids = new List<Guid>();
        foreach (var key in texts.Select(Key))
        {
            var occurrence = occurrences.GetValueOrDefault(key);
            occurrences[key] = occurrence + 1;
            ids.Add(DeriveId(taskId, key, occurrence));
        }

        return ids;
    }

    /// <summary>
    /// Gives each item the ID of the stored item it is: the one with its derived ID, else the next one with its text,
    /// which finds items added in the app and items stored with the position-based IDs of earlier versions. An item that
    /// matches neither keeps its derived ID, which a tombstone may mark as deleted.
    /// </summary>
    public static IReadOnlyList<TransferChecklistItem> Match(IReadOnlyList<TransferChecklistItem> items, IReadOnlyList<ChecklistItem> stored)
    {
        var storedIds = stored.Select(i => i.Id.Value).ToHashSet();
        var derivedIds = items.Select(i => i.Id).ToHashSet();
        var byText = stored.Where(i => !derivedIds.Contains(i.Id.Value))
            .OrderBy(i => i.Rank).ThenBy(i => i.Id.Value)
            .GroupBy(i => Key(i.Text.Value), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => new Queue<Guid>(g.Select(i => i.Id.Value)), StringComparer.Ordinal);
        return
        [
            .. items.Select(item => !storedIds.Contains(item.Id) && byText.TryGetValue(Key(item.Text), out var same) && same.TryDequeue(out var id)
                ? item with { Id = id }
                : item),
        ];
    }

    private static string Key(string text) => LineBreaks.Normalize(text).Trim().ToUpperInvariant();

    private static Guid DeriveId(Guid taskId, string key, int occurrence)
    {
        var input = new byte[20 + Encoding.UTF8.GetByteCount(key)];
        taskId.TryWriteBytes(input);
        BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(16), occurrence);
        Encoding.UTF8.GetBytes(key, input.AsSpan(20));
        return new Guid(SHA256.HashData(input).AsSpan(0, 16));
    }
}
