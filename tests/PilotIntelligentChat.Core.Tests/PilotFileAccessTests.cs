using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using PilotIntelligentChat.Core.Pilot;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    /// <summary>Файлы компьютера в upload_files и download_files: папка вне списка спрашивается карточкой, отказ не ошибка, причины отказа названы честно.</summary>
    public sealed class PilotFileAccessTests : IDisposable
    {
        private sealed class Requester : IFolderRequester
        {
            public List<(string Folder, bool Write)> Asked { get; } = new List<(string, bool)>();
            public bool Allow { get; set; } = true;

            public Task<FolderGrant> RequestAsync(string folder, bool write, CancellationToken cancellation)
            {
                Asked.Add((folder, write));
                if (!Allow)
                    throw new ToolFailure("Пользователь не разрешил папку " + folder + ". Не проси снова.", declined: true);
                return Task.FromResult(new FolderGrant { Path = folder, Write = write });
            }
        }

        private readonly string _root = Path.Combine(Path.GetTempPath(), "pic-access-" + Guid.NewGuid().ToString("N"));
        private readonly Guid _object = Guid.NewGuid();

        public PilotFileAccessTests() => Directory.CreateDirectory(_root);

        public void Dispose()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, true);
        }

        private (PilotTools tools, FakeGateway gateway, Requester requester) Create(bool allow = true, bool filesOn = true)
        {
            var requester = new Requester { Allow = allow };
            var policy = filesOn ? new FolderPolicy(new FolderGrant[0], requester: requester) : null;
            var gateway = new FakeGateway();
            var tools = new PilotTools(gateway, new FakeConfirmations(), new WriteModeSwitch(WriteMode.ReadWrite), filePolicy: () => policy);
            return (tools, gateway, requester);
        }

        private static async Task<McpToolResult> Run(PilotTools tools, string name, JObject args)
        {
            using (DataSetScope.Enter(new DataSetStore()))
                return await tools.CallAsync(name, args, CancellationToken.None);
        }

        [Fact]
        public async Task Upload_from_a_folder_outside_the_list_asks_once_and_then_uploads()
        {
            var (tools, gateway, requester) = Create();
            var one = Path.Combine(_root, "a.txt");
            var two = Path.Combine(_root, "b.txt");
            File.WriteAllText(one, "1");
            File.WriteAllText(two, "22");

            var result = await Run(tools, "upload_files", new JObject { ["id"] = _object.ToString(), ["files"] = new JArray(one, two) });

            Assert.False(result.IsError, result.Text);
            var asked = Assert.Single(requester.Asked);
            Assert.Equal(_root, asked.Folder);
            Assert.False(asked.Write);
            Assert.Equal(2, gateway.LastUpload.Items.Count);
        }

        [Fact]
        public async Task A_declined_card_is_a_refusal_for_the_model_and_nothing_is_uploaded()
        {
            var (tools, gateway, requester) = Create(allow: false);
            var one = Path.Combine(_root, "a.txt");
            File.WriteAllText(one, "1");

            var result = await Run(tools, "upload_files", new JObject { ["id"] = _object.ToString(), ["files"] = new JArray(one) });

            Assert.True(result.IsError);
            Assert.True(result.IsDeclined);
            Assert.Contains("Не проси снова", result.Text);
            Assert.Single(requester.Asked);
            Assert.Null(gateway.LastUpload);
        }

        [Fact]
        public async Task Download_asks_for_a_folder_with_the_write_right_even_if_it_does_not_exist_yet()
        {
            var (tools, gateway, requester) = Create();
            gateway.AddFile(_object, "A", "x.txt", new byte[] { 1, 2, 3 });
            var target = Path.Combine(_root, "new-folder");

            var result = await Run(tools, "download_files", new JObject { ["ids"] = new JArray(_object.ToString()), ["folder"] = target, ["layout"] = "flat", ["dryRun"] = true });

            Assert.False(result.IsError, result.Text);
            var asked = Assert.Single(requester.Asked);
            Assert.Equal(target, asked.Folder);
            Assert.True(asked.Write);
        }

        [Fact]
        public async Task When_files_are_switched_off_the_error_says_where_to_turn_them_on()
        {
            var (tools, gateway, requester) = Create(filesOn: false);
            gateway.AddFile(_object, "A", "x.txt", new byte[] { 1 });

            var result = await Run(tools, "download_files", new JObject { ["ids"] = new JArray(_object.ToString()), ["folder"] = _root });

            Assert.True(result.IsError);
            Assert.False(result.IsDeclined);
            Assert.Contains("выключен в настройках чата", result.Text);
            Assert.Contains("Разрешить агенту работать с файлами на этом компьютере", result.Text);
            Assert.Empty(requester.Asked);
        }

        [Fact]
        public async Task The_upload_tool_tells_the_model_to_use_the_document_file_by_default()
        {
            var (tools, _, _) = Create();

            var upload = Assert.Single(tools.ListTools(), t => t.Name == "upload_files");

            var description = upload.InputSchema["properties"]["as"]["description"].ToString();
            Assert.Contains("file (по умолчанию)", description);
            Assert.Contains("предпросмотре", description);
            Assert.Contains("source", description);
        }
    }
}
