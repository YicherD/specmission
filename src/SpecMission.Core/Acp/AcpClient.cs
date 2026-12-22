using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SpecMission.Core.Acp
{
    /// <summary>agent 反向请求的宿主能力：文件读写（限制在工作区）与权限审批。</summary>
    public interface IAcpHost
    {
        string? ReadText(string path, int? line, int? limit);
        bool WriteText(string path, string content);
        /// <summary>返回选中的 optionId；空字符串=取消。</summary>
        Task<string> RequestPermission(PermissionRequest request, CancellationToken ct);
    }

    /// <summary>ACP v1 stdio JSON-RPC 客户端：持有一个 agent 子进程与一条连接。</summary>
    public sealed class AcpClient : IDisposable
    {
        private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        private readonly string _command;
        private readonly string _sessionCwd;
        private readonly IAcpHost _host;
        private Process? _proc;
        private StreamWriter? _stdin;
        private readonly object _gate = new();
        private long _nextId;
        private readonly Dictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
        private bool _closed;
        private Task? _readLoop;

        public event Action<SessionUpdate>? OnUpdate;
        public event Action<string>? OnDisconnected;
        public InitializeResult Capabilities { get; private set; } = new();

        public AcpClient(string command, string sessionCwd, IAcpHost host)
        {
            _command = command;
            _sessionCwd = sessionCwd;
            _host = host;
        }

        public async Task<InitializeResult> StartAsync(string name, string version, CancellationToken ct)
        {
            // 支持 "opencode acp" 这种带参数的命令串（forkdesk cmdline.Split 等价）。
            var parts = _command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var psi = new ProcessStartInfo
            {
                FileName = parts.Length > 0 ? parts[0] : _command,
                Arguments = parts.Length > 1 ? string.Join(" ", parts[1..]) : "",
                // Windows CreateProcess 不接受 UNC 路径作工作目录；进程 cwd 用本地有效目录，
                // 真正的任务目录由 session/new 的 cwd 参数传递（见 NormalizeSessionCwd）。
                WorkingDirectory = LocalProcessCwd(_sessionCwd),
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false)
            };
            _proc = Process.Start(psi) ?? throw new InvalidOperationException("failed to start ACP agent: " + _command);
            SpecMission.Core.State.AppLog.Write("acp process started pid=" + _proc.Id + " cmd=" + _command);
            _stdin = new StreamWriter(_proc.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
            _ = Task.Run(() => DrainStderr());
            _readLoop = Task.Run(ReadLoop);

            var init = await CallAsync("initialize", new
            {
                protocolVersion = 1,
                clientInfo = new { name, version },
                clientCapabilities = new
                {
                    fs = new { readTextFile = true, writeTextFile = true },
                    elicitation = new { form = new { } }
                }
            }, ct).ConfigureAwait(false);
            Capabilities = JsonSerializer.Deserialize<InitializeResult>(init, JsonOpts) ?? new InitializeResult();
            if (Capabilities.ProtocolVersion != 1)
                throw new InvalidOperationException($"unsupported ACP protocol version: {Capabilities.ProtocolVersion}");
            return Capabilities;
        }

        /// <summary>进程启动 cwd：UNC/不可访问路径回退到本地有效目录。</summary>
        private static string LocalProcessCwd(string cwd)
        {
            if (Directory.Exists(cwd)) return cwd;
            var fallback = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Directory.Exists(fallback) ? fallback : Path.GetTempPath();
        }

        /// <summary>session cwd：WSL UNC（\\wsl.localhost\Distro\home\me\xx）转成 WSL POSIX 路径。</summary>
        private static string NormalizeSessionCwd(string cwd)
        {
            var native = cwd.Replace('\\', '/');
            // //wsl.localhost/Distro/home/me/... 或 //wsl$/Distro/home/me/...
            var m = System.Text.RegularExpressions.Regex.Match(
                native, @"^//wsl(?:\.localhost|\$)/[^/]+(/.*)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value;
            return Path.GetFullPath(cwd).Replace('\\', '/');
        }

        private void DrainStderr()
        {
            try { _ = _proc?.StandardError.ReadToEnd(); } catch { }
        }

        private async Task ReadLoop()
        {
            try
            {
                using var reader = new StreamReader(_proc!.StandardOutput.BaseStream, new UTF8Encoding(false));
                while (!_closed)
                {
                    var line = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (line == null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    RpcMessage? msg;
                    try { msg = JsonSerializer.Deserialize<RpcMessage>(line, JsonOpts); }
                    catch { continue; }
                    if (msg != null) Dispatch(msg);
                }
            }
            catch (Exception ex) { if (!_closed) OnDisconnected?.Invoke(ex.Message); }
            finally { FailAll(new InvalidOperationException("ACP agent connection closed")); }
        }

        private void Dispatch(RpcMessage msg)
        {
            // 反向请求（agent -> client）：有 id 且有 method
            if (msg.HasId && msg.Method != null)
            {
                _ = Task.Run(() => HandleRequestAsync(msg));
                return;
            }
            // 我方调用的结果
            if (msg.HasId)
            {
                if (!TryGetId(msg.Id, out var id)) return;
                lock (_gate)
                {
                    if (!_pending.TryGetValue(id, out var tcs)) return;
                    _pending.Remove(id);
                    if (msg.Error != null)
                        tcs.TrySetException(new InvalidOperationException($"ACP {msg.Method ?? ""} error {msg.Error.Code}: {msg.Error.Message}"));
                    else
                        tcs.TrySetResult(msg.Result);
                }
                return;
            }
            // 通知（无 id）
            if (msg.Method == "session/update")
            {
                try
                {
                    var sid = GetStr(msg.Params, "sessionId");
                    var update = msg.Params.ValueKind == JsonValueKind.Object && msg.Params.TryGetProperty("update", out var u)
                        ? u : default;
                    OnUpdate?.Invoke(new SessionUpdate { SessionId = sid, Update = update });
                }
                catch { }
            }
        }

        private bool TryGetId(JsonElement id, out long value)
        {
            value = 0;
            if (id.ValueKind == JsonValueKind.Number) return id.TryGetInt64(out value);
            if (id.ValueKind == JsonValueKind.String && long.TryParse(id.GetString(), out value)) return true;
            return false;
        }

        private static string GetStr(JsonElement e, string name)
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() ?? "" : "";

        private async Task HandleRequestAsync(RpcMessage msg)
        {
            switch (msg.Method)
            {
                case "session/request_permission":
                {
                    var req = JsonSerializer.Deserialize<PermissionRequest>(msg.Params, JsonOpts) ?? new PermissionRequest();
                    string option;
                    try { option = await _host.RequestPermission(req, CancellationToken.None).ConfigureAwait(false); }
                    catch (Exception ex) { Respond(msg.Id, null, ex.Message); return; }
                    if (string.IsNullOrEmpty(option))
                        Respond(msg.Id, new { outcome = new { outcome = "cancelled" } }, null);
                    else
                        Respond(msg.Id, new { outcome = new { outcome = "selected", optionId = option } }, null);
                    return;
                }
                case "fs/read_text_file":
                {
                    var path = GetStr(msg.Params, "path");
                    int? line = GetInt(msg.Params, "line");
                    int? limit = GetInt(msg.Params, "limit");
                    try
                    {
                        var content = _host.ReadText(path, line, limit);
                        if (content == null) Respond(msg.Id, null, "file read unavailable");
                        else Respond(msg.Id, new { content }, null);
                    }
                    catch (Exception ex) { Respond(msg.Id, null, ex.Message); }
                    return;
                }
                case "fs/write_text_file":
                {
                    var path = GetStr(msg.Params, "path");
                    var content = GetStr(msg.Params, "content");
                    try
                    {
                        if (!_host.WriteText(path, content)) Respond(msg.Id, null, "file write unavailable");
                        else Respond(msg.Id, new { }, null);
                    }
                    catch (Exception ex) { Respond(msg.Id, null, ex.Message); }
                    return;
                }
                case "elicitation/create":
                    // 阶段1 不支持表单 elicitation，回 cancel 避免 agent 阻塞。
                    Respond(msg.Id, new { action = "cancel" }, null);
                    return;
                default:
                    Respond(msg.Id, null, "method not supported: " + msg.Method);
                    return;
            }
        }

        private static int? GetInt(JsonElement e, string name)
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)
                ? n : null;

        private Task<JsonElement> CallAsync(string method, object? param, CancellationToken ct)
        {
            var id = Interlocked.Increment(ref _nextId);
            var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                if (_closed) throw new InvalidOperationException("ACP connection is closed");
                _pending[id] = tcs;
            }
            var msg = new RpcMessage
            {
                Id = JsonSerializer.SerializeToElement(id),
                Method = method,
                Params = param == null ? default : JsonSerializer.SerializeToElement(param, JsonOpts)
            };
            try { Send(msg); }
            catch (Exception ex) { lock (_gate) _pending.Remove(id); tcs.TrySetException(ex); }
            // 保留注册句柄并在请求结束时释放，避免每次调用都把 tcs 挂到 ct 上直到 ct 生命周期结束。
            var registration = ct.Register(() => tcs.TrySetCanceled());
            _ = tcs.Task.ContinueWith(_ => registration.Dispose(),
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return tcs.Task;
        }

        private void Send(RpcMessage msg)
        {
            // 手写字典：未设置的 JsonElement 字段是 Undefined，STJ 直接序列化会抛
            // JsonElementConverter.Write InvalidOperationException（与快照那次同类坑）。
            var payload = new Dictionary<string, object?>
            {
                ["jsonrpc"] = "2.0"
            };
            if (msg.HasId) payload["id"] = msg.Id;
            if (msg.Method != null) payload["method"] = msg.Method;
            if (msg.Params.ValueKind != JsonValueKind.Undefined && msg.Params.ValueKind != JsonValueKind.Null)
                payload["params"] = msg.Params;
            if (msg.Result.ValueKind != JsonValueKind.Undefined && msg.Result.ValueKind != JsonValueKind.Null)
                payload["result"] = msg.Result;
            if (msg.Error != null) payload["error"] = msg.Error;
            var json = JsonSerializer.Serialize(payload, JsonOpts) + "\n";
            lock (_gate)
            {
                if (_closed || _stdin == null) throw new InvalidOperationException("ACP connection is closed");
                _stdin.Write(json);
                _stdin.Flush();
            }
        }

        private void Respond(JsonElement id, object? result, string? error)
        {
            var msg = new RpcMessage { Id = id };
            if (error != null) msg.Error = new RpcError { Code = -32000, Message = error };
            else if (result != null) msg.Result = JsonSerializer.SerializeToElement(result, JsonOpts);
            try { Send(msg); } catch { }
        }

        private void FailAll(Exception ex)
        {
            lock (_gate)
            {
                foreach (var tcs in _pending.Values) tcs.TrySetException(ex);
                _pending.Clear();
            }
            OnDisconnected?.Invoke(ex.Message);
        }

        public async Task<NewSessionResult> NewSessionAsync(string cwd, CancellationToken ct)
        {
            var raw = await CallAsync("session/new", new { cwd = NormalizeSessionCwd(cwd), mcpServers = Array.Empty<object>() }, ct).ConfigureAwait(false);
            var r = JsonSerializer.Deserialize<NewSessionResult>(raw, JsonOpts) ?? new NewSessionResult();
            if (raw.ValueKind == JsonValueKind.Object && raw.TryGetProperty("configOptions", out var opts) && opts.ValueKind == JsonValueKind.Array)
                foreach (var o in opts.EnumerateArray()) r.ConfigOptions.Add(ConfigOption.Parse(o));
            return r;
        }

        /// <summary>切换会话的 config option（model / mode 等），返回刷新后的 options。</summary>
        public async Task<List<ConfigOption>> SetConfigOptionAsync(string sessionId, string configId, string value, CancellationToken ct)
        {
            var raw = await CallAsync("session/set_config_option",
                new { sessionId, configId, value }, ct).ConfigureAwait(false);
            var result = new List<ConfigOption>();
            if (raw.ValueKind == JsonValueKind.Object && raw.TryGetProperty("configOptions", out var opts) &&
                opts.ValueKind == JsonValueKind.Array)
                foreach (var o in opts.EnumerateArray()) result.Add(ConfigOption.Parse(o));
            return result;
        }

        /// <summary>agent 是否声明了 image prompt 能力（决定 session/prompt 能否带图片）。</summary>
        public bool CanAcceptImages => Capabilities.Capabilities.PromptCapabilities.Image;

        public Task<PromptResult> PromptAsync(string sessionId, string text, CancellationToken ct)
            => PromptAsync(sessionId, text, null, ct);

        /// <summary>把文本与图片组装为 ACP ContentBlock 数组；图片用 base64 + mimeType（协议 v1 ImageContent）。</summary>
        public async Task<PromptResult> PromptAsync(string sessionId, string text,
            IReadOnlyList<(byte[] Data, string MediaType)>? images, CancellationToken ct)
        {
            var blocks = new List<object> { new { type = "text", text } };
            if (images != null)
                foreach (var img in images)
                    blocks.Add(new
                    {
                        type = "image",
                        data = Convert.ToBase64String(img.Data),
                        mimeType = img.MediaType
                    });
            var raw = await CallAsync("session/prompt", new
            {
                sessionId,
                prompt = blocks
            }, ct).ConfigureAwait(false);
            return JsonSerializer.Deserialize<PromptResult>(raw, JsonOpts) ?? new PromptResult();
        }

        public void Cancel(string sessionId)
        {
            try { Send(new RpcMessage { Method = "session/cancel", Params = JsonSerializer.SerializeToElement(new { sessionId }, JsonOpts) }); }
            catch { }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_closed) return;
                _closed = true;
                try { _stdin?.Dispose(); } catch { }
            }
            FailAll(new InvalidOperationException("ACP agent stopped"));
            try { if (_proc != null && !_proc.HasExited) _proc.Kill(entireProcessTree: true); } catch { }
            try { _proc?.Dispose(); } catch { }
        }
    }
}
