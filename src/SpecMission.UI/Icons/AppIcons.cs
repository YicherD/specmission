using Avalonia.Media;

namespace SpecMission.UI.Icons
{
    /// <summary>
    /// 全界面线性矢量图标注册表：每个操作一个专属图标，不跨操作共用。
    /// 24×24 描边路径，渲染尺寸/线宽由 App.axaml 的全局样式统一管理。
    /// 所有路径包围盒均有非零宽高，避免 Stretch=Uniform 时被压成 0（如纯横线的最小化图标）。
    /// </summary>
    public static class AppIcons
    {
        // 窗口 / 应用
        public const string AppMenuData = "M12 2 21 7v10l-9 5-9-5V7z M9 9h6 M9 12h6 M9 15h4";
        public const string WindowMinimizeData = "M4 11h16v2H4z";
        public const string WindowMaximizeData = "M5 5h14v14H5z";
        public const string WindowRestoreData = "M7 8h10v10H7z M10 5h9v9";
        public const string WindowCloseData = "M5 5l14 14 M19 5 5 19";

        // 任务级操作（与文件夹/文件操作严格区分）
        public const string MissionNewData = "M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18z M12 8v8 M8 12h8";
        public const string MissionCloseData = "M3 5h6l2 2h10v12H3z M10 13l4 4 M14 13l-4 4";
        public const string MissionHistoryData = "M3 6h10 M3 11h7 M3 16h5 M17 12a5 5 0 1 0 0 10 5 5 0 0 0 0-10z M17 14v3l2 1";

        // 文件树按类型
        public const string FolderData = "M3 5h6l2 2h10v12H3z";
        public const string FileData = "M5 2h10l4 4v16H5V2z M15 2v5h4";
        public const string FileCodeData = "M9 8l-4 4 4 4 M15 8l4 4-4 4";
        public const string FileMarkdownData = "M3 17V7l5 6 5-6v10 M18 7v6 M18 16h1";
        public const string FileImageData = "M3 4h18v16H3z M6 16l4-5 3 3 3-4 3 6";
        public const string FileXamlData = "M8 8 4 12l4 4 M16 8l4 4-4 4 M13 6l-2 12";
        public const string FileConfigData = "M8 6c-3 0-3 4 0 4s3 4 0 4 M16 6c3 0 3 4 0 4s-3 4 0 4";
        public const string FileTextData = "M5 6h14 M5 10h14 M5 14h14 M5 18h10";

        // 文件树操作
        public const string NewFolderData = "M3 5h6l2 2h7v12H3z M14 12h5 M16.5 9.5v5";
        public const string NewFileData = "M5 2h10l4 4v16H5V2z M10 12h5 M12.5 9.5v5";
        public const string RefreshTreeData = "M20 12a8 8 0 1 1-2.3-5.7 M20 4v6h-6";

        // 文档操作
        public const string DocumentSaveData = "M4 3h13l3 3v15H4z M8 3v6h8V3 M8 21v-7h8v7";
        public const string DocumentEditData = "M4 20h4l11-11-4-4L4 16v4z M14 6l4 4";
        public const string DocumentHistoryData = "M5 2h10l4 4v16H5V2z M9 13a3 3 0 1 0 0 6 3 3 0 0 0 0-6z M9 14v2l1 1";
        public const string DocumentCloseData = "M5 2h10l4 4v16H5V2z M9 12l5 5 M14 12l-5 5";

        // 会话操作
        public const string SessionNewData = "M4 5h16v11H9l-5 4V5z M12 8v6 M9 11h6";
        public const string SessionArchiveData = "M3 5h18v4H3z M5 9v12h14V9 M10 13h4";
        public const string SessionHistoryData = "M6 5v14 M18 5l-8 7 8 7z";
        public const string AttachImageData = "M9 15l6-6a3 3 0 0 1 4 4l-8 8a5 5 0 0 1-7-7l8-8";

        // 状态栏视图切换
        public const string ViewFilesData = "M4 4v16 M4 8h5 M4 16h5 M11 5h9v6h-9z";
        public const string ViewAgentData = "M6 9h12v9H6z M9 5h6 M12 5v4 M9 13h0.1 M15 13h0.1";

        private static Geometry P(string data) => StreamGeometry.Parse(data);

        public static Geometry AppMenu => P(AppMenuData);
        public static Geometry WindowMinimize => P(WindowMinimizeData);
        public static Geometry WindowMaximize => P(WindowMaximizeData);
        public static Geometry WindowRestore => P(WindowRestoreData);
        public static Geometry WindowClose => P(WindowCloseData);
        public static Geometry MissionNew => P(MissionNewData);
        public static Geometry MissionClose => P(MissionCloseData);
        public static Geometry MissionHistory => P(MissionHistoryData);
        public static Geometry Folder => P(FolderData);
        public static Geometry File => P(FileData);
        public static Geometry FileCode => P(FileCodeData);
        public static Geometry FileMarkdown => P(FileMarkdownData);
        public static Geometry FileImage => P(FileImageData);
        public static Geometry FileXaml => P(FileXamlData);
        public static Geometry FileConfig => P(FileConfigData);
        public static Geometry FileText => P(FileTextData);
        public static Geometry NewFolder => P(NewFolderData);
        public static Geometry NewFile => P(NewFileData);
        public static Geometry RefreshTree => P(RefreshTreeData);
        public static Geometry DocumentSave => P(DocumentSaveData);
        public static Geometry DocumentEdit => P(DocumentEditData);
        public static Geometry DocumentHistory => P(DocumentHistoryData);
        public static Geometry DocumentClose => P(DocumentCloseData);
        public static Geometry SessionNew => P(SessionNewData);
        public static Geometry SessionArchive => P(SessionArchiveData);
        public static Geometry SessionHistory => P(SessionHistoryData);
        public static Geometry AttachImage => P(AttachImageData);
        public static Geometry ViewFiles => P(ViewFilesData);
        public static Geometry ViewAgent => P(ViewAgentData);

        /// <summary>返回图标键（不含 Geometry），便于无 UI 平台的单测验证分类。</summary>
        public static string ForFileKey(string name, bool isDirectory)
        {
            if (isDirectory) return "Folder";
            var ext = System.IO.Path.GetExtension(name).ToLowerInvariant();
            return ext switch
            {
                ".md" or ".markdown" => "FileMarkdown",
                ".cs" or ".py" or ".js" or ".ts" or ".rs" or ".go" or ".java" or ".cpp" or ".c" or ".h"
                    or ".sql" or ".sh" or ".ps1" or ".bat" => "FileCode",
                ".xaml" or ".axaml" => "FileXaml",
                ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".svg" => "FileImage",
                ".json" or ".jsonc" or ".toml" or ".yaml" or ".yml" or ".ini" or ".config" => "FileConfig",
                ".txt" or ".log" or ".csv" => "FileText",
                _ => "File"
            };
        }

        public static Geometry GeometryFor(string key) => key switch
        {
            "Folder" => Folder,
            "FileMarkdown" => FileMarkdown,
            "FileCode" => FileCode,
            "FileXaml" => FileXaml,
            "FileImage" => FileImage,
            "FileConfig" => FileConfig,
            "FileText" => FileText,
            _ => File
        };
    }
}
