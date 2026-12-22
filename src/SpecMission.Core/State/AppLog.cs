using System;
using System.IO;
using System.Text;

namespace SpecMission.Core.State
{
    /// <summary>
    /// 轻量排障日志（与 config.json 同目录的 debug.log）。
    /// 会话 JSON 记录最终状态，这里记录过程：命令、退出码、审批决策、快照、错误。
    /// 超过 512KB 时轮转到 debug.1.log，避免无限增长。
    /// </summary>
    public static class AppLog
    {
        private const long MaxBytes = 512 * 1024;
        private static readonly object Lock = new();

        public static void Write(string message)
        {
            try
            {
                lock (Lock)
                {
                    var path = AppSettings.LogPath;
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
                    {
                        File.Move(path, path + ".1", overwrite: true);
                    }
                    var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message + Environment.NewLine;
                    File.AppendAllText(path, line, new UTF8Encoding(false));
                }
            }
            catch
            {
                // 日志失败不影响主流程。
            }
        }
    }
}
