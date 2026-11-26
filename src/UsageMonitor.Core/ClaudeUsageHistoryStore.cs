using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UsageMonitor.Core;

internal sealed record ClaudeUsageObservation
{
    public DateTimeOffset RecordedAt { get; init; }
    public DateTimeOffset ObservedAt { get; init; }
    public bool IsCached { get; init; }
    public bool IsStale { get; init; }
    public IReadOnlyList<UsageWindow> Windows { get; init; } = [];
}

internal sealed class ClaudeUsageHistoryStore(string directory)
{
    private const int MaxRecords = 2048;
    private const long MaxBytes = 4 * 1024 * 1024;
    private readonly Dictionary<string, string> lastValues = new(StringComparer.Ordinal);
    private readonly object gate = new();

    internal bool TryRecord(string identity, UsageSnapshot snapshot, DateTimeOffset now)
    {
        if (identity.Length == 0 || snapshot.ObservedAt == DateTimeOffset.MinValue ||
            snapshot.ObservedAt > now || snapshot.Windows.Count == 0)
            return false;
        var observation = new ClaudeUsageObservation
        {
            RecordedAt = now, ObservedAt = snapshot.ObservedAt, IsCached = snapshot.IsCached,
            IsStale = snapshot.IsStale, Windows = snapshot.Windows
        };
        lock (gate)
        {
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
            var path = Path.Combine(directory, key + ".json");
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var value = JsonSerializer.Serialize(observation with { RecordedAt = default });
                if (lastValues.TryGetValue(identity, out var previous) && previous == value)
                    return true;
                Directory.CreateDirectory(directory);
                using var lease = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                var records = Read(path).Where(record => record.RecordedAt >= now.AddDays(-7) && record.RecordedAt <= now)
                    .TakeLast(MaxRecords - 1).ToList();
                if (records.Count == 0 || JsonSerializer.Serialize(records[^1] with { RecordedAt = default }) != value)
                    records.Add(observation);
                var bytes = JsonSerializer.SerializeToUtf8Bytes(records);
                while (bytes.Length > MaxBytes && records.Count > 1)
                {
                    records.RemoveRange(0, Math.Max(1, records.Count / 2));
                    bytes = JsonSerializer.SerializeToUtf8Bytes(records);
                }
                if (bytes.Length > MaxBytes)
                    return false;
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes);
                    stream.Flush(true);
                }
                File.Move(temporary, path, true);
                lastValues[identity] = value;
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                System.Security.SecurityException or JsonException or ArgumentException)
            {
                return false;
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
            }
        }
    }

    private static IReadOnlyList<ClaudeUsageObservation> Read(string path)
    {
        if (!File.Exists(path))
            return [];
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxBytes)
            return [];
        try { return (JsonSerializer.Deserialize<ClaudeUsageObservation?[]>(stream) ?? []).OfType<ClaudeUsageObservation>().ToArray(); }
        catch (JsonException) { return []; }
    }
}
