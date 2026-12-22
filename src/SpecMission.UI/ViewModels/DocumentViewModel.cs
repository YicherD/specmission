using System;
using System.IO;
using System.Text;
using ReactiveUI;
using SpecMission.Core.State;

namespace SpecMission.UI.ViewModels
{
    /// <summary>
    /// 当前打开的单个文档。根据扩展名决定渲染方式（markdown / code / image / plain text）。
    /// 编辑模式退出时放弃未保存更改；外部变更在非编辑时重载、编辑时标记冲突。
    /// </summary>
    public class DocumentViewModel : ReactiveObject
    {
        private readonly bool _isReadonly;
        private string _title;
        private string _content = "";
        private bool _isModified;
        private bool _isEditMode;
        private bool _hasExternalConflict;
        private bool _isOversized;

        /// <summary>保存完成事件，用于抑制自身写盘触发的文件监控。</summary>
        public event Action? Saved;

        public string FilePath { get; private set; }
        public FileKind Kind { get; }

        /// <summary>重命名后更新路径与标题（文档已重载或内容保持原样）。</summary>
        public void UpdatePath(string newPath)
        {
            FilePath = newPath;
            Title = Path.GetFileName(newPath);
            this.RaisePropertyChanged(nameof(FilePath));
        }

        public DocumentViewModel(string filePath, string title, bool isReadonly)
        {
            FilePath = filePath;
            _isReadonly = isReadonly;
            _title = title;
            Kind = DetectKind(filePath);
            Load();
        }

        private void Load()
        {
            _content = "";
            try
            {
                if (!File.Exists(FilePath))
                {
                    _content = "(file not found)";
                    return;
                }
                if (Kind == FileKind.Image) return;

                _isOversized = FileSizeGuard.IsOversized(FilePath);
                if (_isOversized)
                {
                    using var reader = new StreamReader(FilePath);
                    var buffer = new char[FileSizeGuard.MaxPreviewChars];
                    var read = reader.Read(buffer, 0, buffer.Length);
                    _content = new string(buffer, 0, read) + FileSizeGuard.TruncationMarker;
                }
                else
                {
                    _content = File.ReadAllText(FilePath);
                }
            }
            catch
            {
                _content = "(unreadable)";
            }
        }

        /// <summary>false = 预览（Markdown 渲染 / 代码高亮只读），true = 高亮可编辑。</summary>
        public bool IsEditMode
        {
            get => _isEditMode;
            set
            {
                if (_isEditMode == value) return;
                // 无文档 / 图片 / 只读文件不允许进入编辑模式。
                if (value && !CanEdit) return;
                // 退出编辑模式时放弃未保存的更改。
                if (_isEditMode && !value) Reload();
                this.RaiseAndSetIfChanged(ref _isEditMode, value, nameof(IsEditMode));
            }
        }

        /// <summary>编辑中被外部修改：保留本地内容，目录树标红提示冲突。</summary>
        public bool HasExternalConflict
        {
            get => _hasExternalConflict;
            set => this.RaiseAndSetIfChanged(ref _hasExternalConflict, value, nameof(HasExternalConflict));
        }

        /// <summary>超过 2 MiB 的文件只预览、禁止编辑，防止截断内容被写回。</summary>
        public bool IsOversized => _isOversized;

        public bool CanEdit => !_isOversized && Kind != FileKind.Image && !_isReadonly;
        public bool IsReadonly => _isReadonly;

        /// <summary>从磁盘重新载入，放弃未保存更改。</summary>
        public void Reload()
        {
            var previous = _content;
            Load();
            if (!string.Equals(_content, previous, StringComparison.Ordinal))
                this.RaisePropertyChanged(nameof(Content));
            this.RaisePropertyChanged(nameof(CanEdit));
            this.RaisePropertyChanged(nameof(IsOversized));
            IsModified = false;
            HasExternalConflict = false;
        }

        public string Title
        {
            get => _isModified ? _title + " ●" : _title;
            private set
            {
                var clean = value.TrimEnd(' ', '●').Trim();
                this.RaiseAndSetIfChanged(ref _title, clean, nameof(Title));
            }
        }

        public string Content
        {
            get => _content;
            set
            {
                if (string.Equals(_content, value, StringComparison.Ordinal)) return;
                _content = value;
                this.RaisePropertyChanged(nameof(Content));
                IsModified = true;
            }
        }

        public bool IsModified
        {
            get => _isModified;
            set => this.RaiseAndSetIfChanged(ref _isModified, value, nameof(IsModified));
        }

        public void Save()
        {
            // 只拦截「只读文件」与「截断预览内容」——这两者写回会丢数据。
            // 注意：编辑过程中内容从 <2MiB 增长到 >2MiB 是允许的：此时 _content 是用户编辑出的
            // 完整内容，没有截断标记，必须允许保存，否则会丢失用户改动。
            // CanEdit 只控制「能否进入编辑模式」，不控制编辑会话内的保存。
            if (_isReadonly || FileSizeGuard.IsTruncatedContent(_content)) return;
            File.WriteAllText(FilePath, _content, new UTF8Encoding(false));
            IsModified = false;
            HasExternalConflict = false;
            this.RaisePropertyChanged(nameof(Title));

            // 编辑后内容可能越过 2 MiB：保存完成再同步状态，UI 的 ✎ 随之禁用。
            var wasOversized = _isOversized;
            _isOversized = FileSizeGuard.IsOversized(FilePath);
            if (_isOversized != wasOversized)
            {
                this.RaisePropertyChanged(nameof(IsOversized));
                this.RaisePropertyChanged(nameof(CanEdit));
            }
            Saved?.Invoke();
        }

        private static FileKind DetectKind(string path)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            return ext switch
            {
                ".md" or ".markdown" => FileKind.Markdown,
                ".png" or ".jpg" or ".jpeg" or ".gif" or ".svg" or ".webp" or ".bmp" => FileKind.Image,
                ".xaml" or ".axaml" => FileKind.Xaml,
                ".txt" or ".log" or ".csv" => FileKind.PlainText,
                _ => FileKind.Code
            };
        }
    }

    public enum FileKind
    {
        Markdown,
        Code,
        PlainText,
        Image,
        Xaml
    }
}
