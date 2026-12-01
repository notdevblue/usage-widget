using System.Diagnostics;

namespace UsageMonitor.Core;

/// <summary>Applies a CLI-owned account directory only to the child process.</summary>
public static class ProviderProfile
{
    public static void Apply(ProcessStartInfo start, string providerId, string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return;
        var variable = providerId switch
        {
            "codex" => "CODEX_HOME",
            "claude" => "CLAUDE_CONFIG_DIR",
            "grok" => "GROK_HOME",
            _ => throw new ArgumentException("Unknown provider.", nameof(providerId))
        };
        start.UseShellExecute = false;
        start.Environment[variable] = Path.GetFullPath(directory);
        // An inherited API key or OAuth override must not replace this profile's login.
        foreach (var key in providerId switch
        {
            "codex" => new[] { "OPENAI_API_KEY", "CODEX_API_KEY" },
            "claude" => new[] { "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "CLAUDE_CODE_OAUTH_TOKEN",
                "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CODE_USE_VERTEX", "CLAUDE_CODE_USE_FOUNDRY" },
            _ => new[] { "XAI_API_KEY", "GROK_API_KEY" }
        })
            start.Environment.Remove(key);
    }
}
