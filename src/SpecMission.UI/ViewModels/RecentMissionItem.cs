namespace SpecMission.UI.ViewModels
{
    /// <summary>最近任务菜单项：显示任务工作区路径 + 完整 id，供用户选择打开。</summary>
    public class RecentMissionItem
    {
        public string Id { get; }
        public string RootPath { get; }
        public string Display { get; }

        public RecentMissionItem(string id, string rootPath)
        {
            Id = id;
            RootPath = rootPath;
            Display = string.IsNullOrEmpty(rootPath) ? id : rootPath;
        }

        public override string ToString() => Display;
    }
}
