namespace AgentCode;

public interface ITerminalHost
{
    string AgentCreateSession(string shell, string workDir);
    Task<string> AgentExecAsync(string sessionId, string command, int timeoutSec, CancellationToken ct);
    string AgentReadOutput(string sessionId, int tailLines = 80);
    string AgentListSessions();
    string AgentStopSession(string sessionId);
}

public interface IBrowserHost
{
    Task<string> AgentNavigateAsync(string url);
    Task<string> AgentInspectAsync(string selector);
    Task<string> AgentClickAsync(string selector);
    Task<string> AgentTypeAsync(string selector, string text, bool submit);
    Task<string> AgentScreenshotAsync(string savePath);
    string AgentConsoleAndNetwork(int limit = 40);
}

public interface IMusicHost
{
    Task<string> AgentPlayMusicAsync(string queryOrPath);
    string AgentMusicControl(string action, int? volume = null);
}
