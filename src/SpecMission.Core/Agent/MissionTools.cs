using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using SpecMission.Core.State;

namespace SpecMission.Core.Agent
{
    /// <summary>
    /// 自定义工具。通用文件读写/待办已由 MAF 内置 provider 提供
    /// （FileAccessProvider / TodoProvider），这里只保留业务专属工具：
    /// ask_user（内联提问）、run_command（危险命令走内联审批）与 fetch（抓取网页，走内联审批）。
    /// shell 由运行时/配置决定，工具说明会告诉模型实际使用的 shell 与语法。
    /// </summary>
    public class MissionTools : IDisposable
    {
        private static readonly Regex AnsiPattern = new(
            @"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07]*(?:\x07|\x1B\\)|.)",
            RegexOptions.Compiled);

        private static readonly Regex HtmlNoisePattern = new(
            @"<(script|style|noscript|svg)\b[^>]*>[\s\S]*?</\1>|<!--[\s\S]*?-->",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex HtmlBreakPattern = new(
            @"<br\s*/?>|</(p|div|li|ul|ol|h[1-6]|tr|table|section|article|pre|blockquote)\s*>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex HtmlTagPattern = new(@"<[^>]+>", RegexOptions.Compiled);
        private static readonly Regex BlankLinePattern = new(@"\n{3,}", RegexOptions.Compiled);
        private static readonly HttpClient FetchClient = CreateFetchClient();

        private static HttpClient CreateFetchClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("SpecMission/0.1 (fetch tool)");
            return client;
        }

        private readonly string _root;
        private readonly string _shellExe;
        private readonly string _shellArgs;
        private readonly string _shellDescription;
        private readonly string _shellName;
        private readonly string _shellCwd;
        private readonly ShellPathStyle _shellPathStyle;
        private readonly AskUserCallback? _onAskUser;
        private readonly BackgroundShellRegistry _shellJobs;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ShellInvocation> _invocations = new();

        /// <summary>路径形式由 shell 类型决定，不能只看探测出的 cwd 长什么样：探测失败时 cwd 会是原生路径。</summary>
        private enum ShellPathStyle { Native, GitBash, Wsl }

        /// <summary>不同 shell 的统一调用方式：命令写进脚本文件，只把文件路径交给解释器，彻底避开引号解析。</summary>
        private sealed class ShellInvocation
        {
            public string ScriptPath { get; init; } = "";
            public string PidPath { get; init; } = "";
            public string FileName { get; init; } = "";
            public string Arguments { get; init; } = "";
            public bool IsPosix { get; init; }
        }

        public MissionTools(string missionRoot, ShellSettings? shell = null,
            AskUserCallback? onAskUser = null, string? shellOutputDir = null)
        {
            _root = Path.GetFullPath(missionRoot);
            _shellJobs = new BackgroundShellRegistry(
                shellOutputDir ?? Path.Combine(Path.GetTempPath(), "specmission-shell"));
            (_shellExe, _shellArgs, _shellDescription) = ResolveShell(shell ?? new ShellSettings());
            _shellName = Path.GetFileNameWithoutExtension(_shellExe);
            _shellPathStyle = DetectPathStyle();
            _shellCwd = ProbeShellWorkingDirectory();
            AppLog.Write($"shell resolved exe={_shellExe} style={_shellPathStyle} cwd={_shellCwd}");
            _onAskUser = onAskUser;
        }

        public string MissionRoot => _root;

        /// <summary>写进 run_command 工具描述的运行时信息，模型据此生成兼容命令。</summary>
        public string ShellDescription => _shellDescription;

        public string ShellExecutable => _shellExe;

        /// <summary>实际选中的 shell 名称（如 bash / cmd / powershell），供 UI 与审批提示显示。</summary>
        public string ShellName => _shellName;

        /// <summary>实际 shell 输出的当前目录（供模型在 run_command 里使用）。</summary>
        public string ShellWorkingDirectory => _shellCwd;

        private static (string exe, string args, string description) ResolveShell(ShellSettings settings)
        {
            var platform = OperatingSystem.IsWindows() ? "win32" : "linux";
            var kind = (settings.Kind ?? "auto").Trim().ToLowerInvariant();

            if (OperatingSystem.IsWindows())
            {
                if (kind == "cmd")
                    return ("cmd.exe", "/C ", $"Platform: {platform}. Commands run on Windows using cmd.exe; use '&' to separate commands.");
                if (kind is "powershell" or "pwsh")
                {
                    var pwsh = FindExecutable(settings.ExecutablePath)
                               ?? FindOnPath("pwsh.exe") ?? FindOnPath("powershell.exe") ?? "powershell.exe";
                    return (pwsh, "-NoProfile -Command ", $"Platform: {platform}. Commands run on Windows using PowerShell.");
                }

                // auto / bash：优先自定义路径，再 Git Bash 常见位置，再 PATH 里的 bash。
                var bash = FindBash(settings.ExecutablePath);
                if (bash != null)
                    return (bash, "-c ", $"Platform: {platform}. Commands run on Windows using bash (Git Bash); use bash syntax such as ';' to separate commands.");

                return ("cmd.exe", "/C ", $"Platform: {platform}. Commands run on Windows using cmd.exe; use '&' to separate commands.");
            }

            if (kind == "cmd")
                return ("/bin/sh", "-c ", $"Platform: {platform}. Commands run using /bin/sh.");
            var unixBash = FindExecutable(settings.ExecutablePath) ?? FindOnPath("bash") ?? "/bin/sh";
            return (unixBash, "-c ", $"Platform: {platform}. Commands run using bash; use bash syntax such as ';' to separate commands.");
        }

        private static string? FindBash(string? configured)
        {
            var explicitPath = FindExecutable(configured);
            if (explicitPath != null) return explicitPath;

            var onPath = FindOnPath("bash.exe") ?? FindOnPath("bash");
            if (onPath != null) return onPath;

            var candidates = new[]
            {
                Environment.ExpandEnvironmentVariables(@"%ProgramFiles%\Git\bin\bash.exe"),
                Environment.ExpandEnvironmentVariables(@"%ProgramFiles%\Git\usr\bin\bash.exe"),
                Environment.ExpandEnvironmentVariables(@"%ProgramFiles(x86)%\Git\bin\bash.exe"),
                Environment.ExpandEnvironmentVariables(@"%LOCALAPPDATA%\Programs\Git\bin\bash.exe")
            };
            return candidates.FirstOrDefault(File.Exists);
        }

        private static string? FindExecutable(string? path)
            => !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? path : null;

        private static string? FindOnPath(string name)
        {
            var pathVar = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrEmpty(pathVar)) return null;
            foreach (var dir in pathVar.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                try
                {
                    var candidate = Path.Combine(dir.Trim('"'), name);
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
            return null;
        }

        /// <summary>由可执行文件与 shell 名判断路径形式，而不是依赖可能探测失败的 cwd。</summary>
        private ShellPathStyle DetectPathStyle()
        {
            if (!IsPosixShellName(_shellName)) return ShellPathStyle.Native;
            var exe = _shellExe.Replace('\\', '/');
            if (exe.Contains("/system32/", StringComparison.OrdinalIgnoreCase) ||
                exe.Contains("/wsl", StringComparison.OrdinalIgnoreCase))
                return ShellPathStyle.Wsl;
            if (OperatingSystem.IsWindows()) return ShellPathStyle.GitBash;
            return ShellPathStyle.Native;
        }

        private static bool IsPosixShellName(string name)
            => name.Contains("bash", StringComparison.OrdinalIgnoreCase) ||
               name is "sh" or "dash" or "zsh";

        /// <summary>
        /// shell 眼中的当前目录。优先让实际 shell 输出；探测失败时按 shell 类型从原生目录推导，
        /// 避免把 Windows 路径交给 POSIX shell（反斜杠会被吃掉，导致 exit=127）。
        /// </summary>
        private string ProbeShellWorkingDirectory()
        {
            // POSIX shell 的每条命令都通过脚本 cd 到 ShellRoot，因此它的 cwd 就是任务根本身。
            // 不再用 -c 拼命令探测：WSL/Git Bash 的进程参数会拆掉引号与 &&，反而得到错误的 home。
            if (_shellPathStyle != ShellPathStyle.Native) return ShellRoot;

            try
            {
                var probe = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = _shellExe,
                    Arguments = _shellArgs + ProbeCommand,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = _root
                };
                using var proc = System.Diagnostics.Process.Start(probe);
                if (proc == null) return FallbackCwd();
                var output = proc.StandardOutput.ReadToEndAsync();
                if (!proc.WaitForExit(3000))
                {
                    try { proc.Kill(); } catch { }
                    AppLog.Write("shell cwd probe timeout, fallback by style=" + _shellPathStyle);
                    return FallbackCwd();
                }
                var line = output.GetAwaiter().GetResult()
                    .Split('\n').Select(x => x.Trim()).LastOrDefault(x => x.Length > 0);
                if (proc.ExitCode != 0 || string.IsNullOrEmpty(line))
                {
                    AppLog.Write($"shell cwd probe failed exit={proc.ExitCode} style={_shellPathStyle}, fallback");
                    return FallbackCwd();
                }
                return line;
            }
            catch (Exception ex)
            {
                AppLog.Write("shell cwd probe failed: " + ex.Message + ", fallback by style=" + _shellPathStyle);
                return FallbackCwd();
            }
        }

        private string FallbackCwd()
            => _shellPathStyle == ShellPathStyle.Native ? _root : ShellRoot;

        /// <summary>任务根在 shell 中的形式：WSL 的 UNC 路径与 Windows 盘符都要转 POSIX。</summary>
        private string ShellRoot
        {
            get
            {
                if (_shellPathStyle == ShellPathStyle.Native) return _root;
                var native = _root.Replace('\\', '/');
                var unc = Regex.Match(native, @"^//wsl(?:\.localhost|\$)/[^/]+(/.*)$", RegexOptions.IgnoreCase);
                if (unc.Success) return unc.Groups[1].Value;
                var drive = Regex.Match(native, @"^([A-Za-z]):/(.*)$");
                if (drive.Success)
                {
                    var prefix = _shellPathStyle == ShellPathStyle.Wsl
                        ? "/mnt/" + char.ToLowerInvariant(drive.Groups[1].Value[0])
                        : "/" + char.ToLowerInvariant(drive.Groups[1].Value[0]);
                    return prefix + "/" + drive.Groups[2].Value;
                }
                return native;
            }
        }

        private static string QuotePosix(string path) => "'" + path.Replace("'", "'\\''") + "'";

        private string ProbeCommand => _shellName.ToLowerInvariant() switch
        {
            "cmd" => "cd",
            "powershell" or "pwsh" => "(Get-Location).Path",
            _ => "pwd"
        };

        /// <summary>向用户提问并等待内联回答；choices 用 | 分隔，返回用户选中的项或输入文本。</summary>
        public async Task<string> AskUser(string question, string choices = "")
        {
            if (_onAskUser == null) return "[user unavailable] " + question;
            return await _onAskUser(question, choices);
        }

        /// <summary>抓取 http/https 页面并转成可读文本；网络请求需要用户审批。</summary>
        public async Task<string> Fetch(string url, CancellationToken ct = default)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return "[error] fetch only supports http/https URLs: " + url;

            const int maxChars = 20000;
            var maxBytes = maxChars * 4; // 留足标签/多字节字符空间，单页最多约 80KB
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                using var resp = await FetchClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    return $"[error] HTTP {(int)resp.StatusCode} {resp.ReasonPhrase} for {uri}";

                var media = resp.Content.Headers.ContentType?.MediaType ?? "";
                if (!IsFetchableText(media))
                    return $"[error] unsupported content type '{media}' for fetch: {uri}";

                Encoding enc;
                try
                {
                    var charset = resp.Content.Headers.ContentType?.CharSet?.Trim('"');
                    enc = string.IsNullOrEmpty(charset) ? Encoding.UTF8 : Encoding.GetEncoding(charset);
                }
                catch { enc = Encoding.UTF8; }

                await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var reader = new StreamReader(stream, enc, detectEncodingFromByteOrderMarks: true);
                var buffer = new char[4096];
                var sb = new StringBuilder();
                while (sb.Length < maxBytes)
                {
                    var want = Math.Min(buffer.Length, maxBytes - sb.Length);
                    var read = await reader.ReadAsync(buffer.AsMemory(0, want), ct).ConfigureAwait(false);
                    if (read == 0) break;
                    sb.Append(buffer, 0, read);
                }

                var rawTruncated = sb.Length >= maxBytes;
                var text = media.Contains("html", StringComparison.OrdinalIgnoreCase)
                    ? HtmlToText(sb.ToString()) : sb.ToString();
                text = text.Trim();
                if (text.Length > maxChars)
                {
                    text = text.Substring(0, maxChars) + "\n... [truncated]";
                }
                AppLog.Write($"fetch url={uri} status={(int)resp.StatusCode} chars={text.Length}");
                return $"url={uri}\ncontentType={media}\n{text}" +
                    (rawTruncated ? "\n[source was truncated before conversion]" : "");
            }
            catch (OperationCanceledException) { return "[cancelled] fetch: " + url; }
            catch (Exception ex)
            {
                AppLog.Write("fetch failed url=" + uri + " error=" + ex.Message);
                return "[error] fetch failed: " + ex.Message;
            }
        }

