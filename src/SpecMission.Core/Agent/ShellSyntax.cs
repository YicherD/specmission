using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SpecMission.Core.Agent
{
    public enum ShellFlavor { Posix, Cmd, PowerShell }

    /// <summary>一个 shell token；Dynamic 表示含运行时才能求值的变量/命令替换。</summary>
    public sealed class ShellToken
    {
        public string Text { get; init; } = "";
        public bool Quoted { get; init; }
        public bool Dynamic { get; init; }
    }

    /// <summary>精简 shell 语法分析结果：只服务于权限判定，不执行命令、不求值动态内容。</summary>
    public sealed class ShellAnalysis
    {
        public List<ShellToken> Tokens { get; } = new();
        public string? CdTarget { get; set; }
        public bool HasEval { get; set; }
        public bool HasDynamicPathOperand { get; set; }
    }

    /// <summary>
    /// 精简版 ShellSyntaxTree：把命令切成 token，识别 cd 与动态构造。
    /// 不做完整 shell 语法树，只覆盖权限判定所需的引号/转义/操作符/变量/替换。
    /// 这是「分层 fail-closed」的基础：解析器把动态部分精确定位，只有它们才需要询问。
    /// </summary>
    public static class ShellSyntax
    {
        private static readonly Regex PosixVariable = new(@"\$(\w+|\{[^}]+\})", RegexOptions.Compiled);
        private static readonly Regex CmdVariable = new(@"%([^%]+)%", RegexOptions.Compiled);
        private static readonly HashSet<string> KnownVariables = new(StringComparer.OrdinalIgnoreCase)
        {
            "HOME", "USERPROFILE", "PWD", "CD", "TEMP", "TMP", "TMPDIR", "APPDATA", "LOCALAPPDATA"
        };
        private static readonly HashSet<string> PathCommands = new(StringComparer.OrdinalIgnoreCase)
        {
            "cat", "ls", "dir", "cp", "mv", "rm", "rmdir", "mkdir", "head", "tail", "less", "more",
            "grep", "rg", "find", "touch", "stat", "sed", "awk", "tee", "cut", "sort", "uniq",
            "Get-Content", "Set-Content", "Add-Content", "Test-Path", "New-Item", "Remove-Item",
            "Copy-Item", "Move-Item", "Get-ChildItem", "python", "python3", "node", "bash", "sh",
            "dotnet", "git", "code", "nano", "vim"
        };

        public static ShellFlavor Flavor(string? shellName)
        {
            if (string.IsNullOrWhiteSpace(shellName)) return ShellFlavor.Posix;
            if (shellName.Contains("cmd", StringComparison.OrdinalIgnoreCase)) return ShellFlavor.Cmd;
            if (shellName.Contains("powershell", StringComparison.OrdinalIgnoreCase) ||
                shellName.Contains("pwsh", StringComparison.OrdinalIgnoreCase)) return ShellFlavor.PowerShell;
            return ShellFlavor.Posix; // bash / sh / dash / zsh / WSL
        }

        public static ShellAnalysis Analyze(string command, ShellFlavor flavor)
        {
            var result = new ShellAnalysis();
            var sb = new StringBuilder();
            var quote = '\0';
            var dynamic = false;
            var hasToken = false;

            void Flush()
            {
                if (!hasToken) return;
                result.Tokens.Add(new ShellToken { Text = sb.ToString(), Quoted = quote != '\0', Dynamic = dynamic });
                sb.Clear();
                dynamic = false;
                hasToken = false;
            }

            // 各 shell 的转义符不同：POSIX=\，PowerShell=`（不是 \），cmd=^（引号内不生效）。
            var escape = flavor switch
            {
                ShellFlavor.Cmd => '^',
                ShellFlavor.PowerShell => '`',
                _ => '\\'
            };
            for (var i = 0; i < command.Length; i++)
            {
                var c = command[i];
                if (quote == '\0')
                {
                    // cmd.exe 只有双引号是引号；单引号是普通字符。
                    if (c == '"' || (c == '\'' && flavor != ShellFlavor.Cmd))
                    {
                        quote = c;
                        hasToken = true;
                        continue;
                    }
                    if (c == '`' && flavor == ShellFlavor.Posix)
                    {
                        dynamic = true;
                        hasToken = true;
                        while (++i < command.Length && command[i] != '`') { }
                        continue;
                    }
                    if (c == escape && i + 1 < command.Length)
                    {
                        sb.Append(command[++i]);
                        hasToken = true;
                        continue;
                    }
                    if (c == '$' && flavor != ShellFlavor.Cmd && HandleVariable(command, ref i, flavor, sb, quote, ref dynamic))
                    {
                        hasToken = true;
                        continue;
                    }
                    if (c == '%' && flavor == ShellFlavor.Cmd && HandleCmdVariable(command, ref i, sb, ref dynamic))
                    {
                        hasToken = true;
                        continue;
                    }
                    if (char.IsWhiteSpace(c))
                    {
                        Flush();
                        continue;
                    }
                    if (IsSeparator(c))
                    {
                        Flush();
                        result.Tokens.Add(new ShellToken { Text = c.ToString() });
                        continue;
                    }
                    sb.Append(c);
                    hasToken = true;
                }
                else
                {
                    if (c == quote) { quote = '\0'; continue; }
                    if (quote == '"')
                    {
                        if (c == '`' && flavor == ShellFlavor.Posix)
                        {
                            dynamic = true;
                            while (++i < command.Length && command[i] != '`') { }
                            continue;
                        }
                        if (c == escape && flavor != ShellFlavor.Cmd && i + 1 < command.Length)
                        {
                            sb.Append(command[++i]);
                            continue;
                        }
                        if (c == '$' && flavor != ShellFlavor.Cmd &&
                            HandleVariable(command, ref i, flavor, sb, quote, ref dynamic))
                            continue;
                        if (c == '%' && flavor == ShellFlavor.Cmd &&
                            HandleCmdVariable(command, ref i, sb, ref dynamic))
                            continue;
                    }
                    sb.Append(c);
                }
            }
            Flush();

            DetectStructure(result);
            return result;
        }

        private static bool HandleVariable(string command, ref int i, ShellFlavor flavor, StringBuilder sb, char quote, ref bool dynamic)
        {
            if (i + 1 < command.Length && command[i + 1] == '(')
            {
                dynamic = true;
                var depth = 0;
                for (; i < command.Length; i++)
                {
                    if (command[i] == '(') depth++;
                    else if (command[i] == ')')
                    {
                        depth--;
                        if (depth == 0) break;
                    }
                }
                return true;
            }
            var match = PosixVariable.Match(command, i);
            if (!match.Success || match.Index != i) return false;
            var name = match.Groups[1].Value.Trim('{', '}');
            if (KnownVariables.Contains(name))
            {
                var value = Environment.GetEnvironmentVariable(name);
                var expansion = string.IsNullOrEmpty(value) ? "" : value.Replace('/', System.IO.Path.DirectorySeparatorChar);
                if (quote == '\'') sb.Append(match.Value);
                else sb.Append(expansion);
            }
            else dynamic = true;
            i = match.Index + match.Length - 1;
            return true;
        }

        private static bool HandleCmdVariable(string command, ref int i, StringBuilder sb, ref bool dynamic)
        {
            var match = CmdVariable.Match(command, i);
            if (!match.Success || match.Index != i) return false;
            var name = match.Groups[1].Value;
            if (KnownVariables.Contains(name)) sb.Append(Environment.GetEnvironmentVariable(name) ?? "");
            else dynamic = true;
            i = match.Index + match.Length - 1;
            return true;
        }

        private static bool IsSeparator(char c) => c is '&' or '|' or ';' or '<' or '>' or '(' or ')';

        private static void DetectStructure(ShellAnalysis result)
        {
            var expectingCd = false;
            var expectingCommand = true;
            string? commandName = null;
            foreach (var token in result.Tokens)
            {
                if (token.Text.Length == 1 && IsSeparator(token.Text[0]))
                { expectingCommand = true; commandName = null; continue; }
                if (token.Text.StartsWith("-", StringComparison.Ordinal)) continue;

                if (expectingCommand)
                {
                    commandName = token.Text;
                    expectingCommand = false;
                    if (token.Text.Equals("eval", StringComparison.OrdinalIgnoreCase) ||
                        token.Text.Equals("Invoke-Expression", StringComparison.OrdinalIgnoreCase))
                        result.HasEval = true;
                    if (token.Text.Equals("cd", StringComparison.OrdinalIgnoreCase) ||
                        token.Text.Equals("chdir", StringComparison.OrdinalIgnoreCase) ||
                        token.Text.Equals("Set-Location", StringComparison.OrdinalIgnoreCase))
                    {
                        expectingCd = true;
                        continue;
                    }
                }

                if (token.Dynamic && (LooksPathLike(token.Text) ||
                    (commandName != null && PathCommands.Contains(commandName))))
                    result.HasDynamicPathOperand = true;

                if (expectingCd)
                {
                    result.CdTarget = token.Text;
                    expectingCd = false;
                }
            }
        }

        private static bool LooksPathLike(string text)
            => text.Length > 0 && (text.Contains('/') || text.Contains('\\') ||
                                   text[0] == '~' || text[0] == '.');
    }
}
