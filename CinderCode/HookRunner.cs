using System.Diagnostics;

namespace AgentCode;

public static class HookRunner
{
    public static async Task<(bool allowed, string output)> RunAsync(
        AppSettings settings, string eventName, string toolName, string workspace, string payloadJson, CancellationToken ct)
    {
        var addonHooks = Addons.AddonManager.LoadCatalog(settings, workspace).Hooks;
        var hooks = (settings?.Hooks ?? new()).Concat(addonHooks)
            .Where(h => h.Enabled && string.Equals(h.Event, eventName, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(h.Command))
            .Where(h => string.IsNullOrWhiteSpace(h.ToolPattern) || h.ToolPattern.Trim() == "*" ||
                        string.Equals(h.ToolPattern.Trim(), toolName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (hooks.Count == 0) return (true, "");

        var logs = new List<string>();
        foreach (var h in hooks)
        {
            try
            {
                var psi = OperatingSystem.IsWindows()
                    ? new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -Command \"{h.Command.Replace("\"", "\\\"")}\"")
                    : new ProcessStartInfo("/bin/bash", $"-c \"{h.Command.Replace("\"", "\\\"")}\"");
                psi.WorkingDirectory = Directory.Exists(workspace) ? workspace : Environment.CurrentDirectory;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.Environment["CINDER_HOOK_EVENT"] = eventName;
                psi.Environment["CINDER_TOOL_NAME"] = toolName ?? "";
                psi.Environment["CINDER_WORKSPACE"] = workspace ?? "";
                psi.Environment["CINDER_HOOK_PAYLOAD"] = payloadJson ?? "";

                using var proc = Process.Start(psi)!;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                await proc.WaitForExitAsync(timeout.Token);

                var outp = (await proc.StandardOutput.ReadToEndAsync(timeout.Token) + "\n" + await proc.StandardError.ReadToEndAsync(timeout.Token)).Trim();
                if (!string.IsNullOrWhiteSpace(outp)) logs.Add(outp);
                UsageLedger.LogAgent($"Hook [{eventName}:{h.Command}] exit={proc.ExitCode}");
                if (proc.ExitCode != 0)
                    return (false, string.IsNullOrWhiteSpace(outp) ? $"Blocked by {eventName} hook (exit {proc.ExitCode})." : outp);
            }
            catch (Exception ex)
            {
                UsageLedger.LogAgent($"Hook error [{eventName}]: {ex.Message}");
            }
        }
        return (true, string.Join("\n", logs));
    }
}
