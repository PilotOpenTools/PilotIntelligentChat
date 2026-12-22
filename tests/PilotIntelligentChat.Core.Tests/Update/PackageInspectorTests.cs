// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Xunit;

namespace PilotIntelligentChat.Update.Tests
{
    public class PackageInspectorTests
    {
        private static readonly Version V29 = new Version(2, 9, 0, 0);

        [Fact]
        public void Empty_bridge_is_rejected_before_installing()
        {
            var zip = TestData.ModuleZip(V29, extra: new Dictionary<string, byte[]> { ["bridge/nic-bridge.exe"] = Array.Empty<byte>() });
            Assert.Contains("nic-bridge.exe", Assert.Throws<InvalidDataException>(() => Inspect(zip, V29)).Message);
        }

        private static PackageInfo Inspect(byte[] zip, Version expected = null, TempDir dir = null)
        {
            var own = dir == null;
            dir = dir ?? new TempDir();
            try
            {
                return PackageInspector.Inspect(zip, "PilotIntelligentChat.zip", expected, dir.Combine("tmp"));
            }
            finally
            {
                if (own)
                    dir.Dispose();
            }
        }

        [Fact]
        public void Accepts_a_real_module_zip_and_keeps_the_original_bytes()
        {
            var zip = TestData.ModuleZip(V29);
            var info = Inspect(zip, V29);

            Assert.Same(zip, info.Zip);
            Assert.Equal(FileUtil.Sha256Hex(zip), info.Sha256);
            Assert.Equal(0, ModuleVersion.Compare(info.Version, V29));
            AssertProduct("PilotIntelligentChat", info.Product);
            Assert.Equal(8, info.Entries);
            Assert.True(info.UnpackedBytes > 0);
        }

        [Fact]
        public void Reads_version_of_a_four_part_assembly()
        {
            var info = Inspect(TestData.ModuleZip(new Version(2, 8, 1, 6)));
            Assert.Equal("2.8.1.6", ModuleVersion.Display(info.Version));
        }

        [Fact]
        public void Leaves_no_temporary_dll_behind()
        {
            using (var dir = new TempDir())
            {
                Inspect(TestData.ModuleZip(V29), V29, dir);
                Assert.Empty(Directory.GetFiles(dir.Combine("tmp")));
            }
        }

        [Fact]
        public void Version_in_dll_must_match_the_release_tag()
        {
            var ex = Assert.Throws<InvalidDataException>(() => Inspect(TestData.ModuleZip(new Version(2, 8, 1, 0)), V29));
            Assert.Contains("обещает", ex.Message);
        }

        [Fact]
        public void Three_part_tag_matches_four_part_assembly()
        {
            Inspect(TestData.ModuleZip(new Version(2, 9, 0, 0)), new Version(2, 9, 0));
        }

        /// <summary>
        /// В Linux продукт читается из атрибута сборки, в Windows - из Win32-ресурса версии, а собранная на лету тестовая сборка
        /// ресурса не имеет. Настоящий архив с ресурсом в Windows проверяет <see cref="RealReleaseArchiveTests"/>.
        /// </summary>
        private static void AssertProduct(string expected, string actual)
        {
            if (!OperatingSystem.IsWindows())
                Assert.Equal(expected, actual);
        }

        [Fact]
        public void Foreign_product_is_refused()
        {
            if (OperatingSystem.IsWindows())
                return; // см. AssertProduct

            var zip = TestData.ModuleZip(V29, product: "SomethingElse");
            var ex = Assert.Throws<InvalidDataException>(() => Inspect(zip, V29));
            Assert.Contains("SomethingElse", ex.Message);
        }

        [Fact]
        public void Product_missing_is_tolerated()
        {
            var zip = TestData.ModuleZip(V29, product: null);
            Assert.Null(Inspect(zip, V29).Product);
        }

        [Fact]
        public void Foreign_assembly_name_is_refused()
        {
            var zip = TestData.Zip(new Dictionary<string, byte[]> { ["PilotIntelligentChat.ext2.dll"] = TestData.ModuleDll(V29, assemblyName: "Other.ext2") });
            var ex = Assert.Throws<InvalidDataException>(() => Inspect(zip, V29));
            Assert.Contains("Other.ext2", ex.Message);
        }

        [Fact]
        public void Main_dll_that_is_not_dotnet_is_refused()
        {
            var zip = TestData.Zip(new Dictionary<string, byte[]> { ["PilotIntelligentChat.ext2.dll"] = Encoding.UTF8.GetBytes("MZ not really") });
            Assert.Throws<InvalidDataException>(() => Inspect(zip, V29));
        }

        [Fact]
        public void Main_dll_must_be_in_the_root()
        {
            var zip = TestData.Zip(new Dictionary<string, byte[]> { ["PilotIntelligentChat/PilotIntelligentChat.ext2.dll"] = TestData.ModuleDll(V29) });
            var ex = Assert.Throws<InvalidDataException>(() => Inspect(zip, V29));
            Assert.Contains("В корне", ex.Message);
        }

        [Fact]
        public void Pdb_files_are_refused()
        {
            var zip = TestData.ModuleZip(V29, extra: new Dictionary<string, byte[]> { ["PilotIntelligentChat.ext2.pdb"] = new byte[] { 1 } });
            Assert.Throws<InvalidDataException>(() => Inspect(zip, V29));
        }

