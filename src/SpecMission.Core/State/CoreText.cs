using System;

namespace SpecMission.Core.State
{
    /// <summary>
    /// Core 层文本的本地化桥接。UI 启动时注入翻译函数，Core 只持有 key，避免 Core 依赖 UI。
    /// 未注入时回退到 key 本身（单测/无 UI 场景）。
    /// </summary>
    public static class CoreText
    {
        public static Func<string, string>? Localizer { get; set; }

        public static string T(string key)
            => Localizer?.Invoke(key) ?? key;

        public static string T(string key, params object[] args)
        {
            var raw = Localizer?.Invoke(key) ?? key;
            return args.Length == 0 ? raw : string.Format(raw, args);
        }
    }
}
