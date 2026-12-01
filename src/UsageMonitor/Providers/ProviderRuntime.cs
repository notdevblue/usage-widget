using System;
using System.Threading;
using UsageMonitor.Core;
using UsageMonitor.Presentation;
using UsageMonitor.Services;

namespace UsageMonitor.Providers;

internal sealed class ProviderRuntime(string id, string name, AccountProfile? profile = null)
{
    public string Id { get; } = id;
    public string AccountId { get; } = profile?.Id ?? id;
    public string ProfileDirectory { get; } = profile?.Directory ?? "";
    public string AccountLabel { get; } = profile?.Name ?? "기본 계정";
    public bool IsAdditional => ProfileDirectory.Length > 0;
    public bool Removed { get; set; }
    public string Name { get; } = name;
    public IUsageProvider Provider { get; set; } = new UnavailableUsageProvider(id, name);
    public ExecutableLocation Location { get; set; } = new();
    public UsageSnapshot Snapshot { get; set; } = new() { ProviderId = id, ProviderName = name };
    public WidgetViewModel View { get; } = new()
    {
        ProviderId = id, ProviderName = name, EmptyTitle = "연결 중",
        EmptyBody = $"{name} 계정을 확인하고 있어요."
    };
    public SemaphoreSlim Gate { get; } = new(1, 1);
    public LoginAttempt Login { get; set; } = new();
    public EventHandler StateChanged { get; set; } = delegate { };
    public bool LoginPending { get; set; }
    public bool CancelLoginRequested { get; set; }
    public bool HasSnapshot { get; set; }
    public bool Refreshing { get; set; }
    public bool Transitioning { get; set; }
    public int Generation { get; set; }
    public int Failures { get; set; }
    public DateTimeOffset NextRefreshAt { get; set; } = DateTimeOffset.MinValue;
}
