using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicIsland.Services;

/// <summary>
/// Local HTTP endpoint the Claude Code hook script talks to.
/// PermissionRequest waits for the user's click on the island; notifications are fire-and-forget.
/// </summary>
public sealed class ClaudeBridge
{
    public const int Port = 47811;
    private const long MaxBody = 1_000_000;
    private const int MaxPending = 4;
    private int _pending;

    /// <summary>
    /// A random secret only this Windows user can read. The hook script sends it with every call,
    /// so other programs and web pages can't fake Claude Code requests.
    /// </summary>
    // %USERPROFILE%\.atoll is not redirected inside the Store package, so the hook script (run by Claude Code) sees the same file
    public static string TokenPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".atoll", "bridge.token");

    private static readonly Lazy<byte[]> Token = new(() =>
    {
        try
        {
            if (File.Exists(TokenPath))
            {
                var existing = File.ReadAllText(TokenPath).Trim();
                if (existing.Length >= 32) return Encoding.ASCII.GetBytes(existing);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(TokenPath)!);
            var fresh = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            File.WriteAllText(TokenPath, fresh);
            return Encoding.ASCII.GetBytes(fresh);
        }
        catch { return RandomNumberGenerator.GetBytes(32); }   // unusable token = bridge stays closed
    });

    /// <summary>Only the hook script may talk to us: no browsers, the right secret, small JSON bodies.</summary>
    private static bool IsTrusted(HttpListenerRequest r) =>
        IsTrusted(r.HttpMethod, r.Headers["Origin"], r.Headers["Referer"], r.ContentType, r.ContentLength64, r.IsLocal, r.Headers["X-Island-Token"], Token.Value);

    internal static bool IsTrusted(string method, string? origin, string? referer, string? contentType, long length, bool isLocal, string? token, byte[] expected)
    {
        if (method != "POST") return false;
        if (origin != null || referer != null) return false;          // a web page
        if (!(contentType ?? "").StartsWith("application/json", StringComparison.OrdinalIgnoreCase)) return false;
        if (length is < 0 or > MaxBody) return false;
        if (!isLocal) return false;
        var sent = Encoding.ASCII.GetBytes(token ?? "");
        return CryptographicOperations.FixedTimeEquals(sent, expected);
    }

    public sealed class PermissionRequest
    {
        public required string Tool { get; init; }
        public required string Details { get; init; }
        public required string Project { get; init; }
        /// <summary>"Claude Code" or "Codex".</summary>
        public string Agent { get; init; } = "Claude Code";
        public TaskCompletionSource<string?> Decision { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed record Notice(string Kind, string Title, string Message, string Project, string Agent = "Claude Code");

    private HttpListener? _listener;

    /// <summary>Raised on a background thread.</summary>
    public event Action<PermissionRequest>? PermissionRequested;
    public event Action<Notice>? Notified;
    /// <summary>Claude Code's task list changed (raised on a background thread).</summary>
    public event Action<ClaudePlan.Snapshot>? PlanChanged;
    /// <summary>A real call from an agent's hook arrived: "Claude Code" or "Codex" (background thread).</summary>
    public event Action<string>? EventArrived;
    /// <summary>What an agent is doing: (agent, project, "start" | "tool" | "stop", a short description).</summary>
    public event Action<string, string, string, string?>? Activity;
    /// <summary>How full the session's context is (agent, 0…1), read from its transcript after each prompt and tool.</summary>
    public event Action<string, double>? ContextUsed;
    /// <summary>The check from Settings came through the installed hook: its nonce (background thread).</summary>
    public event Action<string>? CheckArrived;
    private readonly ClaudePlan _plan = new();

    public bool IsRunning => _listener?.IsListening == true;

    public void Start()
    {
        try
        {
            _ = Token.Value;   // the hook script needs the secret on disk before the first call
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://localhost:{Port}/");
            _listener.Start();
            _ = Task.Run(LoopAsync);
        }
        catch
        {
            _listener = null; // port busy or not allowed - island works without the bridge
        }
    }

    private async Task LoopAsync()
    {
        while (_listener?.IsListening == true)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { return; }
            _ = Task.Run(() => HandleAsync(ctx));
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        string response = "";
        if (!IsTrusted(ctx.Request))
        {
            try { ctx.Response.StatusCode = 403; ctx.Response.Close(); } catch { /* the caller went away */ }
            return;
        }
        try
        {
            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            var json = JsonNode.Parse(body) as JsonObject ?? new JsonObject();
            var project = Path.GetFileName((json["cwd"]?.GetValue<string>() ?? "").TrimEnd('\\', '/'));
            var agent = ctx.Request.QueryString["src"] == "codex" ? "Codex" : "Claude Code";

            // "Check" in Settings ran the installed hook: it got here, nothing to show
            if (json["atoll_check"] is JsonValue check && check.TryGetValue<string>(out var nonce)) { CheckArrived?.Invoke(nonce); goto answer; }
            EventArrived?.Invoke(agent);

            switch (ctx.Request.Url?.AbsolutePath)
            {
                case "/permission":
                {
                    // too many open questions at once: let Claude Code ask in the terminal instead
                    if (Interlocked.Increment(ref _pending) > MaxPending)
                    {
                        Interlocked.Decrement(ref _pending);
                        break;
                    }
                    try
                    {
                    var req = new PermissionRequest
                    {
                        Tool = json["tool_name"]?.GetValue<string>() ?? "?",
                        Details = Describe(json["tool_name"]?.GetValue<string>(), json["tool_input"]),
                        Project = project,
                        Agent = agent,
                    };
                    PermissionRequested?.Invoke(req);
                    var winner = await Task.WhenAny(req.Decision.Task, Task.Delay(TimeSpan.FromSeconds(110)));
                    var behavior = winner == req.Decision.Task ? req.Decision.Task.Result : null;
                    req.Decision.TrySetResult(null);

                    if (behavior is "allow" or "deny")
                    {
                        var decision = new JsonObject { ["behavior"] = behavior };
                        if (behavior == "deny") decision["message"] = "The user denied this from Atoll.";
                        response = new JsonObject
                        {
                            ["hookSpecificOutput"] = new JsonObject
                            {
                                ["hookEventName"] = "PermissionRequest",
                                ["decision"] = decision,
                            },
                        }.ToJsonString();
                    }
                    }
                    finally { Interlocked.Decrement(ref _pending); }
                    break; // empty response = ask in the terminal as usual
                }
                case "/notify":
                {
                    var evt = json["hook_event_name"]?.GetValue<string>() ?? "";
                    if (json["transcript_path"]?.GetValue<string>() is { Length: > 0 } transcript && evt is "UserPromptSubmit" or "PostToolUse" or "Stop"
                        && ContextOf(transcript) is { } used)
                        ContextUsed?.Invoke(agent, used);
                    if (evt == "UserPromptSubmit")
                        Activity?.Invoke(agent, project, "start", null);
                    else if (evt == "PostToolUse")
                    {
                        ClaudePlan.Snapshot? plan;
                        lock (_plan) plan = _plan.Apply(json, project);
                        if (plan != null) PlanChanged?.Invoke(plan);
                        Activity?.Invoke(agent, project, "tool", Doing(json["tool_name"]?.GetValue<string>(), json["tool_input"]));
                    }
                    else if (evt == "Stop")
                    {
                        var last = json["last_assistant_message"]?.GetValue<string>() ?? "";
                        Activity?.Invoke(agent, project, "stop", null);
                        Notified?.Invoke(new Notice("stop", agent == "Codex" ? L.T("Codex закончил") : L.T("Claude Code закончил"), last, project, agent));
                    }
                    else
                    {
                        var type = json["notification_type"]?.GetValue<string>() ?? "";
                        var msg = json["message"]?.GetValue<string>() ?? "";
                        Notified?.Invoke(new Notice(type, json["title"]?.GetValue<string>() ?? agent, msg, project, agent));
                    }
                    break;
                }
            }
        }
        catch (Exception ex) { Log.Write("claude bridge: " + ex.GetType().Name + ": " + ex.Message); }

        answer:
        try
        {
            var bytes = Encoding.UTF8.GetBytes(response);
            ctx.Response.ContentType = "application/json";
            ctx.Response.ContentLength64 = bytes.Length;
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        }
        catch { /* the hook gave up before the answer */ }
    }

    private static string Describe(string? tool, JsonNode? input)
    {
        if (input is not JsonObject o) return "";
        string? Get(string k) => o[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

        var text = tool switch
        {
            "Bash" or "PowerShell" or "apply_patch" or "shell" => Get("command"),
            "Edit" or "Write" or "Read" or "NotebookEdit" => Get("file_path"),
            "WebFetch" => Get("url"),
            "WebSearch" => Get("query"),
            _ => null,
        } ?? o.ToJsonString(new JsonSerializerOptions { WriteIndented = false });

        var desc = Get("description");
        if (!string.IsNullOrWhiteSpace(desc) && desc != text) text = desc + "\n" + text;
        return text.Length > 600 ? text[..600] + "…" : text;
    }

    /// <summary>A tool use in a few words: "Editing MainWindow.cs", "Running dotnet build".</summary>
    internal static string Doing(string? tool, JsonNode? input)
    {
        string? Str(string key) => input?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        string? file = Str("file_path") ?? Str("notebook_path") ?? Str("path");
        string name = file != null ? Path.GetFileName(file.TrimEnd('\\', '/')) : "";
        string Short(string? s, int n) => s == null ? "" : (s = s.Replace('\n', ' ').Trim()).Length > n ? s[..n] + "…" : s;
        return tool switch
        {
            "Edit" or "MultiEdit" or "Write" or "NotebookEdit" => L.T("Правит") + " " + name,
            "Read" => L.T("Читает") + " " + name,
            "Bash" or "PowerShell" => L.T("Выполняет") + " " + Short(Str("command"), 28),
            "Grep" or "Glob" => L.T("Ищет") + " " + Short(Str("pattern"), 24),
            "WebFetch" or "WebSearch" => L.T("Ищет в интернете"),
            "Task" or "Agent" => L.T("Запускает помощника"),
            "TaskCreate" or "TaskUpdate" or "TodoWrite" => L.T("Обновляет план"),
            null or "" => L.T("работает"),
            _ => tool,
        };
    }

    /// <summary>
    /// How full the context is: the last assistant message's usage in the session's transcript (input + cache tokens) over
    /// the window (200 000 tokens; past that, the 1 000 000 one). Only the file's last 256 KB are read. Null if unknown.
    /// </summary>
    internal static double? ContextOf(string transcriptPath)
    {
        try
        {
            using var f = new FileStream(transcriptPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long from = Math.Max(0, f.Length - 256 * 1024);
            f.Seek(from, SeekOrigin.Begin);
            using var r = new StreamReader(f, Encoding.UTF8);
            var lines = r.ReadToEnd().Split('\n');
            return ContextOfLines(lines);
        }
        catch { return null; }
    }

    internal static double? ContextOfLines(IReadOnlyList<string> lines)
    {
        for (int i = lines.Count - 1; i >= 0; i--)
        {
            var line = lines[i];
            if (!line.Contains("\"usage\"")) continue;
            try
            {
                if (JsonNode.Parse(line)?["message"]?["usage"] is not JsonObject u) continue;
                long Tok(string k) => u[k] is JsonValue v && v.TryGetValue<long>(out var n) ? n : 0;
                long used = Tok("input_tokens") + Tok("cache_creation_input_tokens") + Tok("cache_read_input_tokens");
                if (used <= 0) continue;
                double window = used > 200_000 ? 1_000_000 : 200_000;
                return Math.Clamp(used / window, 0, 1);
            }
            catch { /* a line cut in half at the start of the read */ }
        }
        return null;
    }
}
