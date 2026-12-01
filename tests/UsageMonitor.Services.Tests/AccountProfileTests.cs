using System.Text.Json;
using UsageMonitor.Services;

internal static class AccountProfileTests
{
    internal static void Run(string root, Action<bool, string> check)
    {
        var store = new SettingsStore(Path.Combine(root, "accounts"));
        Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
        File.WriteAllText(store.FilePath, "{\"alwaysOnTop\":true,\"codexPath\":\"custom.exe\"}");
        var legacy = store.Load();
        check(legacy.Accounts.Length == 0 && legacy.AlwaysOnTop && legacy.CodexPath == "custom.exe", "Legacy settings must keep the default accounts and all existing options.");
        var first = new AccountProfile { ProviderId = "codex", Name = "Personal", Directory = Path.Combine(root, "first") };
        var second = new AccountProfile { ProviderId = "codex", Name = "Other", Directory = Path.Combine(root, "second") };
        var third = new AccountProfile { ProviderId = "claude", Name = "Claude", Directory = Path.Combine(root, "third") };
        check(store.TrySave(legacy with { Accounts = [first, second, third] }), "Multiple accounts must save.");
        var loaded = store.Load();
        check(loaded.Accounts.SequenceEqual(new[] { first, second, third }), "Same-provider accounts must retain separate stable IDs, names, directories, and order after restart.");
        check(loaded.AlwaysOnTop && loaded.CodexPath == "custom.exe", "Adding accounts must preserve existing settings.");
        var removed = loaded with { Accounts = loaded.Accounts.Where(account => account.Id != second.Id).ToArray() };
        check(store.TrySave(removed) && store.Load().Accounts.SequenceEqual(new[] { first, third }), "Removing one account must preserve all other accounts.");
        var directory = Path.Combine(root, "credentials-kept");
        Directory.CreateDirectory(directory);
        var sentinel = Path.Combine(directory, "test-only");
        File.WriteAllText(sentinel, "test");
        check(store.TrySave(removed with { Accounts = [first with { Directory = directory }] }), "Account folders may already contain CLI-owned files.");
        check(store.TrySave(removed with { Accounts = [] }) && File.Exists(sentinel), "Removing account settings must never delete CLI-owned files.");
        File.WriteAllText(store.FilePath, JsonSerializer.Serialize(legacy with
        {
            Accounts = [first, first with { Id = Guid.NewGuid().ToString("N"), Directory = first.Directory + Path.DirectorySeparatorChar },
                first with { Id = second.Id, Directory = "relative" }, first with { Id = "../invalid" },
                first with { Id = Guid.NewGuid().ToString("N"), ProviderId = "unknown" }, null!, second, third]
        }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        var normalized = store.Load();
        check(normalized.Accounts.Length == 3, "Invalid entries and duplicated profile directories must be removed without losing valid accounts.");
        check(normalized.Accounts.Select(profile => profile.Id).Distinct().Count() == 3, "Normalized accounts need unique IDs.");
        check(normalized.AlwaysOnTop, "Invalid account entries must not discard independent settings.");
        File.WriteAllText(store.FilePath, "{\"alwaysOnTop\":true,\"accounts\":null}");
        check(store.Load().Accounts.Length == 0 && store.Load().AlwaysOnTop, "Null accounts must recover independently.");
    }
}
