using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace AgentCode;

public record GitFileChange(string Status, string Path);

public static class GitService
{
    public static bool IsRepo(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return false;
        var cur = new DirectoryInfo(folder);
        while (cur != null)
        {
            if (Directory.Exists(Path.Combine(cur.FullName, ".git"))) return true;
            cur = cur.Parent;
        }
        return false;
    }

    public static async Task<(int code, string output)> RunGitAsync(string folder, string args, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return (-1, "No valid folder.");
        using var p = new Process
        {
            StartInfo = new ProcessStartInfo("git", args)
            {
                WorkingDirectory = folder,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        p.Start();
        var stdoutTask = p.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        var txt = (await stdoutTask + "\n" + await stderrTask).Trim();
        return (p.ExitCode, txt);
    }

    public static async Task<string> GetBranchAsync(string folder)
    {
        if (!IsRepo(folder)) return "";
        var (code, outp) = await RunGitAsync(folder, "rev-parse --abbrev-ref HEAD");
        return code == 0 ? outp.Trim() : "";
    }

    public static async Task<List<GitFileChange>> GetStatusAsync(string folder)
    {
        var list = new List<GitFileChange>();
        if (!IsRepo(folder)) return list;
        var (code, outp) = await RunGitAsync(folder, "status --porcelain");
        if (code != 0 || string.IsNullOrWhiteSpace(outp)) return list;
        foreach (var line in outp.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length < 4) continue;
            list.Add(new GitFileChange(line[..2].Trim(), line[3..].Trim()));
        }
        return list;
    }

    public static Task<(int code, string output)> GetDiffAsync(string folder, string file = "") =>
        RunGitAsync(folder, string.IsNullOrWhiteSpace(file) ? "diff" : $"diff -- \"{file}\"");

    public static List<string> FindSensitiveMatches(IEnumerable<string> paths, IEnumerable<string> patterns)
    {
        var hits = new List<string>();
        var pats = (patterns ?? Enumerable.Empty<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        foreach (var p in paths)
        {
            var name = Path.GetFileName(p);
            foreach (var pat in pats)
            {
                var rx = "^" + Regex.Escape(pat.Trim()).Replace(@"\*", ".*") + "$";
                if (Regex.IsMatch(name, rx, RegexOptions.IgnoreCase) || p.Contains(pat.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    hits.Add(p);
                    break;
                }
            }
        }
        return hits.Distinct().ToList();
    }
}
