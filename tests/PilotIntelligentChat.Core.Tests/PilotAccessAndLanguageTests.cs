using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Host;
using PilotIntelligentChat.Core.Pilot;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    /// <summary>Режим «Без подтверждений» в Pilot: обычные изменения идут сразу, опасные подтверждаются карточкой всегда.</summary>
    public class PilotAutoModeTests
    {
        private static readonly Guid SomeId = Guid.Parse("33333333-3333-3333-3333-333333333333");

        private static (PilotTools tools, FakeGateway gateway, FakeConfirmations confirm, WriteModeSwitch mode) Create()
        {
            var gateway = new FakeGateway();
            var confirm = new FakeConfirmations();
            var mode = new WriteModeSwitch(WriteMode.ReadWrite);
            return (new PilotTools(gateway, confirm, mode), gateway, confirm, mode);
        }

        [Fact]
        public async Task An_ordinary_write_asks_in_ask_mode_and_goes_straight_through_in_auto_mode()
        {
            var (tools, gateway, confirm, mode) = Create();
            var args = new JObject { ["id"] = SomeId, ["attribute"] = "Code", ["value"] = "B" };

            var asked = await tools.CallAsync("set_attribute", args, CancellationToken.None);
            Assert.False(asked.IsError);
            Assert.Single(confirm.Requests);

            mode.Set(AccessLevel.Auto);
            var auto = await tools.CallAsync("set_attribute", args, CancellationToken.None);

            Assert.False(auto.IsError);
            Assert.Contains("\"applied\":true", auto.Text);
            Assert.Single(confirm.Requests); // новой карточки нет
            Assert.Equal(2, gateway.Calls.Count(c => c == "apply:set"));
        }

        [Fact]
        public async Task A_dangerous_write_still_gets_its_card_in_auto_mode()
        {
            var (tools, gateway, confirm, mode) = Create();
            gateway.BulkApply = plan => new WriteOutcome { Status = WriteStatus.Synchronized, Done = 1, SettleMs = 10, Report = new PilotTable { Columns = new[] { "id", "name", "result", "message" } } };
            mode.Set(AccessLevel.Auto);

            using (DataSetScope.Enter(new DataSetStore()))
            {
                var result = await tools.CallAsync("bulk_edit", new JObject { ["ids"] = new JArray(Guid.NewGuid().ToString()), ["values"] = new JObject { ["Status"] = "Готово" } }, CancellationToken.None);
                Assert.False(result.IsError, result.Text);
            }

            Assert.Single(confirm.Requests);
        }

        [Fact]
        public async Task A_declined_dangerous_write_is_not_applied_even_in_auto_mode()
        {
            var (tools, gateway, confirm, mode) = Create();
            confirm.Decision = ConfirmationDecision.Rejected;
            mode.Set(AccessLevel.Auto);

            using (DataSetScope.Enter(new DataSetStore()))
            {
                var result = await tools.CallAsync("bulk_edit", new JObject { ["ids"] = new JArray(Guid.NewGuid().ToString()), ["values"] = new JObject { ["Status"] = "Готово" } }, CancellationToken.None);
                Assert.True(result.IsError);
            }

            Assert.DoesNotContain(gateway.Calls, c => c.StartsWith("apply:"));
        }

        [Theory]
        [InlineData("bulk_edit", true)]
        [InlineData("edit_access", true)]
        [InlineData("delete_files", true)]
        [InlineData("chat_send", true)]
        [InlineData("request_signatures", true)]
        [InlineData("create_task", true)]
        [InlineData("create_workflow", true)]
        [InlineData("set_attribute", false)]
        [InlineData("create_object", false)]
        [InlineData("bulk_create", false)]
        [InlineData("upload_files", false)]
        public void The_list_of_always_confirmed_tools(string tool, bool expected)
        {
            Assert.Equal(expected, PilotTools.AlwaysAsksConfirmation(tool));
        }

        [Fact]
        public void Every_always_confirmed_name_is_a_real_write_tool()
        {
            var (tools, _, _, _) = Create();
            var writers = tools.AllTools.Where(t => !t.ReadOnly).Select(t => t.Name).ToHashSet();
            foreach (var name in new[] { "bulk_edit", "edit_access", "delete_files", "chat_send", "request_signatures", "create_task", "create_workflow" })
                Assert.Contains(name, writers);
        }
    }

    /// <summary>Русские тексты Pilot для общего чата: таблица не расходится с кодом и профилем. Ключ в коде английский.</summary>
    public class PilotRussianTableTests
    {
        private static readonly Regex Call = new Regex(@"Loc\.(?:T|F|K)\(\s*""((?:[^""\\]|\\.)*)""", RegexOptions.Compiled);
        private static readonly Regex Literal = new Regex(@"""((?:[^""\\]|\\.)*)""", RegexOptions.Compiled);
        private static readonly Regex Placeholder = new Regex(@"\{(\d+)\}", RegexOptions.Compiled);
        private static readonly Regex Cyrillic = new Regex("[А-Яа-яЁё]", RegexOptions.Compiled);

        /// <summary>Подписи профиля, которые не переводятся (название продукта).</summary>
        private static readonly HashSet<string> NotTranslated = new HashSet<string>(StringComparer.Ordinal) { "Pilot" };

        private static string Root()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PilotIntelligentChat.sln")))
                dir = dir.Parent;
            Assert.True(dir != null, "Не найден корень репозитория (PilotIntelligentChat.sln).");
            return dir.FullName;
        }

        private static string Unescape(string literal) => literal.Replace("\\\"", "\"").Replace("\\\\", "\\").Replace("\\n", "\n");

        private static IEnumerable<string> SourceFiles()
        {
            var src = Path.Combine(Root(), "src");
            return Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
                .Where(f => Path.GetFileName(f) != "PilotRussian.cs");
        }

        /// <summary>Английские тексты Pilot, которые общий чат переводит: вызовы Loc.T/F/K и подписи профиля (ChatBranding, подсказки).</summary>
        private static HashSet<string> UsedTexts()
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in SourceFiles())
            {
                var text = File.ReadAllText(file, Encoding.UTF8);
                foreach (Match match in Call.Matches(text))
                    used.Add(Unescape(match.Groups[1].Value));
            }
            var profile = File.ReadAllText(Path.Combine(Root(), "src", "PilotIntelligentChat.Plugin", "Hosting", "PilotProfile.cs"), Encoding.UTF8);
            var start = profile.IndexOf("Branding = new ChatBranding", StringComparison.Ordinal);
            Assert.True(start > 0, "В PilotProfile.cs не найден блок Branding.");
            foreach (Match match in Literal.Matches(profile.Substring(start)))
            {
                var value = Unescape(match.Groups[1].Value);
                if (!NotTranslated.Contains(value))
                    used.Add(value);
            }
            return used;
        }

        [Fact]
        public void Texts_in_the_code_are_written_in_english()
        {
            var russian = UsedTexts().Where(t => Cyrillic.IsMatch(t)).ToList();
            Assert.True(russian.Count == 0, "Ключ Loc.T/F/K и подписи профиля пишутся по-английски; русский текст идёт в PilotRussian.cs:\n" + string.Join("\n", russian));
        }

        [Fact]
        public void Every_pilot_text_the_chat_translates_has_a_russian_version()
        {
            var missing = UsedTexts().Where(t => !PilotRussian.Entries.ContainsKey(t)).ToList();
            Assert.True(missing.Count == 0, "Нет перевода в PilotRussian.cs:\n" + string.Join("\n", missing));
        }

        [Fact]
        public void The_table_has_nothing_the_code_never_asks_for()
        {
            var used = UsedTexts();
            var extra = PilotRussian.Entries.Keys.Where(k => !used.Contains(k)).ToList();
            Assert.True(extra.Count == 0, "Лишние записи в PilotRussian.cs:\n" + string.Join("\n", extra));
        }

        [Fact]
        public void Translations_keep_their_placeholders_and_keys_contain_no_russian()
        {
            var bad = new List<string>();
            foreach (var pair in PilotRussian.Entries)
            {
                var en = new HashSet<string>(Placeholder.Matches(pair.Key).Cast<Match>().Select(m => m.Value));
                var ru = new HashSet<string>(Placeholder.Matches(pair.Value).Cast<Match>().Select(m => m.Value));
                if (!en.SetEquals(ru))
                    bad.Add("поля {n} не совпадают: " + pair.Key);
                if (Cyrillic.IsMatch(pair.Key))
                    bad.Add("в ключе остались русские буквы: " + pair.Key);
            }
            Assert.True(bad.Count == 0, string.Join("\n", bad));
        }
    }
}
