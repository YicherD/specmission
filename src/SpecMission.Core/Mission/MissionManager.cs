using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SpecMission.Core.Mission
{
    /// <summary>
    /// Mission 生命周期管理。所有 mission 存 ~/.specmission/missions/。
    /// </summary>
    public class MissionManager
    {
        private readonly string _root;
        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        public MissionManager(string? root = null)
        {
            _root = root ?? GetDefaultRoot();
            Directory.CreateDirectory(Path.Combine(_root, "missions"));
        }

        public string Root => _root;

        public static string GetDefaultRoot()
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, ".specmission");
        }

        /// <summary>
        /// 创建新 mission。workspaceRoot 为用户选择的本地任务根目录；
        /// 工作目录保持原样——不生成任何模板文件或文件夹，全部内容由 AI 在会话中创建。
        /// meta.json 仍保留在 ~/.specmission/missions/&lt;id&gt;/。
        /// </summary>
        public MissionPaths Create(string name, string workspaceRoot)
        {
            // 年月日 + UUID（无连字符 32 位）：既可读又保证唯一，避免同秒/同毫秒碰撞。
            var id = "m-" + DateTime.UtcNow.ToString("yyyyMMdd") + "-" + Guid.NewGuid().ToString("N");
            var displayName = string.IsNullOrWhiteSpace(name) ? id : name;
            var root = Path.GetFullPath(workspaceRoot);
            var paths = new MissionPaths(_root, id, root);
            Directory.CreateDirectory(paths.MetaDir);

            var meta = new MissionMeta
            {
                Id = id,
                Name = displayName,
                RootPath = root,
                CreatedAtUtc = DateTime.UtcNow.ToString("o"),
                UpdatedAtUtc = DateTime.UtcNow.ToString("o"),
                Status = MissionStatus.Draft
            };
            File.WriteAllText(paths.MetaFile, JsonSerializer.Serialize(meta, JsonOpts));
            return paths;
        }

        /// <summary>
        /// 按工作目录查找已有 mission（一个目录只应对应一个 mission id）。
        /// 找不到返回 null。归一只处理大小写/分隔符/尾随符/UNC，不做 POSIX 与 Windows 路径互转。
        /// </summary>
        public MissionPaths? FindByRoot(string workspaceRoot)
        {
            var target = NormalizeRoot(workspaceRoot);
            if (target.Length == 0) return null;
            var dir = Path.Combine(_root, "missions");
            if (!Directory.Exists(dir)) return null;
            foreach (var missionDir in Directory.EnumerateDirectories(dir))
            {
                var file = Path.Combine(missionDir, "meta.json");
                if (!File.Exists(file)) continue;
                try
                {
                    var meta = JsonSerializer.Deserialize<MissionMeta>(File.ReadAllText(file), JsonOpts);
                    if (meta == null || string.IsNullOrWhiteSpace(meta.RootPath)) continue;
                    if (string.Equals(NormalizeRoot(meta.RootPath), target, StringComparison.OrdinalIgnoreCase))
                    {
                        if (string.IsNullOrWhiteSpace(meta.Id)) continue;
                        return new MissionPaths(_root, meta.Id, meta.RootPath);
                    }
                }
                catch { /* 单个 meta 损坏不影响其它 mission */ }
            }
            return null;
        }

        private static string NormalizeRoot(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                var full = Path.GetFullPath(path.Trim());
                // 统一分隔符；UNC 保留但大小写不敏感比较（OrdinalIgnoreCase 在 FindByRoot 里）
                return full.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
                           .TrimEnd(Path.DirectorySeparatorChar);
            }
            catch { return path.Trim().TrimEnd('/', '\\'); }
        }

        /// <summary>根据 id 还原路径；meta.RootPath 为任务文件所在工作区根目录。</summary>
        public MissionPaths GetPaths(string id)
        {
            var meta = LoadMeta(id)
                ?? throw new InvalidOperationException("Mission meta not found: " + id);
            if (string.IsNullOrWhiteSpace(meta.RootPath))
                throw new InvalidOperationException("Mission meta has no RootPath: " + id);
            return new MissionPaths(_root, id, meta.RootPath);
        }

        public void Open(MissionPaths paths, Action<MissionMeta> mutator)
        {
            var meta = File.Exists(paths.MetaFile)
                ? JsonSerializer.Deserialize<MissionMeta>(File.ReadAllText(paths.MetaFile), JsonOpts)!
                : new MissionMeta { Id = paths.Id };
            mutator(meta);
            meta.UpdatedAtUtc = DateTime.UtcNow.ToString("o");
            File.WriteAllText(paths.MetaFile, JsonSerializer.Serialize(meta, JsonOpts));
        }

        private string MetaFile(string missionId) => Path.Combine(_root, "missions", missionId, "meta.json");

        public MissionMeta? LoadMeta(string missionId)
        {
            var file = MetaFile(missionId);
            if (!File.Exists(file)) return null;
            return JsonSerializer.Deserialize<MissionMeta>(File.ReadAllText(file), JsonOpts);
        }

        public void SaveMeta(string missionId, MissionMeta meta)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(MetaFile(missionId))!);
            File.WriteAllText(MetaFile(missionId), JsonSerializer.Serialize(meta, JsonOpts));
        }

        /// <summary>最近 N 个 mission（按 UpdatedAtUtc 倒序）。</summary>
        public List<MissionMeta> GetRecent(int count = 10)
        {
            var dir = Path.Combine(_root, "missions");
            if (!Directory.Exists(dir)) return new List<MissionMeta>();
            var list = Directory.EnumerateDirectories(dir)
                .Select(d =>
                {
                    var file = Path.Combine(d, "meta.json");
                    if (!File.Exists(file)) return null;
                    return JsonSerializer.Deserialize<MissionMeta>(File.ReadAllText(file), JsonOpts);
                })
                .Where(x => x != null && !x.HiddenFromRecent)
                .Cast<MissionMeta>()
                .OrderByDescending(x => x.UpdatedAtUtc)
                .Take(count)
                .ToList();
            return list;
        }

        /// <summary>读取指定任务的最近文档列表（任务级，不再放全局配置）。</summary>
        public List<string> GetRecentFiles(string missionId)
        {
            var file = MetaFile(missionId);
            if (!File.Exists(file)) return new List<string>();
            try
            {
                var meta = JsonSerializer.Deserialize<MissionMeta>(File.ReadAllText(file), JsonOpts);
                return meta?.RecentFiles ?? new List<string>();
            }
            catch { return new List<string>(); }
        }

        /// <summary>设置任务在「最近任务」菜单中的可见性（不删除任务）。</summary>
        public void SetRecentVisibility(string missionId, bool visible)
        {
            var file = MetaFile(missionId);
            if (!File.Exists(file)) return;
            var meta = JsonSerializer.Deserialize<MissionMeta>(File.ReadAllText(file), JsonOpts);
            if (meta == null) return;
            meta.HiddenFromRecent = !visible;
            File.WriteAllText(file, JsonSerializer.Serialize(meta, JsonOpts));
        }

        /// <summary>写回指定任务的最近文档列表（调用方负责去重/排序/上限）。</summary>
        public void SetRecentFiles(string missionId, IEnumerable<string> paths)
        {
            var file = MetaFile(missionId);
            if (!File.Exists(file)) return;
            var meta = JsonSerializer.Deserialize<MissionMeta>(File.ReadAllText(file), JsonOpts);
            if (meta == null) return;
            meta.RecentFiles = paths.ToList();
            meta.UpdatedAtUtc = DateTime.UtcNow.ToString("o");
            File.WriteAllText(file, JsonSerializer.Serialize(meta, JsonOpts));
        }

        /// <summary>导出 mission 为 zip（spec + plan + artifacts + report + state）。</summary>
        public string ExportZip(MissionPaths paths, string destZip)
        {
            var dir = paths.Dir;
            var dest = destZip;
            if (File.Exists(dest)) File.Delete(dest);
            System.IO.Compression.ZipFile.CreateFromDirectory(dir, dest, System.IO.Compression.CompressionLevel.Optimal, includeBaseDirectory: false);
            return dest;
        }

    }
}
