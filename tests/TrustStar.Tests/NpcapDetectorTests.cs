using System;
using System.IO;
using TrustStar.Services.Capture;
using Xunit;

namespace TrustStar.Tests
{
    public sealed class NpcapDetectorTests
    {
        [Fact]
        public void IsInstalled_ReturnsTrueOnlyWhenWpcapDllExists()
        {
            string root = Path.Combine(Path.GetTempPath(), "TrustStarNpcapTests_" + Guid.NewGuid().ToString("N"));
            try
            {
                Assert.False(NpcapDetector.IsInstalled(root));

                string npcapDir = Path.Combine(root, "Npcap");
                Directory.CreateDirectory(npcapDir);
                Assert.False(NpcapDetector.IsInstalled(root));

                File.WriteAllBytes(Path.Combine(npcapDir, "wpcap.dll"), new byte[] { 0 });
                Assert.True(NpcapDetector.IsInstalled(root));
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void IsInstalled_InvalidSystemDirectory_ReturnsFalse(string? systemDirectory)
        {
            Assert.False(NpcapDetector.IsInstalled(systemDirectory));
        }
    }
}
