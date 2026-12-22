using System;
using System.IO;

namespace SpecMission.Core.State
{
    /// <summary>
    /// 清理 .NET 单文件应用每次启动解压原生库留下的临时目录（%TEMP%\.net\&lt;AppName&gt;\&lt;随机名&gt;）。
    /// 当前进程的目录正在使用（DLL 被锁定、无法删除），只需按"最后写入时间"清理过期目录。
    /// </summary>
    public static class TempCleanup
    {
        /// <summary>删除 appName 解压目录下，最后写入时间早于 cutoff 的子目录；返回删除的数量。</summary>
        public static int CleanupOldBundles(string appName, TimeSpan olderThan)
            => CleanupOldBundles(appName, olderThan, Path.GetTempPath());

        /// <summary>可注入 tempRoot 的重载，便于测试。</summary>
        public static int CleanupOldBundles(string appName, TimeSpan olderThan, string tempRoot)
        {
            try
            {
                var root = Path.Combine(tempRoot, ".net", appName);
                if (!Directory.Exists(root)) return 0;
                var cutoff = DateTime.UtcNow - olderThan;
                var removed = 0;
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    try
                    {
                        var info = new DirectoryInfo(dir);
                        if (info.LastWriteTimeUtc >= cutoff) continue; // 含当前进程目录，跳过
                        Directory.Delete(dir, recursive: true);
                        removed++;
                    }
                    catch
                    {
                        // 目录被占用或权限不足：跳过，下次再清。
                    }
                }
                return removed;
            }
            catch { return 0; }
        }
    }
}
