using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Host;
using PilotIntelligentChat.Core.Pilot;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    public class PilotBulkWriteTests
    {
        private static (PilotTools tools, FakeGateway gateway, FakeConfirmations confirm) Create(WriteMode mode = WriteMode.ReadWrite, Func<string, bool> groupEnabled = null)
        {
            var gateway = new FakeGateway();
            var confirm = new FakeConfirmations();
            return (new PilotTools(gateway, confirm, new WriteModeSwitch(mode), groupEnabled: groupEnabled), gateway, confirm);
        }

        private static string[] Ids(int count) => Enumerable.Range(0, count).Select(_ => Guid.NewGuid().ToString()).ToArray();

        private static WriteOutcome AllDone(object plan)
        {
            var outcome = new WriteOutcome { Status = WriteStatus.Synchronized, Done = 2, Failed = 0, SettleMs = 100, Report = new PilotTable { Columns = new[] { "id", "name", "result", "message" } } };
            outcome.Report.Rows.Add(new object[] { Guid.NewGuid().ToString(), "A", "ok", null });
            outcome.Report.Rows.Add(new object[] { Guid.NewGuid().ToString(), "B", "ok", null });
            return outcome;
        }

        [Fact]
        public void Bulk_tools_are_write_tools_in_the_edit_group()
        {
            var (tools, _, _) = Create(WriteMode.ReadOnly);

            Assert.DoesNotContain(tools.ListTools(), t => new[] { "bulk_edit", "bulk_create", "edit_access" }.Contains(t.Name));
            foreach (var name in new[] { "bulk_edit", "bulk_create", "edit_access" })
            {
                Assert.False(tools.AllTools.Single(t => t.Name == name).ReadOnly);
                Assert.Equal(PilotToolGroups.Edit, tools.GroupOf(name));
            }
        }

        [Fact]
        public async Task Bulk_edit_asks_once_applies_and_returns_a_report_set()
        {
            var (tools, gateway, confirm) = Create();
            gateway.BulkApply = AllDone;
            var ids = Ids(120);

            McpToolResultText result;
            using (DataSetScope.Enter(new DataSetStore()))
                result = await Call(tools, "bulk_edit", new JObject { ["ids"] = new JArray(ids), ["values"] = new JObject { ["Status"] = "Готово" }, ["state"] = "Согласовано" });

            Assert.Single(confirm.Requests);
            Assert.Equal("Изменить объекты: 120", confirm.Requests[0].Title);
            Assert.Equal(120, gateway.LastEdit.Ids.Length);
            Assert.Equal("Готово", gateway.LastEdit.Values["Status"]);
            Assert.Equal("Согласовано", gateway.LastEdit.State);
            Assert.True((bool)result.Body["applied"]);
            Assert.Equal(2, (int)result.Body["done"]);
            Assert.Equal("s1", (string)result.Body["report"]["set"]);
        }

        [Fact]
        public async Task Bulk_edit_dry_run_shows_the_plan_without_asking_or_writing()
        {
            var (tools, gateway, confirm) = Create();

            var result = await Call(tools, "bulk_edit", new JObject { ["ids"] = new JArray(Ids(3)), ["values"] = new JObject { ["Code"] = "x" }, ["dryRun"] = true });

            Assert.True((bool)result.Body["dryRun"]);
            Assert.Equal("Объектов: 3", (string)result.Body["willShowUser"][0]);
            Assert.Empty(confirm.Requests);
            Assert.DoesNotContain(gateway.Calls, c => c.StartsWith("apply:"));
        }

        [Fact]
        public async Task Bulk_edit_takes_values_from_set_columns_and_skips_empty_cells()
        {
            var (tools, gateway, _) = Create();
            gateway.BulkApply = AllDone;
            var a = Guid.NewGuid();
            var b = Guid.NewGuid();
            var store = new DataSetStore();
            var set = store.Add(new[] { "doc", "newCode", "newOwner" }, new[]
            {
                new object[] { a.ToString(), "K-1", "Иванов" },
                new object[] { b.ToString(), "K-2", "" },
            }, "из Excel", out _);

            using (DataSetScope.Enter(store))
                await Call(tools, "bulk_edit", new JObject
                {
                    ["set"] = set.Id,
                    ["idColumn"] = "doc",
                    ["fromColumns"] = new JObject { ["Code"] = "newCode", ["Owner"] = "newOwner" },
                });

            Assert.Equal(new[] { a, b }, gateway.LastEdit.Ids);
            Assert.Equal("K-1", gateway.LastEdit.PerObject[a]["Code"]);
            Assert.Equal("Иванов", gateway.LastEdit.PerObject[a]["Owner"]);
            Assert.Equal("K-2", gateway.LastEdit.PerObject[b]["Code"]);
            Assert.False(gateway.LastEdit.PerObject[b].ContainsKey("Owner"));
        }

        [Fact]
        public async Task Bulk_edit_passes_lock_freeze_and_subscriptions_to_the_gateway()
        {
            var (tools, gateway, _) = Create();
            gateway.BulkApply = AllDone;

            await Call(tools, "bulk_edit", new JObject { ["ids"] = new JArray(Ids(2)), ["lock"] = true, ["subscribe"] = new JArray("me", "ivanov"), ["unsubscribe"] = new JArray("petrov") });

            Assert.True(gateway.LastEdit.Lock);
            Assert.Null(gateway.LastEdit.Freeze);
            Assert.Equal(new[] { "me", "ivanov" }, gateway.LastEdit.Subscribe);
            Assert.Equal(new[] { "petrov" }, gateway.LastEdit.Unsubscribe);

            await Call(tools, "bulk_edit", new JObject { ["ids"] = new JArray(Ids(2)), ["freeze"] = false });

            Assert.False(gateway.LastEdit.Freeze);
            Assert.Null(gateway.LastEdit.Lock);
        }

        [Theory]
        [InlineData("{\"lock\":true,\"freeze\":true}", "lock и freeze вместе")]
        [InlineData("{\"delete\":true,\"lock\":true}", "отдельным вызовом")]
        [InlineData("{\"restore\":true,\"subscribe\":[\"me\"]}", "отдельным вызовом")]
        [InlineData("{\"delete\":true,\"moveTo\":\"3f2b6f38-6a53-45c4-a77e-c7ac5c1c8a11\"}", "отдельным вызовом")]
        public async Task Bulk_edit_refuses_conflicting_lock_freeze_and_delete_combinations(string extra, string expected)
        {
            var (tools, gateway, confirm) = Create();
            var args = JObject.Parse(extra);
            args["ids"] = new JArray(Ids(2));

            var result = await tools.CallAsync("bulk_edit", args, CancellationToken.None);

            Assert.True(result.IsError);
            Assert.Contains(expected, result.Text);
            Assert.Empty(confirm.Requests);
            Assert.Null(gateway.LastEdit);
        }

        [Fact]
        public async Task Bulk_edit_restore_may_name_the_folder_to_return_to()
        {
            var (tools, gateway, _) = Create();
            gateway.BulkApply = AllDone;
            var folder = Guid.NewGuid();

            await Call(tools, "bulk_edit", new JObject { ["ids"] = new JArray(Ids(2)), ["restore"] = true, ["moveTo"] = folder.ToString() });

            Assert.True(gateway.LastEdit.Restore);
            Assert.Equal(folder, gateway.LastEdit.MoveTo);
        }

        [Fact]
        public async Task Edit_links_pairs_every_source_with_every_target_and_drops_self_links_and_duplicates()
        {
            var (tools, gateway, confirm) = Create();
            gateway.BulkApply = AllDone;
            var a = Guid.NewGuid();
            var b = Guid.NewGuid();
            var target = Guid.NewGuid();

            await Call(tools, "edit_links", new JObject
            {
                ["ids"] = new JArray(a.ToString(), b.ToString(), target.ToString()),
                ["to"] = new JArray(target.ToString()),
                ["type"] = "Custom",
                ["name"] = "см. также",
            });

            Assert.Single(confirm.Requests);
            Assert.Equal(new[] { a, b }, gateway.LastLinks.Pairs.Select(p => p.From).ToArray());
            Assert.All(gateway.LastLinks.Pairs, p => Assert.Equal(target, p.To));
            Assert.Equal("см. также", gateway.LastLinks.Name);
            Assert.False(gateway.LastLinks.Remove);
            Assert.Contains("apply:LinksRequest", gateway.Calls);
        }

        [Fact]
        public async Task Edit_links_takes_pairs_from_set_columns_and_can_remove()
        {
            var (tools, gateway, _) = Create();
            gateway.BulkApply = AllDone;
            var a = Guid.NewGuid();
            var b = Guid.NewGuid();
            var x = Guid.NewGuid();
            var store = new DataSetStore();
            var set = store.Add(new[] { "id", "other" }, new[]
            {
                new object[] { a.ToString(), x.ToString() },
                new object[] { b.ToString(), "" },
            }, "пары", out _);

            using (DataSetScope.Enter(store))
                await Call(tools, "edit_links", new JObject { ["set"] = set.Id, ["toColumn"] = "other", ["remove"] = true });

            Assert.Single(gateway.LastLinks.Pairs);
            Assert.Equal(a, gateway.LastLinks.Pairs[0].From);
            Assert.Equal(x, gateway.LastLinks.Pairs[0].To);
            Assert.True(gateway.LastLinks.Remove);
        }

        [Theory]
        [InlineData("{\"ids\":[\"00000000-0000-0000-0000-000000000001\"]}", "to")]
        [InlineData("{\"ids\":[\"00000000-0000-0000-0000-000000000001\"],\"to\":[\"нет\"]}", "не GUID")]
        [InlineData("{\"ids\":[\"00000000-0000-0000-0000-000000000001\"],\"to\":[\"00000000-0000-0000-0000-000000000001\"]}", "самим собой")]
        [InlineData("{\"ids\":[\"00000000-0000-0000-0000-000000000001\"],\"toColumn\":\"x\"}", "передай set")]
        public async Task Edit_links_rejects_unclear_requests_before_asking(string json, string expected)
        {
            var (tools, gateway, confirm) = Create();

            var result = await tools.CallAsync("edit_links", JObject.Parse(json), CancellationToken.None);

            Assert.True(result.IsError);
            Assert.Contains(expected, result.Text);
            Assert.Empty(confirm.Requests);
            Assert.Null(gateway.LastLinks);
        }

        [Fact]
        public async Task Request_signatures_needs_a_signer_and_a_role_and_asks_once()
        {
            var (tools, gateway, confirm) = Create();
            gateway.BulkApply = AllDone;

            var failed = await tools.CallAsync("request_signatures", new JObject { ["ids"] = new JArray(Ids(1)), ["who"] = "Главный инженер" }, CancellationToken.None);
            Assert.True(failed.IsError);
            Assert.Null(gateway.LastSignatures);

            await Call(tools, "request_signatures", new JObject { ["ids"] = new JArray(Ids(3)), ["who"] = "Главный инженер", ["role"] = "Утверждающий", ["file"] = "акт.pdf" });

            Assert.Single(confirm.Requests);
            Assert.Equal(3, gateway.LastSignatures.Ids.Length);
            Assert.Equal("Главный инженер", gateway.LastSignatures.Who);
            Assert.Equal("Утверждающий", gateway.LastSignatures.Role);
            Assert.Equal("акт.pdf", gateway.LastSignatures.File);
        }

        [Fact]
        public async Task Cancelling_signature_requests_does_not_need_a_signer_or_a_role_and_always_asks()
        {
            var (tools, gateway, confirm) = Create();
            gateway.BulkApply = AllDone;

            await Call(tools, "request_signatures", new JObject { ["ids"] = new JArray(Ids(2)), ["cancel"] = true });

            Assert.Single(confirm.Requests);
            Assert.True(gateway.LastSignatures.Cancel);
            Assert.Equal(2, gateway.LastSignatures.Ids.Length);
            Assert.Null(gateway.LastSignatures.Who);
            Assert.Null(gateway.LastSignatures.Role);
        }

        [Fact]
        public async Task Cancelling_can_be_narrowed_by_signer_role_and_file()
        {
            var (tools, gateway, _) = Create();
            gateway.BulkApply = AllDone;

            await Call(tools, "request_signatures", new JObject { ["ids"] = new JArray(Ids(1)), ["cancel"] = true, ["who"] = "Главный инженер", ["role"] = "Утверждающий", ["file"] = "акт.pdf" });

            Assert.True(gateway.LastSignatures.Cancel);
            Assert.Equal("Главный инженер", gateway.LastSignatures.Who);
            Assert.Equal("Утверждающий", gateway.LastSignatures.Role);
            Assert.Equal("акт.pdf", gateway.LastSignatures.File);
        }

        [Fact]
        public void Links_and_signatures_are_write_tools_in_the_edit_group()
        {
            var (tools, _, _) = Create(WriteMode.ReadOnly);

            foreach (var name in new[] { "edit_links", "request_signatures" })
            {
                Assert.DoesNotContain(tools.ListTools(), t => t.Name == name);
                Assert.False(tools.AllTools.Single(t => t.Name == name).ReadOnly);
                Assert.Equal(PilotToolGroups.Edit, tools.GroupOf(name));
            }
        }

        [Theory]
        [InlineData("{}", "Не задано, что менять")]
        [InlineData("{\"delete\":true,\"restore\":true}", "delete и restore вместе")]
        [InlineData("{\"delete\":true,\"values\":{\"A\":\"1\"}}", "отдельным вызовом")]
        [InlineData("{\"fromColumns\":{\"A\":\"col\"}}", "передай set")]
        [InlineData("{\"moveTo\":\"нет\"}", "не GUID")]
        public async Task Bulk_edit_rejects_unclear_requests_before_anything_happens(string extra, string expected)
        {
            var (tools, gateway, confirm) = Create();
            var args = JObject.Parse(extra);
            args["ids"] = new JArray(Ids(2));

            var result = await tools.CallAsync("bulk_edit", args, CancellationToken.None);

            Assert.True(result.IsError);
            Assert.Contains(expected, result.Text);
            Assert.Empty(confirm.Requests);
            Assert.DoesNotContain(gateway.Calls, c => c.StartsWith("plan_"));
        }

        [Fact]
        public async Task Declined_bulk_edit_writes_nothing()
        {
            var (tools, gateway, confirm) = Create();
            confirm.Decision = ConfirmationDecision.Rejected;

            var result = await tools.CallAsync("bulk_edit", new JObject { ["ids"] = new JArray(Ids(2)), ["delete"] = true }, CancellationToken.None);

            Assert.True(result.IsError);
            Assert.True(result.IsDeclined);
            Assert.DoesNotContain(gateway.Calls, c => c.StartsWith("apply:"));
        }

        [Fact]
        public async Task Partly_rejected_batch_reports_failures_and_keeps_the_report()
        {
            var (tools, gateway, _) = Create();
            gateway.BulkApply = _ =>
            {
                var outcome = new WriteOutcome { Status = WriteStatus.Partial, Done = 1, Failed = 1, Message = "1 из 2 не приняты" };
                outcome.Report = new PilotTable { Columns = new[] { "id", "name", "result", "message" } };
                outcome.Report.Rows.Add(new object[] { Guid.NewGuid().ToString(), "A", "ok", null });
                outcome.Report.Rows.Add(new object[] { Guid.NewGuid().ToString(), "B", "rejected", "сервер отклонил изменение" });
                return outcome;
            };

            using (DataSetScope.Enter(new DataSetStore()))
            {
                var result = await Call(tools, "bulk_edit", new JObject { ["ids"] = new JArray(Ids(2)), ["values"] = new JObject { ["A"] = "1" } });

                Assert.Equal(JTokenType.Null, result.Body["applied"].Type);
                Assert.Equal(1, (int)result.Body["failed"]);
                Assert.Equal("rejected", (string)result.Body["problems"]["rows"][0][2]);
            }
        }

        [Fact]
        public async Task A_fully_rejected_batch_is_an_error_for_the_model()
        {
            var (tools, gateway, _) = Create();
            gateway.BulkApply = _ =>
            {
                var outcome = new WriteOutcome { Status = WriteStatus.Rejected, Done = 0, Failed = 1, Report = new PilotTable { Columns = new[] { "id", "name", "result", "message" } } };
                outcome.Report.Rows.Add(new object[] { Guid.NewGuid().ToString(), "A", "rejected", "сервер отклонил изменение" });
                return outcome;
            };

            var result = await tools.CallAsync("bulk_edit", new JObject { ["ids"] = new JArray(Ids(1)), ["delete"] = true }, CancellationToken.None);

            Assert.True(result.IsError);
            Assert.Contains("rejected", result.Text);
        }

        [Fact]
        public async Task Bulk_create_builds_rows_from_a_set_with_literal_and_column_values()
        {
            var (tools, gateway, confirm) = Create();
            gateway.BulkApply = AllDone;
            var parent = Guid.NewGuid();
            var store = new DataSetStore();
            var set = store.Add(new[] { "Номер", "Название" }, new[]
            {
                new object[] { "1", "Первый" },
                new object[] { "2", "Второй" },
                new object[] { "", "Без номера" },
            }, "таблица", out _);

            using (DataSetScope.Enter(store))
                await Call(tools, "bulk_create", new JObject
                {
                    ["type"] = "Document",
                    ["parentId"] = parent.ToString(),
                    ["set"] = set.Id,
                    ["values"] = new JObject { ["Status"] = "Новый" },
                    ["fromColumns"] = new JObject { ["Code"] = "Номер", ["Title"] = "Название" },
                });

            var rows = gateway.LastCreate.Rows;
            Assert.Equal(3, rows.Count);
            Assert.All(rows, r => Assert.Equal(parent, r.ParentId));
            Assert.Equal("1", rows[0].Attributes["Code"]);
            Assert.Equal("Новый", rows[1].Attributes["Status"]);
            Assert.False(rows[2].Attributes.ContainsKey("Code"));
            Assert.Single(confirm.Requests);
        }

        [Fact]
        public async Task Bulk_create_takes_a_parent_per_row_from_a_column()
        {
            var (tools, gateway, _) = Create();
            gateway.BulkApply = AllDone;
            var p1 = Guid.NewGuid();
            var p2 = Guid.NewGuid();
            var store = new DataSetStore();
            var set = store.Add(new[] { "Папка", "Имя" }, new[] { new object[] { p1.ToString(), "A" }, new object[] { p2.ToString(), "B" } }, "t", out _);

            using (DataSetScope.Enter(store))
                await Call(tools, "bulk_create", new JObject { ["type"] = "Folder", ["set"] = set.Id, ["parentColumn"] = "Папка", ["fromColumns"] = new JObject { ["Name"] = "Имя" } });

            Assert.Equal(new Guid?[] { p1, p2 }, gateway.LastCreate.Rows.Select(r => r.ParentId).ToArray());
        }

        [Fact]
        public async Task Bulk_create_accepts_inline_rows()
        {
            var (tools, gateway, _) = Create();
            gateway.BulkApply = AllDone;

            await Call(tools, "bulk_create", new JObject
            {
                ["type"] = "Folder",
                ["parentId"] = Guid.NewGuid().ToString(),
                ["rows"] = new JArray(new JObject { ["Name"] = "Раздел 1" }, new JObject { ["Name"] = "Раздел 2", ["Code"] = 5 }),
            });

            Assert.Equal(2, gateway.LastCreate.Rows.Count);
            Assert.Equal("5", gateway.LastCreate.Rows[1].Attributes["Code"]);
        }

        [Theory]
        [InlineData("{\"type\":\"Folder\"}", "set (набор")]
        [InlineData("{\"type\":\"Folder\",\"rows\":[]}", "Нечего создавать")]
        [InlineData("{\"type\":\"Folder\",\"rows\":[{\"Name\":\"A\"}]}", "Не задан родитель")]
        [InlineData("{\"type\":\"Folder\",\"parentId\":\"x\",\"rows\":[{}]}", "не GUID")]
        public async Task Bulk_create_explains_missing_pieces(string json, string expected)
        {
            var (tools, gateway, _) = Create();

            var result = await tools.CallAsync("bulk_create", JObject.Parse(json), CancellationToken.None);

            Assert.True(result.IsError);
            Assert.Contains(expected, result.Text);
            Assert.DoesNotContain(gateway.Calls, c => c.StartsWith("plan_"));
        }

        [Fact]
        public async Task Bulk_create_refuses_more_than_the_per_call_limit()
        {
            var (tools, _, _) = Create();
            var rows = new JArray(Enumerable.Range(0, 501).Select(i => (object)new JObject { ["Name"] = "n" + i }).ToArray());

            var result = await tools.CallAsync("bulk_create", new JObject { ["type"] = "Folder", ["parentId"] = Guid.NewGuid().ToString(), ["rows"] = rows }, CancellationToken.None);

            Assert.True(result.IsError);
            Assert.Contains("не больше 500", result.Text);
        }

        [Fact]
        public async Task Edit_access_parses_grants_and_removals()
        {
            var (tools, gateway, _) = Create();
            gateway.BulkApply = AllDone;

            await Call(tools, "edit_access", new JObject
            {
                ["ids"] = new JArray(Ids(2)),
                ["add"] = new JArray(new JObject { ["who"] = "Бухгалтеры", ["level"] = "ViewEdit", ["until"] = "2027-01-01" }),
                ["remove"] = "Практиканты; Гости",
            });

            var grant = gateway.LastAccess.Add.Single();
            Assert.Equal("Бухгалтеры", grant.Who);
            Assert.Equal("ViewEdit", grant.Level);
            Assert.Equal(new DateTime(2027, 1, 1), grant.Until);
            Assert.Equal(new[] { "Практиканты", "Гости" }, gateway.LastAccess.Remove);
        }

        [Fact]
        public async Task Edit_access_needs_something_to_do_and_a_who_and_level()
        {
            var (tools, _, _) = Create();

            var empty = await tools.CallAsync("edit_access", new JObject { ["ids"] = new JArray(Ids(1)) }, CancellationToken.None);
            var noLevel = await tools.CallAsync("edit_access", new JObject { ["ids"] = new JArray(Ids(1)), ["add"] = new JArray(new JObject { ["who"] = "X" }) }, CancellationToken.None);

            Assert.Contains("Не задано, что менять", empty.Text);
            Assert.Contains("level", noLevel.Text);
        }

        [Fact]
        public async Task The_edit_group_switch_removes_all_write_tools_even_in_write_mode()
        {
            var (tools, gateway, _) = Create(groupEnabled: id => id != PilotToolGroups.Edit);

            var names = tools.ListTools().Select(t => t.Name).ToArray();
            var result = await tools.CallAsync("bulk_edit", new JObject { ["ids"] = new JArray(Ids(1)), ["delete"] = true }, CancellationToken.None);

            Assert.DoesNotContain("bulk_edit", names);
            Assert.DoesNotContain("set_attribute", names);
            Assert.Contains("search_objects", names);
            Assert.True(result.IsError);
            Assert.Empty(gateway.Calls);
        }

        private sealed class McpToolResultText
        {
            public JObject Body;
        }

        private static async Task<McpToolResultText> Call(PilotTools tools, string name, JObject args)
        {
            var result = await tools.CallAsync(name, args, CancellationToken.None);
            Assert.False(result.IsError, result.Text);
            return new McpToolResultText { Body = JObject.Parse(result.Text) };
        }
    }
}
