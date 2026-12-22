using System.IO;
using Avalonia.Media.Imaging;

namespace SpecMission.UI.ViewModels
{
    /// <summary>输入框待发送的一张图片：保留原始字节供模型发送，并生成缩略图供 UI 显示。</summary>
    public sealed class PendingImage
    {
        public byte[] Data { get; }
        public string MediaType { get; }
        public string Name { get; }
        public Bitmap Thumbnail { get; }

        public PendingImage(byte[] data, string mediaType, string name)
        {
            Data = data;
            MediaType = mediaType;
            Name = name;
            using var stream = new MemoryStream(data);
            Thumbnail = new Bitmap(stream);
        }
    }
}
