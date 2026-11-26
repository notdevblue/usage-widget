using System.Text.Json;
using UsageMonitor.Core;

namespace UsageMonitor.Core.Tests;

internal static class ClaudeHistoryTests
{
    internal static IEnumerable<(string Name, Func<Task> Run)> All =>
    [
        ("Claude history preserves actual observation time and deduplicates across restarts", DedupAsync),
        ("Claude history keeps accounts separate without storing identity", IdentityAsync),
        ("Claude history retains stale snapshots and prunes old observations", RetentionAsync),
        ("Claude history recovers corrupt records and never blocks quota on file errors", RecoveryAsync)
    ];

    private static readonly DateTimeOffset Now = new(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);

    private static UsageSnapshot Sample(DateTimeOffset observedAt, double used = 35) => new()
    {
        ProviderId = "claude", Account = new() { Kind = AccountKind.Claude, Email = "fictional@example.invalid" },
        ObservedAt = observedAt, IsCached = true,
        Windows = [new() { Id = "claude:session", Label = "5 hours", UsedPercent = used,
            WindowMinutes = 300, ResetsAt = Now.AddHours(1) }]
    };

    private static Task InDirectory(Action<string> test)
    {
        var path = Path.Combine(Path.GetTempPath(), "usage-history-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        try { test(path); }
        finally { Directory.Delete(path, true); }
        return Task.CompletedTask;
    }

    private static void Check(bool value)
    {
        if (!value) throw new InvalidOperationException("History assertion failed");
    }

    private static ClaudeUsageObservation[] Read(string path) =>
        JsonSerializer.Deserialize<ClaudeUsageObservation[]>(File.ReadAllText(Directory.GetFiles(path, "*.json").Single()))!;

    private static Task DedupAsync() => InDirectory(path =>
    {
        var snapshot = Sample(Now.AddMinutes(-8));
        Check(new ClaudeUsageHistoryStore(path).TryRecord("fictional-account", snapshot, Now));
        Check(new ClaudeUsageHistoryStore(path).TryRecord("fictional-account", snapshot, Now.AddMinutes(1)));
        var records = Read(path);
        Check(records.Length == 1 && records[0].ObservedAt == snapshot.ObservedAt && records[0].RecordedAt == Now);
        Check(new ClaudeUsageHistoryStore(path).TryRecord("fictional-account", snapshot with { IsStale = true }, Now.AddMinutes(2)));
        Check(Read(path).Length == 2 && Read(path)[1].IsStale);
    });

    private static Task IdentityAsync() => InDirectory(path =>
    {
        var store = new ClaudeUsageHistoryStore(path);
        Check(store.TryRecord("first-private-identity", Sample(Now), Now));
        Check(store.TryRecord("second-private-identity", Sample(Now, 50), Now));
        Check(Directory.GetFiles(path, "*.json").Length == 2);
        foreach (var file in Directory.GetFiles(path, "*.json"))
        {
            var text = File.ReadAllText(file);
            Check(!text.Contains("identity") && !text.Contains("fictional@example.invalid") && !text.Contains("Email"));
            Check(Path.GetFileNameWithoutExtension(file).Length == 64);
        }
    });

    private static Task RetentionAsync() => InDirectory(path =>
    {
        var store = new ClaudeUsageHistoryStore(path);
        Check(store.TryRecord("account", Sample(Now.AddDays(-8)), Now.AddDays(-8)));
        Check(store.TryRecord("account", Sample(Now), Now));
        Check(Read(path).Length == 1 && Read(path)[0].ObservedAt == Now);
        Check(!store.TryRecord("account", Sample(DateTimeOffset.MinValue), Now));
        Check(!store.TryRecord("account", Sample(Now.AddMinutes(1)), Now));
        Check(Read(path).Length == 1);
    });

    private static Task RecoveryAsync() => InDirectory(path =>
    {
        Check(new ClaudeUsageHistoryStore(path).TryRecord("account", Sample(Now), Now));
        var file = Directory.GetFiles(path, "*.json").Single();
        File.WriteAllText(file, "[null]");
        Check(new ClaudeUsageHistoryStore(path).TryRecord("account", Sample(Now, 40), Now));
        Check(Read(path).Length == 1 && Read(path)[0].Windows[0].UsedPercent == 40);
        File.WriteAllText(file, "broken JSON");
        Check(new ClaudeUsageHistoryStore(path).TryRecord("account", Sample(Now, 45), Now));
        Check(Read(path).Length == 1);
        var blocked = Path.Combine(path, "blocked");
        File.WriteAllText(blocked, "not a directory");
        Check(!new ClaudeUsageHistoryStore(blocked).TryRecord("account", Sample(Now), Now));
        Check(!new ClaudeUsageHistoryStore(path).TryRecord("account", Sample(Now, double.NaN), Now));
    });
}
