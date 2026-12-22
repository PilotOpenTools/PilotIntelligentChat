// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace PilotIntelligentChat.Update.Tests
{
    public class InstallLocatorTests
    {
        private static readonly string Id = "0d0d8b1a-6f2c-4f55-9a43-3c5a1c0e7a11";

        private static InstallInfo Classify(string path, bool debug = false, params string[] reparse)
        {
            // Path.GetDirectoryName в Windows приводит разделители к «\\», поэтому пути сравниваются без учёта вида разделителя
            string Key(string value) => value.Replace('\\', '/').TrimEnd('/');
            var set = new HashSet<string>((reparse ?? new string[0]).Select(Key), StringComparer.OrdinalIgnoreCase);
            return InstallLocator.Classify(path, debug, p => set.Contains(Key(p)));
        }

        [Fact]
        public void Server_module_is_recognized_by_plugins_folder_and_file_id()
        {
            var path = Path.Combine("/", "u", "ASCON", "Pilot-ICE Enterprise", "Databases", "{db}", "26.20", "Plugins", Id, "PilotIntelligentChat.ext2.dll");
            var info = Classify(path);
            Assert.Equal(InstallKind.Server, info.Kind);
            Assert.Equal(Guid.Parse(Id), info.FileId);
            Assert.Equal(Path.GetDirectoryName(path), info.Directory);
        }

        [Fact]
        public void Guid_folder_outside_plugins_is_not_a_server_module()
        {
            var path = Path.Combine("/", "u", "Other", Id, "PilotIntelligentChat.ext2.dll");
            Assert.Equal(InstallKind.Unknown, Classify(path).Kind);
        }

        [Fact]
        public void Standalone_in_development()
        {
            var path = Path.Combine("/", "u", "ASCON", "Pilot-ICE Enterprise", "Development", "PilotIntelligentChat", "PilotIntelligentChat.ext2.dll");
            Assert.Equal(InstallKind.Standalone, Classify(path).Kind);
        }

        [Fact]
        public void Standalone_in_a_nested_folder_of_development()
        {
            var path = Path.Combine("/", "u", "ASCON", "Pilot-ICE Enterprise", "Development", "Tools", "PilotIntelligentChat", "PilotIntelligentChat.ext2.dll");
            Assert.Equal(InstallKind.Standalone, Classify(path).Kind);
        }

        [Fact]
        public void Development_name_is_case_insensitive()
        {
            var path = Path.Combine("/", "u", "development", "PilotIntelligentChat", "PilotIntelligentChat.ext2.dll");
            Assert.Equal(InstallKind.Standalone, Classify(path).Kind);
        }

        [Fact]
        public void Junction_to_the_launcher_store_is_a_link()
        {
            var folder = Path.Combine("/", "u", "ASCON", "Pilot-ICE Enterprise", "Development", "PilotIntelligentChat");
            Assert.Equal(InstallKind.Link, Classify(Path.Combine(folder, "PilotIntelligentChat.ext2.dll"), false, folder).Kind);
        }

        [Fact]
        public void Junction_higher_up_is_also_a_link()
        {
            var tools = Path.Combine("/", "u", "Development", "Tools");
            var path = Path.Combine(tools, "PilotIntelligentChat", "PilotIntelligentChat.ext2.dll");
            Assert.Equal(InstallKind.Link, Classify(path, false, tools).Kind);
        }

        [Fact]
        public void Development_itself_being_a_link_counts()
        {
            var development = Path.Combine("/", "u", "Development");
            var path = Path.Combine(development, "PilotIntelligentChat", "PilotIntelligentChat.ext2.dll");
            Assert.Equal(InstallKind.Link, Classify(path, false, development).Kind);
        }

        [Fact]
        public void Debug_build_wins_over_everything()
        {
            var path = Path.Combine("/", "u", "Development", "PilotIntelligentChat", "PilotIntelligentChat.ext2.dll");
            Assert.Equal(InstallKind.DebugBuild, Classify(path, true).Kind);
            var server = Path.Combine("/", "u", "Plugins", Id, "PilotIntelligentChat.ext2.dll");
            Assert.Equal(InstallKind.DebugBuild, Classify(server, true).Kind);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void No_location_is_unknown(string path)
        {
            Assert.Equal(InstallKind.Unknown, Classify(path).Kind);
        }

        [Fact]
        public void Test_host_folder_is_unknown()
        {
            var path = Path.Combine("/", "repo", "tests", "bin", "Debug", "PilotIntelligentChat.ext2.dll");
            Assert.Equal(InstallKind.Unknown, Classify(path).Kind);
        }
    }
}
