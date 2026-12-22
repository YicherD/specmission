using System;
using System.IO;

namespace SpecMission.Core.State
{
    /// <summary>
    /// 文件删除：Windows 优先送回收站（用户可恢复）；非 Windows 或回收站不可用（如 WSL UNC 路径）时
    /// 回退永久删除并告知调用方，避免静默失败。
    /// </summary>
    public static class FileDeletion
    {
        /// <summary>删除文件或目录；返回 true 表示进了回收站，false 表示永久删除。</summary>
        public static bool Delete(string path, bool isDirectory)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    if (isDirectory)
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(
                            path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    else
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                            path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    return true;
                }
                catch
                {
                    // WSL UNC / 网络路径不支持回收站：回退永久删除。
                }
            }
            if (isDirectory) Directory.Delete(path, recursive: true);
            else File.Delete(path);
            return false;
        }
    }
}
