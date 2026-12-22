using System.ComponentModel;
using SpecMission.Core.Agent;

namespace SpecMission.UI.ViewModels
{
    /// <summary>后台 shell 任务的 UI 视图：墙钟时间由 VM 的秒级定时器刷新。</summary>
    public class BackgroundJobView : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public BackgroundShellJob Job { get; }

        public BackgroundJobView(BackgroundShellJob job) => Job = job;

        public string Display => Job.Summary + "  ·  " + (Job.IsRunning ? Job.WallSeconds.ToString("0") + "s" : "done");

        private bool _isTailExpanded;
        public bool IsTailExpanded => _isTailExpanded;
        public string TailGlyph => _isTailExpanded ? UiGlyphs.Expanded : UiGlyphs.Collapsed;

        public void SetTailExpanded(bool value)
        {
            if (_isTailExpanded == value) return;
            _isTailExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsTailExpanded)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TailGlyph)));
        }

        public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Display)));
    }
}
