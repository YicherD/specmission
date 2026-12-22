using Avalonia;
using Avalonia.Media;
using SpecMission.UI.Icons;
using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;

namespace SpecMission.UI.ViewModels
{
    /// <summary>文件树节点：目录可展开，文件点击后在 Tab 中打开。</summary>
    public class FileTreeNode : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        private bool _isActive;
        private bool _isDirty;
        private bool _hasConflict;
        private bool _containsActive;
        private bool _isExpanded;
        private string _name = "";
        private bool _isRenaming;

        private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".svn", ".hg", ".vs", ".idea", "node_modules", "bin", "obj"
        };

        public string Name
        {
            get => _name;
            set
            {
                if (_name == value) return;
                _name = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
            }
        }
        public string FullPath { get; }
        public bool IsDirectory { get; }

        /// <summary>内联重命名中：模板据此切换 TextBlock / TextBox。</summary>
        public bool IsRenaming
        {
            get => _isRenaming;
            set
            {
                if (_isRenaming == value) return;
                _isRenaming = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRenaming)));
            }
        }
        /// <summary>按文件类型的矢量图标（Zed 式）；目录与各类文件一眼可区分。</summary>
        public Geometry IconGeometry => AppIcons.GeometryFor(AppIcons.ForFileKey(Name, IsDirectory));
        public ObservableCollection<FileTreeNode> Children { get; } = new();

        /// <summary>双向绑定到 TreeViewItem.IsExpanded，因此折叠父目录里的子目录也能恢复展开状态。</summary>
        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (_isExpanded == value) return;
                _isExpanded = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
            }
        }

        /// <summary>从当前主题资源取色，避免硬编码颜色在亮色主题下看不清。</summary>
        private static Brush ThemeBrush(string key, string fallback)
        {
            var app = Application.Current;
            if (app != null && app.TryGetResource(key, app.ActualThemeVariant, out var value) && value is Brush brush)
                return brush;
            return new SolidColorBrush(Color.Parse(fallback));
        }

        /// <summary>当前文件蓝 / 未保存橘 / 冲突红 / 祖先目录浅蓝 / 普通文字，均随主题切换。</summary>
        public Brush TextBrush
        {
            get
            {
                if (_hasConflict) return ThemeBrush("TreeConflict", "#E57373");
                if (_isActive && _isDirty) return ThemeBrush("TreeDirty", "#FFB74D");
                if (_isActive) return ThemeBrush("TreeActive", "#4FC3F7");
                if (_containsActive) return ThemeBrush("TreeAncestor", "#90CAF9");
                return ThemeBrush("TreeText", "#CCCCCC");
            }
        }

        /// <summary>主题切换后由外部调用，强制刷新文字画刷绑定。</summary>
        public void RefreshTheme() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TextBrush)));

        public void SetState(bool isActive, bool isDirty, bool hasConflict, bool containsActive)
        {
            if (_isActive == isActive && _isDirty == isDirty && _hasConflict == hasConflict && _containsActive == containsActive) return;
            _isActive = isActive;
            _isDirty = isDirty;
            _hasConflict = hasConflict;
            _containsActive = containsActive;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TextBrush)));
        }

        public FileTreeNode(string name, string fullPath, bool isDirectory)
        {
            _name = name;
            FullPath = fullPath;
            IsDirectory = isDirectory;
        }

        /// <summary>递归扫描目录，目录在前、文件在后，各自按名称排序。</summary>
        public static FileTreeNode? Build(string path)
        {
            if (!Directory.Exists(path) && !File.Exists(path)) return null;
            var isDir = Directory.Exists(path);
            var name = isDir ? Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar)) : Path.GetFileName(path);
            var node = new FileTreeNode(name, path, isDir);
            if (isDir)
            {
                foreach (var dir in Directory.EnumerateDirectories(path)
                             .Where(x => !Ignored.Contains(Path.GetFileName(x)))
                             .OrderBy(x => x))
                {
                    var child = Build(dir);
                    if (child != null) node.Children.Add(child);
                }
                foreach (var file in Directory.EnumerateFiles(path)
                             .Where(x => !Ignored.Contains(Path.GetFileName(x)))
                             .OrderBy(x => x))
                {
                    var child = Build(file);
                    if (child != null) node.Children.Add(child);
                }
            }
            return node;
        }
    }
}
