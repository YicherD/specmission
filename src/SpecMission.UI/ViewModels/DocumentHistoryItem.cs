namespace SpecMission.UI.ViewModels
{
    /// <summary>历史下拉中的一项：按路径去重，显示相对当前任务的路径 + 文件名。</summary>
    public class DocumentHistoryItem
    {
        public string FilePath { get; }
        public string Display { get; }

        public DocumentHistoryItem(string filePath, string display)
        {
            FilePath = filePath;
            Display = display;
        }

        public override string ToString() => Display;
    }
}
