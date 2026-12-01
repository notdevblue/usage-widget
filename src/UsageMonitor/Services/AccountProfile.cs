using System;
using System.Collections.Generic;
using System.IO;

namespace UsageMonitor.Services;

public sealed record AccountProfile
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string ProviderId { get; init; } = "codex";
    public string Name { get; init; } = "";
    public string Directory { get; init; } = "";

    public static AccountProfile[] Normalize(AccountProfile[]? profiles)
    {
        var result = new List<AccountProfile>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in profiles ?? [])
        {
            if (profile is null || !Guid.TryParseExact(profile.Id, "N", out _) || ids.Contains(profile.Id))
                continue;
            var provider = profile.ProviderId?.ToLowerInvariant();
            if (provider is not ("codex" or "claude" or "grok"))
                continue;
            try
            {
                if (string.IsNullOrWhiteSpace(profile.Directory) || !Path.IsPathFullyQualified(profile.Directory))
                    continue;
                var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile.Directory));
                if (!directories.Add(provider + ":" + directory))
                    continue;
                ids.Add(profile.Id);
                result.Add(profile with
                {
                    ProviderId = provider, Directory = directory,
                    Name = string.IsNullOrWhiteSpace(profile.Name) ? "추가 계정" : profile.Name.Trim()
                });
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
            }
        }
        return result.Count == 0 ? [] : result.ToArray();
    }
}
