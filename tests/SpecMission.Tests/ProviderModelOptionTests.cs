using SpecMission.UI.ViewModels;
using Xunit;

namespace SpecMission.Tests
{
    public class ProviderModelOptionTests
    {
        [Fact]
        public void DisplayAndToStringUseProviderSlashModel()
        {
            var option = new ProviderModelOption("Z-AI", "glm-4.7-flash");
            Assert.Equal("Z-AI/glm-4.7-flash", option.Display);
            Assert.Equal("Z-AI/glm-4.7-flash", option.ToString());

            // Ollama 模型名含冒号也不影响显示格式
            var withColon = new ProviderModelOption("Ollama", "qwen2.5:7b");
            Assert.Equal("Ollama/qwen2.5:7b", withColon.Display);
        }
    }
}