        private static bool IsFetchableText(string media)
            => media.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
               || media is "application/json" or "application/xml" or "application/javascript"
                  or "application/xhtml+xml" or "application/x-ndjson"
               || media.EndsWith("+json", StringComparison.OrdinalIgnoreCase)
               || media.EndsWith("+xml", StringComparison.OrdinalIgnoreCase);

        /// <summary>去掉脚本/样式/注释与标签，保留段落与列表换行，解码实体。</summary>
        private static string HtmlToText(string html)
        {
            var text = HtmlNoisePattern.Replace(html, " ");
            text = HtmlBreakPattern.Replace(text, "\n");
            text = WebUtility.HtmlDecode(HtmlTagPattern.Replace(text, " "));
            var lines = text.Replace("\r", "").Split('\n')
                .Select(l => Regex.Replace(l, @"[ \t\u00A0]+", " ").Trim())
                .Where(l => l.Length > 0);
            return BlankLinePattern.Replace(string.Join("\n", lines), "\n\n");
        }

        /// <summary>跑 shell 命令；超时或 background=true 时转入后台，进程继续运行。</summary>
        public async Task<string> RunCommand(string command, int timeoutSeconds = 60, CancellationToken ct = default,
            bool background = false)
        {
            var effectiveTimeout = Math.Max(20, timeoutSeconds); // shell 启动（WSL/Git Bash）可能吃掉数秒
            AppLog.Write($"run_command start shell={_shellName} timeout={effectiveTimeout}s background={background} cmd={command}");
            var started = DateTime.UtcNow;
            var id = _shellJobs.NewId();
            var invocation = BuildInvocation(id, command);
            var proc = StartProcess(invocation);
            if (proc == null)
            {
                DeleteScript(invocation.ScriptPath);
                _invocations.TryRemove(id, out _);
                return "[error] failed to start process";
            }

            var job = _shellJobs.Add(id, command, proc);
            job.ShellOutputPath = ToShellPath(job.OutputPath);
            var sink = new OutputSink(job.OutputPath);
            var outTask = sink.PumpAsync(proc.StandardOutput);
            var errTask = sink.PumpAsync(proc.StandardError, "--- stderr ---\n");

            if (background) return MoveToBackground(job, proc, sink, outTask, errTask, scriptPath: invocation.ScriptPath);

            var exitTask = proc.WaitForExitAsync();
            var timeoutTask = Task.Delay(TimeSpan.FromSeconds(effectiveTimeout));
            var cancelTask = Task.Delay(Timeout.Infinite, ct);
            var finished = await Task.WhenAny(exitTask, timeoutTask, cancelTask).ConfigureAwait(false);

            if (finished == timeoutTask)
                return MoveToBackground(job, proc, sink, outTask, errTask, effectiveTimeout, invocation.ScriptPath);

            if (finished == cancelTask)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                await Task.WhenAll(outTask, errTask).ConfigureAwait(false);
                sink.Dispose();
                proc.Dispose();
                _shellJobs.Discard(job.Id);
                DeleteScript(invocation.ScriptPath);
                DeleteScript(invocation.PidPath);
                _invocations.TryRemove(id, out _);
                AppLog.Write("run_command cancelled");
                return "[cancelled] command stopped by user: " + command;
            }