        [Fact]
        public void Not_a_zip_is_refused()
        {
            Assert.Throws<InvalidDataException>(() => Inspect(Encoding.UTF8.GetBytes("<html>login</html>")));
        }

        [Fact]
        public void Empty_file_is_refused()
        {
            Assert.Throws<InvalidDataException>(() => Inspect(new byte[0]));
            Assert.Throws<InvalidDataException>(() => Inspect(null));
        }

        [Theory]
        [InlineData("../evil.dll")]
        [InlineData("..\\evil.dll")]
        [InlineData("a/../../evil.dll")]
        [InlineData("/etc/passwd")]
        [InlineData("\\windows\\evil.dll")]
        [InlineData("C:\\evil.dll")]
        [InlineData("C:evil.dll")]
        [InlineData("a/./b.dll")]
        [InlineData("a//b.dll")]
        [InlineData("CON")]
        [InlineData("con.txt")]
        [InlineData("dir/NUL.dll")]
        [InlineData("COM1.dll")]
        [InlineData("trailing.")]
        [InlineData("trailing ")]
        [InlineData("a/b?.dll")]
        [InlineData("a|b.dll")]
        [InlineData("file.dll:stream")]
        public void Dangerous_entry_names_are_refused(string name)
        {
            var zip = TestData.ModuleZip(V29, extra: new Dictionary<string, byte[]> { [name] = new byte[] { 1 } });
            Assert.Throws<InvalidDataException>(() => Inspect(zip, V29));
        }

        [Theory]
        [InlineData("x64\\SQLite.Interop.dll", "x64/SQLite.Interop.dll")]
        [InlineData("x86/SQLite.Interop.dll", "x86/SQLite.Interop.dll")]
        [InlineData("a.b.c.dll", "a.b.c.dll")]
        [InlineData("Ascon.Pilot.SDK.dll", "Ascon.Pilot.SDK.dll")]
        [InlineData("Resources/ru/Strings.resources.dll", "Resources/ru/Strings.resources.dll")]
        public void Safe_names_are_normalized(string name, string expected)
        {
            Assert.Equal(expected, PackageInspector.SafeRelativePath(name));
        }

        [Theory]
        [InlineData("x64/")]
        [InlineData("x64\\")]
        public void Directory_entries_are_skipped(string name)
        {
            Assert.Null(PackageInspector.SafeRelativePath(name));
        }

        [Fact]
        public void Empty_entry_name_is_refused()
        {
            Assert.Throws<InvalidDataException>(() => PackageInspector.SafeRelativePath(""));
            Assert.Throws<InvalidDataException>(() => PackageInspector.SafeRelativePath(null));
        }

        [Fact]
        public void Powershell_backslash_entries_are_accepted_like_in_real_releases()
        {
            // TestData.ModuleZip содержит запись "x64\SQLite.Interop.dll" - так Compress-Archive из Windows PowerShell 5.1 пишет подпапки
            var info = Inspect(TestData.ModuleZip(V29), V29);
            Assert.Equal(8, info.Entries);
        }

        [Fact]
        public void Two_entries_with_one_name_differing_in_case_or_slash_are_refused()
        {
            using (var stream = new MemoryStream())
            {
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
                {
                    foreach (var name in new[] { "PilotIntelligentChat.ext2.dll", "x64/a.dll", "X64\\A.DLL" })
                        using (var entry = archive.CreateEntry(name).Open())
                        {
                            var data = name.StartsWith("Pilot") ? TestData.ModuleDll(V29) : new byte[] { 1 };
                            entry.Write(data, 0, data.Length);
                        }
                }
                Assert.Throws<InvalidDataException>(() => Inspect(stream.ToArray(), V29));
            }
        }

        [Fact]
        public void Too_many_entries_are_refused()
        {
            var entries = new Dictionary<string, byte[]> { ["PilotIntelligentChat.ext2.dll"] = TestData.ModuleDll(V29) };
            for (var i = 0; i < PackageInspector.MaxEntries; i++)
                entries["f" + i + ".txt"] = new byte[] { 1 };
            Assert.Throws<InvalidDataException>(() => Inspect(TestData.Zip(entries), V29));
        }

        [Fact]
        public void Archive_that_unpacks_to_too_much_is_refused()
        {
            // 3 записи по 100 МБ нулей сжимаются в мегабайты: проверяется заявленный распакованный размер
            var entries = new Dictionary<string, byte[]> { ["PilotIntelligentChat.ext2.dll"] = TestData.ModuleDll(V29) };
            var block = new byte[100 * 1024 * 1024];
            for (var i = 0; i < 3; i++)
                entries["blob" + i + ".bin"] = block;
            var zip = TestData.Zip(entries);
            Assert.True(zip.Length < ReleaseParser.MaxAssetBytes);
            var ex = Assert.Throws<InvalidDataException>(() => Inspect(zip, V29));
            Assert.Contains("распаковывается", ex.Message);
        }

        [Fact]
        public void Single_huge_entry_is_refused()
        {
            var entries = new Dictionary<string, byte[]>
            {
                ["PilotIntelligentChat.ext2.dll"] = TestData.ModuleDll(V29),
                ["huge.bin"] = new byte[(int)(PackageInspector.MaxEntryBytes + 1)],
            };
            Assert.Throws<InvalidDataException>(() => Inspect(TestData.Zip(entries), V29));
        }
    }
}
