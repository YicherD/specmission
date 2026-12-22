namespace SpecMission.UI.ViewModels
{
    /// <summary>Provider/Model 组合下拉项；显示文本与 ACP 模型标识统一为 "Provider/Model"。</summary>
    public sealed record ProviderModelOption(string Provider, string Model)
    {
        public string Display => Provider + "/" + Model;
        public override string ToString() => Display;
    }
}
