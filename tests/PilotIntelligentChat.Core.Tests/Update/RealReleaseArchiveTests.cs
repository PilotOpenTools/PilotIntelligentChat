// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.IO;
using Xunit;

namespace PilotIntelligentChat.Update.Tests
{
    /// <summary>Тест включается, только если задан <c>PILOTINTELLIGENTCHAT_RELEASE_ZIP</c> (CI и release.yml указывают на свежесобранный архив).</summary>
    public sealed class RealZipFactAttribute : FactAttribute
    {
        public const string ZipVariable = "PILOTINTELLIGENTCHAT_RELEASE_ZIP";
        public const string VersionVariable = "PILOTINTELLIGENTCHAT_RELEASE_VERSION";

        public RealZipFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(ZipVariable)))
                Skip = $"Нет переменной {ZipVariable}: проверяется только в CI, где собирается artifacts/PilotIntelligentChat.zip.";
        }
    }

    public class RealReleaseArchiveTests
    {
        /// <summary>
        /// Архив, собранный скриптом <c>tools/pack-release.ps1</c>, проходит
        /// ту же проверку, что и скачанный релиз. Если этот тест красный, обновление из такого релиза откажется его ставить:
        /// не тот продукт в сборке, пропали главная dll или версия, попали .pdb.
        /// </summary>
        [RealZipFact]
        public void Built_release_zip_passes_the_updaters_own_inspection()
        {
            var path = Environment.GetEnvironmentVariable(RealZipFactAttribute.ZipVariable);
            Version expected = null;
            var tag = Environment.GetEnvironmentVariable(RealZipFactAttribute.VersionVariable);
            if (!string.IsNullOrEmpty(tag))
                Assert.True(ModuleVersion.TryParse(tag, out expected), $"{RealZipFactAttribute.VersionVariable}={tag} не версия");

            var bytes = File.ReadAllBytes(path);
            using (var dir = new TempDir())
            {
                var info = PackageInspector.Inspect(bytes, "PilotIntelligentChat.zip", expected, dir.Combine("tmp"));

                Assert.Equal("PilotIntelligentChat", info.Product);
                Assert.True(bytes.LongLength < ReleaseParser.MaxAssetBytes, "архив больше допустимого размера файла релиза");
                Assert.True(info.Entries > 1);
            }
        }
    }
}
