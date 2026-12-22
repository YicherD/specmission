using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using SpecMission.Core.State;

namespace SpecMission.Core.Agent
{
    public enum PermissionDecision { Allow, Ask, Deny }

    /// <summary>操作类别：决定审批力度与是否允许“总是允许”。</summary>
    public enum PermissionCategory
    {
        Mission,     // 任务目录内：宽松
        External,    // 任务目录外 / 网络：收紧，可按具体资源记住
        Sensitive,   // .env / 凭据：每次询问，禁止 Always
        Environment, // 软件环境（安装、全局配置、服务）：谨慎，禁止 Always
        System       // 用户系统/破坏性：禁止
    }

    public sealed class PermissionVerdict
    {
        public PermissionDecision Decision { get; init; }
        public PermissionCategory Category { get; init; }
        public string Reason { get; init; } = "";
        /// <summary>规则键：Always 只放行同一资源，不做工具级 blanket 授权。</summary>
        public string RuleKey { get; init; } = "";
        /// <summary>敏感、环境、系统类操作禁止“总是允许”。</summary>
        public bool AllowAlways => Category is PermissionCategory.Mission or PermissionCategory.External;
    }

    /// <summary>
    /// 权限策略：任务目录内宽松、目录外收紧、系统操作禁止、软件环境操作谨慎。
    /// 借鉴 OpenCode 的 deny &gt; ask &gt; allow 优先级与「Always 按资源记忆」，
    /// 并显式处理 Windows / Git Bash / WSL 三种路径形态与相对路径。
    /// </summary>
    public static class PermissionPolicy
    {
        private static readonly Regex SystemCommandPattern = new(
            @"\b(format\s+[a-z]:|mkfs\b|diskpart\b|bcdedit\b|shutdown\b|reg\s+(add|delete)\s+HKLM|" +
            @"net\s+(user|localgroup)\b|takeown\b|icacls\b|sudo\b|rm\s+-rf\s+(\/|c:\\|%systemroot%)|" +
            @"del\s+/[fs]\s+[a-z]:\\|Remove-Item\s+[^\n]*-Recurse[^\n]*\\\\)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex EnvironmentCommandPattern = new(
            @"\b(npm\s+(i|install)\s+-g|pip(3)?\s+install|pipx\s+install|dotnet\s+tool\s+install|" +
            @"winget\s+install|choco\s+install|apt(-get)?\s+install|yum\s+install|brew\s+install|" +
            @"cargo\s+install|go\s+install|conda\s+install|poetry\s+install|git\s+config\s+--global|" +
            @"setx\b|systemctl\b|service\s+\w+\s+(start|stop|restart)|docker\b|kubectl\b|" +
            @"curl[^\n]*\|\s*(ba)?sh|iwr[^\n]*\|\s*iex)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Windows 与 POSIX 两套「永不作为任务目录」的系统前缀。
        private static readonly string[] WindowsSystemPrefixes =
        {
            @"C:\Windows", @"C:\Program Files", @"C:\Program Files (x86)", @"C:\ProgramData", @"C:\$Recycle.Bin"
        };
        private static readonly string[] PosixSystemPrefixes =
        {
            "/etc", "/usr", "/bin", "/sbin", "/sys", "/proc", "/boot", "/dev", "/root"
        };
        private static readonly string[] SensitiveSegments =
        {
            ".ssh", ".aws", ".gnupg", ".git-credentials", "credentials", "id_rsa", "id_ed25519"
        };

        /// <summary>按工具与参数给出判定；调用方只需执行 Decision。</summary>
        public static PermissionVerdict Evaluate(string tool, IDictionary<string, object?>? args,
            string missionRoot, string? shellCwd = null, string? shellName = null)
        {
            tool = tool ?? "";
            var ctx = new PathContext(missionRoot, shellCwd, shellName);

            if (tool is "ask_user" or "todos_add" or "todos_complete" or "todos_get_remaining"
                or "todos_get_all" or "todos_remove" or "wait_background" or "cancel_background")
                return Verdict(PermissionDecision.Allow, PermissionCategory.Mission, CoreText.T("core.reasonInternalTool"));

            if (tool == "fetch")
            {
                var url = CollectStrings(args).FirstOrDefault(s => s.StartsWith("http", StringComparison.OrdinalIgnoreCase)) ?? "";
                var origin = Origin(url);
                return Verdict(PermissionDecision.Ask, PermissionCategory.External,
                    CoreText.T("core.reasonNetwork"), origin.Length > 0 ? "fetch:" + origin : "fetch:*");
            }

            if (tool.StartsWith("file_access_", StringComparison.OrdinalIgnoreCase))
                return EvaluateFile(tool, args, ctx);

            if (tool is "run_command" or "run_command_background")
                return EvaluateCommand(args, ctx);

            return Verdict(PermissionDecision.Ask, PermissionCategory.External, CoreText.T("core.reasonUnknownTool"), "tool:" + tool);
        }

        private static PermissionVerdict EvaluateFile(string tool, IDictionary<string, object?>? args, PathContext ctx)
        {
            // 只把「路径参数」当路径：content 正文中出现 URL/反斜杠不能误判为越界。
            var paths = CollectNamedStrings(args)
                .Where(kv => IsPathKey(kv.Key) ||
                             (kv.Value.Length < 300 && !kv.Value.Contains('\n') &&
                              (kv.Value.Contains('/') || kv.Value.Contains('\\'))))
                .Select(kv => kv.Value)
                .ToList();
            if (paths.Count == 0)
                return Verdict(PermissionDecision.Allow, PermissionCategory.Mission, CoreText.T("core.reasonNoPath"));

            foreach (var raw in paths)
            {
                var normalized = ctx.Normalize(raw);
                if (IsSystemPath(normalized))
                    return Verdict(PermissionDecision.Deny, PermissionCategory.System, CoreText.T("core.reasonSystemDenied") + ": " + raw);
                if (IsSensitive(normalized))
                    return Verdict(PermissionDecision.Ask, PermissionCategory.Sensitive, CoreText.T("core.reasonCredential") + ": " + raw);
                if (!IsInside(normalized, ctx.Root))
                    return Verdict(PermissionDecision.Ask, PermissionCategory.External, CoreText.T("core.reasonOutsideMission") + ": " + raw,
                        "file:" + normalized);
            }
            return Verdict(PermissionDecision.Allow, PermissionCategory.Mission, CoreText.T("core.reasonInMission"));
        }

        private static PermissionVerdict EvaluateCommand(IDictionary<string, object?>? args, PathContext ctx)
        {
            var cmd = CollectStrings(args).FirstOrDefault(s => s.Length > 0) ?? "";
            if (SystemCommandPattern.IsMatch(cmd))
                return Verdict(PermissionDecision.Deny, PermissionCategory.System, CoreText.T("core.reasonSystemOp"));
            if (EnvironmentCommandPattern.IsMatch(cmd))
                return Verdict(PermissionDecision.Ask, PermissionCategory.Environment, CoreText.T("core.reasonEnvOp"));

            var analysis = ShellSyntax.Analyze(cmd, ShellSyntax.Flavor(ctx.ShellName));
            if (analysis.HasEval)
                return Verdict(PermissionDecision.Ask, PermissionCategory.External, CoreText.T("core.reasonEval"));

            // cd 后的相对路径以新目录为基准；cd 目标本身必须在任务目录内。
            string? relativeBase = null;
            if (!string.IsNullOrEmpty(analysis.CdTarget))
            {
                var cd = ctx.Normalize(analysis.CdTarget!);
                if (IsSystemPath(cd))
                    return Verdict(PermissionDecision.Deny, PermissionCategory.System, CoreText.T("core.reasonCdSystem") + ": " + analysis.CdTarget);
                if (!IsInside(cd, ctx.Root))
                    return Verdict(PermissionDecision.Ask, PermissionCategory.External, CoreText.T("core.reasonCdOutside") + ": " + analysis.CdTarget,
                        "shell:" + cmd);
                relativeBase = cd;
            }

            foreach (var token in analysis.Tokens)
            {
                var text = token.Text;
                if (IsSeparatorText(text) || text.StartsWith("-", StringComparison.Ordinal) ||
                    text.Contains("://", StringComparison.Ordinal)) continue;
                if (token.Dynamic)
                {
                    if (analysis.HasDynamicPathOperand || LooksPathLike(text))
                        return Verdict(PermissionDecision.Ask, PermissionCategory.External,
                            CoreText.T("core.reasonDynamicPath") + ": " + cmd);
                    continue; // 非路径位置的变量（如 echo $X）不产生新能力面
                }
                var normalized = ctx.Normalize(text, relativeBase);
                if (IsSystemPath(normalized))
                    return Verdict(PermissionDecision.Deny, PermissionCategory.System, CoreText.T("core.reasonSystemDenied") + ": " + text);
                if (IsSensitive(normalized))
                    return Verdict(PermissionDecision.Ask, PermissionCategory.Sensitive, CoreText.T("core.reasonCredential") + ": " + text);
                if (!IsInside(normalized, ctx.Root))
                    return Verdict(PermissionDecision.Ask, PermissionCategory.External, CoreText.T("core.reasonCmdOutside") + ": " + text,
                        "shell:" + cmd);
            }
            if (analysis.HasDynamicPathOperand)
                return Verdict(PermissionDecision.Ask, PermissionCategory.External, CoreText.T("core.reasonCmdDynamic") + ": " + cmd);
            return Verdict(PermissionDecision.Allow, PermissionCategory.Mission, CoreText.T("core.reasonCmdInMission"));
        }

        private static bool IsSeparatorText(string text)
            => text.Length == 1 && "&|;<>()".Contains(text[0]);

        private static bool LooksPathLike(string text)
            => text.Length > 0 && (text.Contains('/') || text.Contains('\\') ||
                                   text[0] == '~' || text[0] == '.');

        private static bool IsPathKey(string key)
            => key.Contains("path", StringComparison.OrdinalIgnoreCase)
               || key.Contains("file", StringComparison.OrdinalIgnoreCase)
               || key.Contains("dir", StringComparison.OrdinalIgnoreCase)
               || key.Contains("target", StringComparison.OrdinalIgnoreCase)
               || key.Contains("source", StringComparison.OrdinalIgnoreCase);

        private static IEnumerable<KeyValuePair<string, string>> CollectNamedStrings(IDictionary<string, object?>? args)
        {
            if (args == null) yield break;
            foreach (var entry in args)
            {
                if (entry.Value is string text && text.Length > 0)
                {
                    yield return new KeyValuePair<string, string>(entry.Key, text);
                    continue;
                }
                if (entry.Value is System.Collections.IEnumerable list and not string)
                    foreach (var item in list)
                        if (item is string s && s.Length > 0)
                            yield return new KeyValuePair<string, string>(entry.Key, s);
            }
        }

        private static IEnumerable<string> CollectStrings(IDictionary<string, object?>? args)
            => CollectNamedStrings(args).Select(kv => kv.Value);

        private static bool IsSystemPath(string path)
        {
            if (Path.IsPathRooted(path) || path.Contains(':'))
            {
                if (WindowsSystemPrefixes.Any(prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
            if (path.StartsWith('/'))
            {
                var posix = path.Replace('\\', '/');
                if (PosixSystemPrefixes.Any(prefix =>
                        posix.Equals(prefix, StringComparison.Ordinal) ||
                        posix.StartsWith(prefix + "/", StringComparison.Ordinal)))
                    return true;
                // POSIX 形态的用户凭据（/home/<user>/.ssh、~/.aws 展开前的绝对路径）一律禁止。
                if (IsSensitive(posix)) return true;
            }
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home) &&
                path.StartsWith(home, StringComparison.OrdinalIgnoreCase) &&
                IsSensitive(path.Substring(home.Length)))
                return true;
            return false;
        }

        private static bool IsSensitive(string path)
        {
            // 用户目录本身不敏感，但其中的 .ssh/.aws 等子目录敏感。
            var segments = path.Split('\\', '/').Where(s => s.Length > 0).ToArray();
            return segments.Any(s => SensitiveSegments.Contains(s, StringComparer.OrdinalIgnoreCase)
                                     || s.StartsWith(".env", StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsInside(string path, string root)
        {
            try
            {
                if (path.StartsWith(root, PathComparison)) return true;
                // root 本身以分隔符结尾；Windows 盘符大小写差异由 PathComparison 处理。
                return path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar), PathComparison) &&
                       (path.Length == root.TrimEnd(Path.DirectorySeparatorChar).Length ||
                        path[root.TrimEnd(Path.DirectorySeparatorChar).Length] == Path.DirectorySeparatorChar);
            }
            catch { return false; }
        }

        private static string Origin(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return "";
            return u.Scheme + "://" + u.Authority;
        }

        private static StringComparison PathComparison =>
            OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        private static PermissionVerdict Verdict(PermissionDecision decision, PermissionCategory category, string reason, string ruleKey = "")
            => new() { Decision = decision, Category = category, Reason = reason, RuleKey = ruleKey };

        /// <summary>
        /// 把 Windows / Git Bash (/d/...) / WSL (/mnt/d/...) / ~ / 相对路径统一成可比较形式。
        /// 相对路径按任务目录解析（而不是进程 CWD）；POSIX 盘符路径还原成 Windows 路径；
        /// 无法还原的 POSIX 路径保留原样，交给系统前缀判断。
        /// </summary>
        private sealed class PathContext
        {
            public string Root { get; }
            public string? ShellName { get; }
            private readonly string? _shellCwd;

            public PathContext(string missionRoot, string? shellCwd, string? shellName)
            {
                Root = NormalizeRoot(missionRoot);
                _shellCwd = shellCwd;
                ShellName = shellName;
            }

            public string Normalize(string raw, string? relativeBase = null)
            {
                var value = raw.Trim().Trim('"', '\'');
                try { value = Environment.ExpandEnvironmentVariables(value); } catch { }
                if (value.StartsWith('~'))
                {
                    var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    if (!string.IsNullOrEmpty(home))
                        value = home + value.Substring(1).Replace('/', Path.DirectorySeparatorChar);
                }
                if (value.Length == 0) return value;

                // POSIX 绝对/壳形式路径：/mnt/d/xxx（WSL）、/d/xxx（Git Bash）、/mnt/c/Windows。
                if (value.StartsWith('/') && value.Length > 2)
                {
                    var mnt = Regex.Match(value, @"^/mnt/([a-zA-Z])/(.*)$");
                    if (mnt.Success)
                        return mnt.Groups[1].Value.ToUpperInvariant() + @":\" + mnt.Groups[2].Value.Replace('/', '\\');
                    var drive = Regex.Match(value, @"^/([a-zA-Z])/(.*)$");
                    if (drive.Success)
                        return drive.Groups[1].Value.ToUpperInvariant() + @":\" + drive.Groups[2].Value.Replace('/', '\\');

                    // 与 shell 的 cwd 同根：还原成任务目录下的相对路径。
                    if (!string.IsNullOrEmpty(_shellCwd) && _shellCwd.StartsWith('/') &&
                        value.StartsWith(_shellCwd.TrimEnd('/'), StringComparison.Ordinal))
                    {
                        var rel = value.Substring(_shellCwd.TrimEnd('/').Length).TrimStart('/');
                        return Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar));
                    }
                    // 其余 POSIX 路径原样保留，供系统前缀判断。
                    return value;
                }

                try
                {
                    return Path.IsPathRooted(value)
                        ? Path.GetFullPath(value)
                        : Path.GetFullPath(Path.Combine(relativeBase ?? Root, value));
                }
                catch { return value; }
            }

            private static string NormalizeRoot(string path)
            {
                try
                {
                    var full = Path.GetFullPath(path);
                    return full.EndsWith(Path.DirectorySeparatorChar) ? full : full + Path.DirectorySeparatorChar;
                }
                catch { return path; }
            }
        }
    }

    /// <summary>审批请求：带类别与规则键，UI 据此决定是否显示“总是允许”。</summary>
    public sealed class ApprovalRequest
    {
        public string Tool { get; init; } = "";
        public string Description { get; init; } = "";
        public PermissionCategory Category { get; init; }
        public string Reason { get; init; } = "";
        public string RuleKey { get; init; } = "";
        public bool CanAlways => RuleKey.Length > 0 &&
            Category is PermissionCategory.Mission or PermissionCategory.External;
    }
}
