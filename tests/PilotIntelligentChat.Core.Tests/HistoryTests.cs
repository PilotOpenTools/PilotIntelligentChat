using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Agent;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.History;
using PilotIntelligentChat.Core.Pilot;
using NetIntelligentChat.Core.Settings;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    /// <summary>Защитник для тестов: base64 вместо DPAPI, чтобы было видно, что файл не хранит открытый текст.</summary>
    internal sealed class Base64Protector : ISecretProtector
    {
        public string Protect(string plain) => Convert.ToBase64String(Encoding.UTF8.GetBytes(plain));
        public string Unprotect(string protectedValue) => Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue));
    }

    public class ChatHistoryStoreTests
    {
        private static ChatRecord Chat(string userText, int? minutesAgo = null)
        {
            var record = new ChatRecord { Model = "m", EngineId = EngineIds.BuiltIn };
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.User, Text = userText });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Assistant, Text = "Ответ на " + userText });
            return record;
        }

        [Fact]
        public void Saved_chat_loads_back_with_all_items_and_agent_history()
        {
            using (var dir = new TempDirectory())
            {
                var store = new ChatHistoryStore(dir.Path, new Base64Protector());
                var record = Chat("найди проекты");
                record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Tool, ToolId = "c1", Text = "pilot: search_objects", Status = "completed" });
                record.AgentHistory = new JArray(new JObject { ["role"] = "user", ["content"] = "найди проекты" });
                store.Save(record);

                var loaded = store.Load(record.Id);

                Assert.NotNull(loaded);
                Assert.Equal(3, loaded.Items.Count);
                Assert.Equal("c1", loaded.Items[2].ToolId);
                Assert.Equal("completed", loaded.Items[2].Status);
                Assert.Equal("найди проекты", (string)loaded.AgentHistory[0]["content"]);
                Assert.Equal("найди проекты", loaded.Title);
            }
        }

        [Fact]
        public void Files_do_not_contain_chat_text_in_the_clear()
        {
            using (var dir = new TempDirectory())
            {
                var store = new ChatHistoryStore(dir.Path, new Base64Protector());
                store.Save(Chat("секретное название проекта"));

                foreach (var file in Directory.GetFiles(dir.Path))
                    Assert.DoesNotContain("секретное", File.ReadAllText(file));
            }
        }

        [Fact]
        public void List_is_sorted_by_update_time_newest_first_and_counts_user_messages()
        {
            using (var dir = new TempDirectory())
            {
                var store = new ChatHistoryStore(dir.Path, new Base64Protector());
                var first = Chat("первый");
                store.Save(first);
                Thread.Sleep(20);
                var second = Chat("второй");
                second.Items.Add(new TranscriptItem { Kind = TranscriptKind.User, Text = "ещё" });
                store.Save(second);

                var list = store.List();

                Assert.Equal(new[] { "второй", "первый" }, list.Select(s => s.Title).ToArray());
                Assert.Equal(2, list[0].Messages);
                Assert.Equal(1, list[1].Messages);
            }
        }

        [Fact]
        public void Oldest_chats_are_removed_over_the_limit()
        {
            using (var dir = new TempDirectory())
            {
                var store = new ChatHistoryStore(dir.Path, new Base64Protector(), maxChats: 2);
                var a = Chat("a");
                var b = Chat("b");
                var c = Chat("c");
                store.Save(a);
                Thread.Sleep(20);
                store.Save(b);
                Thread.Sleep(20);
                store.Save(c);

                Assert.Equal(new[] { "c", "b" }, store.List().Select(s => s.Title).ToArray());
                Assert.Null(store.Load(a.Id));
                Assert.Equal(2, Directory.GetFiles(dir.Path, "chat-*.chat").Length);
            }
        }

        [Fact]
        public void Delete_and_clear_remove_files()
        {
            using (var dir = new TempDirectory())
            {
                var store = new ChatHistoryStore(dir.Path, new Base64Protector());
                var a = Chat("a");
                var b = Chat("b");
                store.Save(a);
                store.Save(b);

                store.Delete(a.Id);
                Assert.Single(store.List());
                Assert.Null(store.Load(a.Id));

                store.Clear();
                Assert.Empty(store.List());
                Assert.Empty(Directory.GetFiles(dir.Path, "*.chat"));
            }
        }

        [Fact]
        public void Rename_changes_title_but_not_order()
        {
            using (var dir = new TempDirectory())
            {
                var store = new ChatHistoryStore(dir.Path, new Base64Protector());
                var old = Chat("старый");
                store.Save(old);
                Thread.Sleep(20);
                store.Save(Chat("новый"));

                store.Rename(old.Id, "Важный разговор");

                var list = store.List();
                Assert.Equal(new[] { "новый", "Важный разговор" }, list.Select(s => s.Title).ToArray());
                Assert.Equal("Важный разговор", store.Load(old.Id).Title);
            }
        }

        [Theory]
        [InlineData("../evil")]
        [InlineData("..\\evil")]
        [InlineData("")]
        [InlineData(null)]
        [InlineData("zzzz")]
        public void Ids_that_are_not_ours_are_rejected(string id)
        {
            using (var dir = new TempDirectory())
            {
                var store = new ChatHistoryStore(dir.Path, new Base64Protector());
                Assert.Null(store.Load(id));
                store.Delete(id);
                store.Save(new ChatRecord { Id = id });
                Assert.Empty(store.List());
            }
        }

        [Fact]
        public void Broken_chat_file_is_skipped_and_index_is_rebuilt_without_it()
        {
            using (var dir = new TempDirectory())
            {
                var first = new ChatHistoryStore(dir.Path, new Base64Protector());
                var good = Chat("хороший");
                var bad = Chat("плохой");
                first.Save(good);
                first.Save(bad);
                File.WriteAllText(Path.Combine(dir.Path, "chat-" + bad.Id + ".chat"), "chat1:!!!не base64");
                File.Delete(Path.Combine(dir.Path, "index.chats"));

                var reopened = new ChatHistoryStore(dir.Path, new Base64Protector());

                Assert.Equal(new[] { "хороший" }, reopened.List().Select(s => s.Title).ToArray());
                Assert.Null(reopened.Load(bad.Id));
            }
        }

        [Fact]
        public void Index_that_lags_behind_the_files_is_rebuilt()
        {
            using (var dir = new TempDirectory())
            {
                var first = new ChatHistoryStore(dir.Path, new Base64Protector());
                first.Save(Chat("один"));
                var stale = File.ReadAllText(Path.Combine(dir.Path, "index.chats"));
                first.Save(Chat("два"));
                File.WriteAllText(Path.Combine(dir.Path, "index.chats"), stale);

                var reopened = new ChatHistoryStore(dir.Path, new Base64Protector());

                Assert.Equal(2, reopened.List().Count);
            }
        }

        [Fact]
        public void Long_first_line_gives_a_short_title()
        {
            var title = ChatRecord.TitleFrom(new string('я', 200) + "\nвторая строка");
            Assert.True(title.Length <= ChatRecord.MaxTitleLength);
            Assert.EndsWith("…", title);
            Assert.Equal("New chat", ChatRecord.TitleFrom("  "));
        }
    }

    public class ChatRecorderTests
    {
        private static (ChatRecorder Recorder, RecordingSink Sink, IChatHistory History, TempDirectory Dir) Create(Func<JArray> agentHistory = null)
        {
            var dir = new TempDirectory();
            var history = new ChatHistoryStore(dir.Path, new Base64Protector());
            var sink = new RecordingSink();
            var recorder = new ChatRecorder(sink, new ChatRecord { EngineId = EngineIds.BuiltIn, Model = "m" }, history, agentHistory);
            return (recorder, sink, history, dir);
        }

        [Fact]
        public void Events_are_forwarded_and_recorded_in_order()
        {
            var (recorder, sink, history, dir) = Create(() => new JArray(new JObject { ["role"] = "user" }));
            using (dir)
            {
                recorder.UserMessage("кто я");
                recorder.ToolActivity("c1", "pilot: whoami", "in_progress");
                recorder.ToolActivity("c1", "pilot: whoami", "completed");
                recorder.AssistantText("Вы ");
                recorder.AssistantText("demo");
                recorder.TurnFinished("end_turn");

                Assert.Equal("Вы demo", sink.AllText);
                Assert.Contains("tool:c1:pilot: whoami:completed", sink.Events);
                var saved = history.Load(recorder.Record.Id);
                Assert.Equal(new[] { TranscriptKind.User, TranscriptKind.Tool, TranscriptKind.Assistant }, saved.Items.Select(i => i.Kind).ToArray());
                Assert.Equal("completed", saved.Items[1].Status);
                Assert.Equal("Вы demo", saved.Items[2].Text);
                Assert.NotNull(saved.AgentHistory);
                Assert.Equal("кто я", saved.Title);
            }
        }

        [Fact]
        public void User_message_is_saved_at_once_so_a_crash_mid_answer_keeps_it()
        {
            var (recorder, _, history, dir) = Create();
            using (dir)
            {
                recorder.UserMessage("вопрос");
                Assert.Single(history.List());
            }
        }

        [Fact]
        public void Nothing_is_saved_until_the_user_writes()
        {
            var (recorder, _, history, dir) = Create();
            using (dir)
            {
                recorder.Notice("только заметка");
                recorder.Save();
                Assert.Empty(history.List());
            }
        }

        [Fact]
        public void Cancelled_turn_leaves_a_notice_and_errors_are_recorded()
        {
            var (recorder, sink, history, dir) = Create();
            using (dir)
            {
                recorder.UserMessage("долго");
                recorder.TurnFinished("cancelled");
                recorder.Error("Ключ не принят");

                var saved = history.Load(recorder.Record.Id);
                Assert.Contains(saved.Items, i => i.Kind == TranscriptKind.Notice && i.Text == "The answer was stopped.");
                Assert.Contains(saved.Items, i => i.Kind == TranscriptKind.Error && i.Text == "Ключ не принят");
                Assert.Contains("Ключ не принят", sink.Errors);
            }
        }

        [Fact]
        public void Thoughts_are_kept_but_capped()
        {
            var (recorder, _, history, dir) = Create();
            using (dir)
            {
                recorder.UserMessage("думай");
                recorder.AssistantThought(new string('м', 3000));
                recorder.AssistantThought(new string('м', 3000));
                recorder.TurnFinished("end_turn");

                var thought = history.Load(recorder.Record.Id).Items.Single(i => i.Kind == TranscriptKind.Thought);
                Assert.Equal(4000, thought.Text.Length);
            }
        }

        [Fact]
        public void Disk_errors_do_not_break_the_chat()
        {
            using (var dir = new TempDirectory())
            {
                var blocker = Path.Combine(dir.Path, "blocked");
                File.WriteAllText(blocker, "это файл, а не папка");
                var history = new ChatHistoryStore(Path.Combine(blocker, "sub"), new Base64Protector());
                var recorder = new ChatRecorder(new RecordingSink(), new ChatRecord(), history);

                recorder.UserMessage("привет");
                recorder.TurnFinished("end_turn");
            }
        }
    }

    public class BuiltInAgentRestoreTests
    {
        [Fact]
        public async Task Restored_history_is_sent_to_the_model_before_the_new_message()
        {
            var handler = new FakeHandler((i, r, b) => FakeHandler.Sse(FakeHandler.TextDelta("Помню", "stop")));
            var agent = new BuiltInAgentConnection(new HttpClient(handler),
                new BuiltInAgentSettings { BaseUrl = "https://api.example.test/v1" }, "m", "СИСТЕМА",
                new PilotTools(new FakeGateway(), new FakeConfirmations(), new WriteModeSwitch()), new RecordingSink());
            agent.RestoreHistory(new JArray(
                new JObject { ["role"] = "user", ["content"] = "раньше" },
                new JObject { ["role"] = "assistant", ["content"] = "ответ раньше" }));
            await agent.StartAsync(CancellationToken.None);

            await agent.PromptAsync("теперь", CancellationToken.None);

            var messages = (JArray)JObject.Parse(handler.Bodies[0])["messages"];
            Assert.Equal(new[] { "system", "user", "assistant", "user" }, messages.Select(m => (string)m["role"]).ToArray());
            Assert.Equal("раньше", (string)messages[1]["content"]);
            Assert.Equal("теперь", (string)messages[3]["content"]);
            Assert.Equal(4, agent.ExportHistory().Count);
        }

        [Fact]
        public void Export_returns_a_copy()
        {
            var agent = new BuiltInAgentConnection(new HttpClient(new FakeHandler((i, r, b) => FakeHandler.Sse())),
                new BuiltInAgentSettings { BaseUrl = "https://api.example.test/v1" }, "m", null,
                new PilotTools(new FakeGateway(), new FakeConfirmations(), new WriteModeSwitch()), new RecordingSink());
            agent.RestoreHistory(new JArray(new JObject { ["role"] = "user", ["content"] = "x" }));

            var exported = agent.ExportHistory();
            ((JObject)exported[0])["content"] = "изменено";

            Assert.Equal("x", (string)agent.ExportHistory()[0]["content"]);
        }
    }

    public class ProviderSettingsTests
    {
        [Fact]
        public void Active_provider_is_created_on_demand_and_switchable()
        {
            var settings = new ChatSettings();
            Assert.Equal(BuiltInAgentSettings.DefaultId, settings.BuiltIn.Id);
            Assert.Single(settings.Providers);

            var second = new BuiltInAgentSettings { Id = "ollama", Name = "Ollama", BaseUrl = "http://localhost:11434/v1" };
            settings.Providers.Add(second);
            settings.ActiveProviderId = "ollama";

            Assert.Same(second, settings.BuiltIn);
            settings.ActiveProviderId = "нет такого";
            Assert.Equal(BuiltInAgentSettings.DefaultId, settings.BuiltIn.Id);
        }

        [Fact]
        public void All_secrets_of_all_providers_and_servers_are_protected_on_disk()
        {
            using (var dir = new TempDirectory())
            {
                var store = new ChatSettingsStore(Path.Combine(dir.Path, "settings.json"), new Base64Protector());
                var settings = new ChatSettings();
                settings.BuiltIn.ApiKey = "key-one";
                settings.Providers.Add(new BuiltInAgentSettings { Id = "p2", Name = "Второй", BaseUrl = "https://b.example.test/v1", ApiKey = "key-two" });
                settings.McpServers.Add(new McpServerSetting
                {
                    Name = "rag",
                    Url = "https://rag.example.test/mcp",
                    Headers = { new EnvVarSetting { Name = "Authorization", Value = "Bearer rag-token", Secret = true } },
                });

                store.Save(settings);

                var raw = File.ReadAllText(store.Path);
                Assert.DoesNotContain("key-one", raw);
                Assert.DoesNotContain("key-two", raw);
                Assert.DoesNotContain("rag-token", raw);
                var loaded = store.Load();
                Assert.Equal("key-one", loaded.Providers[0].ApiKey);
                Assert.Equal("key-two", loaded.Providers[1].ApiKey);
                Assert.Equal("Bearer rag-token", loaded.McpServers.Single().Headers.Single().Value);
            }
        }

        [Fact]
        public void Clone_does_not_duplicate_providers_or_lists()
        {
            var settings = new ChatSettings();
            settings.Files.Folders.Add(new FolderGrant { Path = "C:\\work", Write = true });
            settings.Providers.Add(new BuiltInAgentSettings { Id = "x", Name = "X" });

            var copy = settings.Clone();

            Assert.Equal(settings.Providers.Count, copy.Providers.Count);
            Assert.Single(copy.Files.Folders);
        }
    }
}