            await exitTask.ConfigureAwait(false);
            await Task.WhenAll(outTask, errTask).ConfigureAwait(false);
            var exitCode = SafeExitCode(proc); // 必须在 Dispose 之前读取
            sink.Dispose();
            proc.Dispose();
            _shellJobs.Discard(job.Id);
            DeleteScript(invocation.ScriptPath);
            DeleteScript(invocation.PidPath);
            _invocations.TryRemove(id, out _);
            var output = AnsiPattern.Replace(sink.Text.ToString(), "");
            AppLog.Write($"run_command end exit={exitCode} ms={(long)(DateTime.UtcNow - started).TotalMilliseconds}");
            // POSIX 找不到命令是 127；cmd 是 9009；PowerShell 是 1。
            var hint = exitCode is 127 or 9009
                ? CoreText.T("core.cmdNotFoundHint")
                : "";
            return "exit=" + exitCode + "\n" + output + hint;
        }

        private static int SafeExitCode(System.Diagnostics.Process proc)
        {
            try { return proc.ExitCode; } catch { return -1; }
        }

        /// <summary>
        /// <summary>
        /// 统一的跨 shell 调用：把命令写成对应 shell 的脚本文件，只把「脚本路径」交给解释器。
        /// 这样注释、引号、换行、管道、重定向都由脚本自己解析，不经过进程命令行的二次转义。
        /// </summary>
        private ShellInvocation BuildInvocation(string id, string command)
        {
            var dir = _shellJobs.OutputDir;
            var utf8 = new UTF8Encoding(false);
            var pidPath = Path.Combine(dir, id + ".pid");

            if (IsPosixShell)
            {
                var script = Path.Combine(dir, id + ".sh");
                File.WriteAllText(script,
                    $"cd {QuotePosix(ShellRoot)}\necho $$ > {QuotePosix(ToShellPath(pidPath))}\n{command}\n", utf8);
                var invocation = new ShellInvocation
                {
                    ScriptPath = script, PidPath = pidPath, FileName = _shellExe,
                    Arguments = PathForShell(script), IsPosix = true
                };
                _invocations[id] = invocation;
                return invocation;
            }

            if (IsCmdShell)
            {
                var script = Path.Combine(dir, id + ".bat");
                File.WriteAllText(script, "@echo off\r\n" + command + "\r\n", utf8);
                var invocation = new ShellInvocation
                {
                    ScriptPath = script, PidPath = pidPath, FileName = "cmd.exe",
                    Arguments = "/C \"" + script + "\""
                };
                _invocations[id] = invocation;
                return invocation;
            }

            var ps = Path.Combine(dir, id + ".ps1");
            File.WriteAllText(ps, $"$PID | Set-Content -Path '{pidPath}'\n{command}\n", utf8);
            var psInvocation = new ShellInvocation
            {
                ScriptPath = ps, PidPath = pidPath, FileName = _shellExe,
                Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + ps + "\""
            };
            _invocations[id] = psInvocation;
            return psInvocation;
        }

        private bool IsPosixShell => IsPosixShellName(_shellName);

        private bool IsCmdShell => _shellName.Equals("cmd", StringComparison.OrdinalIgnoreCase);

        private bool IsPowerShellShell =>
            _shellName.Equals("powershell", StringComparison.OrdinalIgnoreCase) ||
            _shellName.Equals("pwsh", StringComparison.OrdinalIgnoreCase);

        /// <summary>POSIX shell 一律用 shell 形式路径；不能因为 cwd 探测失败回退成原生路径就传 Windows 路径给 bash。</summary>
        private string PathForShell(string nativePath)
            => IsPosixShell ? ToShellPath(nativePath) : nativePath;

        private static void DeleteScript(string? path)
        {
            if (path == null) return;
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private System.Diagnostics.Process? StartProcess(ShellInvocation invocation)
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = invocation.FileName,
                Arguments = invocation.Arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                // POSIX / PowerShell 默认输出 UTF-8；cmd 保留系统控制台编码避免破坏本地化输出。
                StandardOutputEncoding = invocation.IsPosix || IsPowerShellShell
                    ? new UTF8Encoding(false) : null,
                StandardErrorEncoding = invocation.IsPosix || IsPowerShellShell
                    ? new UTF8Encoding(false) : null,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = _root
            };
            return System.Diagnostics.Process.Start(psi);
        }

        /// <summary>按 shell 类型推导文件在 shell 中的路径（WSL=/mnt/c/...，Git Bash=/c/...）。</summary>
        private string ToShellPath(string nativePath)
        {
            if (_shellPathStyle == ShellPathStyle.Native) return nativePath;
            if (nativePath.Length >= 3 && nativePath[1] == ':')
            {
                var drive = char.ToLowerInvariant(nativePath[0]);
                var rest = nativePath.Substring(3).Replace('\\', '/').TrimStart('/');
                var prefix = _shellPathStyle == ShellPathStyle.Wsl ? "/mnt/" + drive : "/" + drive;
                return prefix + "/" + rest;
            }
            var normalized = nativePath.Replace('\\', '/');
            return normalized.StartsWith('/') ? normalized : nativePath;
        }

        /// <summary>把仍在运行的进程交给后台注册表，立即返回提示给模型。</summary>
        private string MoveToBackground(BackgroundShellJob job, System.Diagnostics.Process proc,
            OutputSink sink, Task outTask, Task errTask, int? timeoutSeconds = null, string? scriptPath = null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.WhenAll(outTask, errTask).ConfigureAwait(false);
                    await job.WaitForExitAsync().ConfigureAwait(false);
                    _shellJobs.NotifyFinished(job);
                    AppLog.Write($"background shell finished id={job.Id} cmd={job.Command}");
                }
                catch (Exception ex)
                {
                    AppLog.Write("background shell failed: " + ex.Message);
                }
                finally
                {
                    sink.Dispose();
                    proc.Dispose();
                    DeleteScript(scriptPath);
                    if (_invocations.TryRemove(job.Id, out var inv)) DeleteScript(inv.PidPath);
                    _shellJobs.Prune();
                }
            });
            var notice = timeoutSeconds == null
                ? "Command started in background."
                : $"Command did not finish within {timeoutSeconds}s (wall time includes shell startup) and was moved to the background.";
            AppLog.Write($"background shell started id={job.Id} pid={job.Pid} shellOutput={job.ShellOutputPath}");
            _shellJobs.NotifyStarted(job);
            // 只暴露 shell 可直接读取的路径：Windows 原生 output= 会让 WSL/Git Bash 里的模型拼错。
            return $"status=running shellID={job.Id} pid={job.Pid} wallTimeSeconds={job.WallSeconds:0.0} " +
                   $"shellOutput={job.ShellOutputPath}\n{notice} " +
                   "To read the output, read the exact shellOutput path above with your shell (cat on bash/sh, type on cmd, Get-Content on PowerShell); " +
                   "do not construct a path yourself. Do not start another copy; you will be notified when it completes.";
        }

        /// <summary>等待后台命令完成（最多 seconds），返回状态与输出尾部。</summary>
        public async Task<string> WaitBackground(string id, int seconds = 30)
        {
            var job = _shellJobs.Get(id);
            if (job == null) return "background shell not found: " + id;
            var wait = Math.Clamp(seconds, 1, 270);
            var finished = await Task.WhenAny(job.WaitForExitAsync(), Task.Delay(TimeSpan.FromSeconds(wait))).ConfigureAwait(false);
            var status = job.IsRunning ? "running" : "completed";
            var tail = await ReadTailAsync(job.OutputPath).ConfigureAwait(false);
            AppLog.Write($"wait_background id={id} status={status}");
            return $"shellID={id} status={status} wallTimeSeconds={job.WallSeconds:0.0} shellOutput={job.ShellOutputPath}\n{tail}";
        }

        /// <summary>取消后台命令。</summary>
        public string CancelBackground(string id)
        {
            var job = _shellJobs.Get(id);
            if (job == null) return "background shell not found: " + id;
            _shellJobs.Stop(id);
            AppLog.Write($"cancel_background id={id}");
            return "cancel requested: " + id;
        }

        /// <summary>供 UI 预览输出尾部。后台进程正持有写句柄，读取必须允许并发写。</summary>
        public static async Task<string> ReadTailAsync(string path, int chars = 4000)
        {
            try
            {
                if (!File.Exists(path)) return "(no output yet)";
                // File.ReadAllTextAsync 默认 FileShare.Read（不允许写），与仍在写入的 OutputSink 冲突。
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                    bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
                using var reader = new StreamReader(fs, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
                var text = await reader.ReadToEndAsync().ConfigureAwait(false);
                return text.Length <= chars ? text : text.Substring(text.Length - chars);
            }
            catch (Exception ex) { return "(read failed: " + ex.Message + ")"; }
        }

        public IReadOnlyList<BackgroundShellJob> BackgroundJobs => _shellJobs.Jobs;

        public event Action<BackgroundShellJob>? JobStarted
        {
            add => _shellJobs.JobStarted += value;
            remove => _shellJobs.JobStarted -= value;
        }

        public event Action<BackgroundShellJob>? JobFinished
        {
            add => _shellJobs.JobFinished += value;
            remove => _shellJobs.JobFinished -= value;
        }

        /// <summary>
        /// 停止后台命令：先杀 Windows 侧进程树，再按实际 shell 的类型终止脚本记录的远端 PID
        /// （WSL/Git Bash 的 python 不在 Windows 进程树里，只杀 bash.exe 不够）。
        /// </summary>
        public void RemoveBackground(string id) => _shellJobs.Discard(id);

        public void StopBackground(string id)
        {
            _shellJobs.Stop(id);
            if (!_invocations.TryGetValue(id, out var invocation)) return;
            try
            {
                var pid = File.Exists(invocation.PidPath) ? File.ReadAllText(invocation.PidPath).Trim() : "";
                if (!int.TryParse(pid, out _)) return;
                var ext = invocation.IsPosix ? ".sh" : ".ps1";
                var stopScript = Path.Combine(_shellJobs.OutputDir, id + "-stop" + ext);
                var content = invocation.IsPosix
                    ? $"kill -TERM {pid}\n"
                    : $"Stop-Process -Id {pid} -Force -ErrorAction SilentlyContinue\n";
                File.WriteAllText(stopScript, content, new UTF8Encoding(false));
                var arguments = invocation.IsPosix
                    ? PathForShell(stopScript)
                    : "-NoProfile -ExecutionPolicy Bypass -File \"" + stopScript + "\"";
                using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = invocation.FileName,
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                AppLog.Write($"remote stop id={id} pid={pid} shell={invocation.FileName}");
            }
            catch (Exception ex)
            {
                AppLog.Write("remote stop failed: " + ex.Message);
            }
        }

        /// <summary>关闭任务/应用时停止所有后台 shell，避免遗留子进程。</summary>
        public void Dispose()
        {
            _shellJobs.StopAll();
            _invocations.Clear();
        }

        /// <summary>输出边读边落盘：后台任务即使还没结束，输出文件也始终有内容可读。</summary>
        private sealed class OutputSink : IDisposable
        {
            private readonly StreamWriter _writer;
            private readonly SemaphoreSlim _gate = new(1, 1);
            public StringBuilder Text { get; } = new();

            public OutputSink(string path)
            {
                _writer = new StreamWriter(path, false, new UTF8Encoding(false));
            }

            public async Task PumpAsync(StreamReader reader, string prefix = "")
            {
                var buffer = new char[2048];
                if (prefix.Length > 0) await AppendAsync(prefix).ConfigureAwait(false);
                while (true)
                {
                    var count = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                    if (count == 0) break;
                    await AppendAsync(new string(buffer, 0, count)).ConfigureAwait(false);
                }
            }

            private async Task AppendAsync(string chunk)
            {
                var clean = AnsiPattern.Replace(chunk, "");
                await _gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    Text.Append(clean);
                    await _writer.WriteAsync(clean).ConfigureAwait(false);
                    await _writer.FlushAsync().ConfigureAwait(false);
                }
                finally { _gate.Release(); }
            }

            public void Dispose()
            {
                _writer.Dispose();
                _gate.Dispose();
            }
        }
    }
}
