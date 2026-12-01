using System.Diagnostics;
using System.Text.Json;
using UsageMonitor.Core;

namespace UsageMonitor.Core.Tests;

internal static class ProfileIsolationTests
{
    internal static IEnumerable<(string Name, Func<Task> Run)> All =>
    [
        ("Codex profiles isolate concurrent reads and login storage", () => ProfilesAsync("codex")),
        ("Claude profiles isolate authentication and local usage caches", () => ProfilesAsync("claude")),
        ("Grok profiles isolate concurrent billing reads", () => ProfilesAsync("grok")),
        ("Grok 2 profiles isolate concurrent plan usage reads", () => ProfilesAsync("grok2")),
        ("Profile login launches use the same environment without mutating the parent", LoginEnvironmentAsync)
    ];

    private static async Task ProfilesAsync(string provider)
    {
        var root = Path.Combine(Path.GetTempPath(), "UsageMonitor.ProfileTests", Guid.NewGuid().ToString("N"));
        var old = Environment.GetEnvironmentVariable("USAGE_MONITOR_PROFILE_TEST");
        var variable = Variable(provider);
        var parent = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable("USAGE_MONITOR_PROFILE_TEST", provider);
        try
        {
            var first = Path.Combine(root, "first");
            var second = Path.Combine(root, "second");
            Directory.CreateDirectory(first);
            Directory.CreateDirectory(second);
            IUsageProvider Create(string directory) => provider switch
            {
                "codex" => new CodexUsageProvider(Environment.ProcessPath!, directory),
                "claude" => new ClaudeUsageProvider(Environment.ProcessPath!, TimeSpan.FromSeconds(5),
                    Path.Combine(directory, ".claude.json"), Path.Combine(root, "refresh"), TimeProvider.System, directory),
                _ => new GrokUsageProvider(Environment.ProcessPath!, directory)
            };
            await using var a = Create(first);
            await using var b = Create(second);
            var snapshots = await Task.WhenAll(a.ReadAsync(), b.ReadAsync());
            Require(snapshots[0].Windows.Single().UsedPercent == 21, "First profile returned another profile's quota.");
            Require(snapshots[1].Windows.Single().UsedPercent == 67, "Second profile returned another profile's quota.");
            if (provider is not ("grok" or "grok2"))
            {
                Require(snapshots[0].Account.Email == "first@example.invalid", "First profile lost its identity.");
                Require(snapshots[1].Account.Email == "second@example.invalid", "Second profile lost its identity.");
            }
            if (provider == "codex")
            {
                var login = await b.BeginLoginAsync();
                await login.Completion;
                Require(File.Exists(Path.Combine(second, "login-test")) && !File.Exists(Path.Combine(first, "login-test")),
                    "Login must target only the requested profile.");
            }
            Require(Environment.GetEnvironmentVariable(variable) == parent, "A child profile changed the parent environment.");
        }
        finally
        {
            Environment.SetEnvironmentVariable("USAGE_MONITOR_PROFILE_TEST", old);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static Task LoginEnvironmentAsync()
    {
        foreach (var provider in new[] { "codex", "claude", "grok" })
        {
            var start = new ProcessStartInfo("fake.exe") { UseShellExecute = true };
            start.Environment[provider == "claude" ? "CLAUDE_CODE_OAUTH_TOKEN" : provider == "codex" ? "OPENAI_API_KEY" : "XAI_API_KEY"] = "test-only";
            var directory = Path.Combine(Path.GetTempPath(), "profile-test");
            ProviderProfile.Apply(start, provider, directory);
            Require(!start.UseShellExecute && start.Environment[Variable(provider)] == directory, "Official login must use the selected profile.");
            Require(!start.Environment.Values.Contains("test-only"), "Inherited auth overrides must not replace the selected account.");
            var shared = new ProcessStartInfo("fake.exe") { UseShellExecute = true };
            ProviderProfile.Apply(shared, provider, "");
            Require(shared.UseShellExecute, "Default CLI launches must retain their behavior.");
        }
        return Task.CompletedTask;
    }

    internal static async Task<int> RunFakeAsync(string[] args)
    {
        var provider = Environment.GetEnvironmentVariable("USAGE_MONITOR_PROFILE_TEST")!;
        var directory = Environment.GetEnvironmentVariable(Variable(provider))!;
        var name = Path.GetFileName(directory);
        var percent = name == "first" ? 21 : 67;
        if (provider == "codex" && !args.SequenceEqual(new[] { "-c", "cli_auth_credentials_store=\"file\"", "app-server", "--stdio" }))
            return 9;
        if (args.SequenceEqual(new[] { "--version" }))
        {
            Console.WriteLine(provider == "claude" ? "2.1.304 (Claude Code)" : provider == "grok2" ? "grok 2.0.5" : "grok 1.0.0");
            return 0;
        }
        if (provider == "grok2")
        {
            Require(args.SequenceEqual(new[] { "usage", "--json" }), "Grok 2 quota must not create an ACP session.");
            Console.WriteLine(JsonSerializer.Serialize(new { status = "ok", plan = "Super", period = "weekly", usedPercent = percent }));
            return 0;
        }
        if (provider == "claude" && args.SequenceEqual(new[] { "auth", "status", "--json" }))
        {
            Console.WriteLine(JsonSerializer.Serialize(new { loggedIn = true, authMethod = "claude.ai", email = name + "@example.invalid", orgId = name, subscriptionType = "pro" }));
            return 0;
        }
        while (await Console.In.ReadLineAsync() is { } line)
        {
            using var doc = JsonDocument.Parse(line);
            var message = doc.RootElement;
            if (provider == "claude")
            {
                var request = message.GetProperty("request");
                var isUsage = request.GetProperty("subtype").GetString() == "get_usage";
                if (isUsage)
                {
                    Require(request.GetProperty("skip_behaviors").GetBoolean(), "Usage must skip behavior analysis.");
                    await File.WriteAllTextAsync(Path.Combine(directory, ".claude.json"), JsonSerializer.Serialize(new
                    {
                        oauthAccount = new { accountUuid = name, emailAddress = name + "@example.invalid", organizationUuid = name },
                        cachedUsageUtilization = new { accountUuid = name, fetchedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                            utilization = new { seven_day = new { utilization = percent } } }
                    }));
                }
                object response = isUsage ? new { rate_limits = new { seven_day = new { utilization = percent } } } : new { };
                await WriteAsync(new { type = "control_response", response = new { subtype = "success", request_id = message.GetProperty("request_id"), response } });
                continue;
            }
            var method = message.GetProperty("method").GetString();
            if (method == "initialized") continue;
            var id = message.GetProperty("id");
            object result = method switch
            {
                "initialize" => new { },
                "account/read" => new { account = new { type = "chatgpt", email = name + "@example.invalid", planType = "pro" } },
                "account/rateLimits/read" => new { rateLimits = new { primary = new { usedPercent = percent, windowDurationMins = 10080 } } },
                "account/login/start" => new { loginId = "profile-login", authUrl = "https://chatgpt.com/test" },
                "_x.ai/billing" => new { subscription_tier = name, config = new { creditUsagePercent = percent, currentPeriod = new { type = "USAGE_PERIOD_TYPE_WEEKLY" } } },
                _ => throw new InvalidOperationException("Unexpected request; profile tests must not run a model turn.")
            };
            await WriteAsync(new { id, result });
            if (method == "account/login/start")
            {
                await File.WriteAllTextAsync(Path.Combine(directory, "login-test"), "test");
                await WriteAsync(new { method = "account/login/completed", @params = new { loginId = "profile-login", success = true } });
            }
        }
        return 0;
    }

    private static async Task WriteAsync(object value)
    {
        await Console.Out.WriteLineAsync(JsonSerializer.Serialize(value));
        await Console.Out.FlushAsync();
    }

    private static string Variable(string provider) => provider switch { "codex" => "CODEX_HOME", "claude" => "CLAUDE_CONFIG_DIR", _ => "GROK_HOME" };
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
