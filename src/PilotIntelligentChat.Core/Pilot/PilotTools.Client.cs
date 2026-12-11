using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Mcp;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>
    /// Контекст клиента: то, чего нет у обычного MCP-сервера. Что выбрано и открыто у пользователя, окна выбора объектов и подразделений,
    /// переходы в обозревателе, штатные окна клиента и уведомления. Инструменты ничего не пишут сами: решает пользователь кнопками окон,
    /// поэтому они доступны и в режиме «только чтение».
    /// </summary>
    public sealed partial class PilotTools
    {
        public static readonly string[] ClientTabs = { "docs", "reports", "chats", "tasks", "calendar", "xps_merger" };
        public static readonly string[] DialogKinds = { "edit", "sharing", "create", "task" };
        private const int MaxSharingObjects = 200;
        private const int MaxNotifyLength = 300;

        private IEnumerable<ToolEntry> ClientEntries()
        {
            const string g = PilotToolGroups.Client;

            yield return ReadTool(g, "get_client_context",
                "Что сейчас у пользователя в клиенте: выбранные объекты (isContext: выбрана сама папка), открытый в просмотрщике документ, выбранные задания и замечания, вкладки, вид клиента, тема. " +
                "Данные из последнего события клиента (capturedAt): если выбор мог измениться, попроси кликнуть заново.",
                Schema(new JObject { ["asSet"] = Flag("Выбранные объекты положить в набор sN для массовых инструментов") }),
                GetClientContextAsync);

            var pick = new JObject
            {
                ["caption"] = Str("Заголовок окна"),
                ["okButton"] = Str("Надпись кнопки"),
                ["info"] = Str("Подсказка: что выбрать"),
                ["multi"] = Flag("Несколько объектов (по умолчанию да)"),
                ["types"] = StrList("Только объекты этих типов (имена из list_types)"),
                ["startIn"] = Str("GUID папки, где открыть окно"),
            };
            yield return ReadTool(g, "pick_objects",
                "Окно выбора объектов Pilot у пользователя: когда объект проще показать, чем назвать. Ждёт выбора. Ответ набором sN; cancelled: ничего не выбрано, окно не повторяй.",
                Schema(pick), PickObjectsAsync);

            yield return ReadTool(g, "pick_org_units",
                "Окно выбора подразделений и должностей у пользователя (права, исполнители, согласующие). Ответ как у find_org_units; cancelled: ничего не выбрано.",
                Schema(new JObject
                {
                    ["caption"] = Str("Заголовок окна"),
                    ["okButton"] = Str("Надпись кнопки"),
                    ["multi"] = Flag("Несколько (по умолчанию да)"),
                    ["kind"] = Str("position, unit или any (по умолчанию)"),
                }), PickOrgUnitsAsync);

            yield return ReadTool(g, "show_in_client",
                "Показать пользователю в клиенте: объект в обозревателе (id), стандартную вкладку (tab) или открытую вкладку по заголовку (activateTab). Нужно одно из трёх.",
                Schema(new JObject
                {
                    ["id"] = Str("GUID объекта"),
                    ["version"] = Str("Время создания версии в ISO, по умолчанию последняя"),
                    ["newTab"] = Flag("В новой вкладке"),
                    ["tab"] = Str(string.Join(", ", ClientTabs)),
                    ["activateTab"] = Str("Заголовок открытой вкладки (tabs у get_client_context)"),
                }), ShowInClientAsync);

            var dialog = new JObject
            {
                ["kind"] = Str(string.Join(", ", DialogKinds)),
                ["id"] = Str("GUID объекта (edit) или задания (task)"),
                ["parent"] = Str("GUID родителя (create)"),
                ["type"] = Str("Имя типа нового объекта (create)"),
                ["preview"] = Flag("С предпросмотром документа"),
                ["readOnly"] = Flag("Только просмотр (task)"),
            };
            AddObjectSelectors(dialog);
            yield return ReadTool(g, "open_dialog",
                "Штатное окно клиента, где данные меняет сам пользователь: edit (карточка), sharing (права: id, ids или set), create (новый объект: parent, type), task (карточка задания). Сам ничего не пишет.",
                Schema(dialog, "kind"), OpenDialogAsync);

            yield return ReadTool(g, "notify_user",
                "Всплывающее уведомление клиента: после долгой работы, когда пользователь мог отойти от чата. До " + MaxNotifyLength + " символов.",
                Schema(new JObject
                {
                    ["message"] = Str("Текст"),
                    ["title"] = Str("По умолчанию название чата"),
                    ["icon"] = Str("info (по умолчанию), warning, error"),
                }, "message"), NotifyAsync);
        }

        private async Task<McpToolResult> GetClientContextAsync(JObject args, CancellationToken ct)
        {
            var info = await _gateway.GetSelectionAsync(ct).ConfigureAwait(false);
            if (!Bool(args, "asSet", false))
                return McpToolResult.Ok(info);

            var ids = (info.AllSelectedIds ?? new Guid[0]).Distinct().ToArray();
            var answer = JObject.Parse(ToolJson.Serialize(info));
            if (ids.Length == 0)
            {
                answer["note"] = "В обозревателе ничего не выбрано, набор не создан.";
                return McpToolResult.Ok(answer.ToString(Newtonsoft.Json.Formatting.None));
            }
            if (ids.Length > MaxObjectsPerCall)
                throw new PilotToolException("Выбрано " + ids.Length + " объектов, в набор попадает не больше " + MaxObjectsPerCall + ". Попроси пользователя выбрать меньше.");

            var table = await _gateway.GetObjectsTableAsync(ids, ProjectionOf(new JObject()), ct).ConfigureAwait(false);
            answer["selectedSet"] = DataSetPublisher.Publish(table.Columns, table.Rows, "Выбрано пользователем (" + ids.Length + ")", 10, table.Note);
            return McpToolResult.Ok(answer.ToString(Newtonsoft.Json.Formatting.None));
        }

        private async Task<McpToolResult> PickObjectsAsync(JObject args, CancellationToken ct)
        {
            var request = new PickObjectsRequest
            {
                Caption = Optional(args, "caption"),
                OkButton = Optional(args, "okButton"),
                Info = Optional(args, "info"),
                Multi = Bool(args, "multi", true),
                Types = Strings(args, "types"),
            };
            var start = Optional(args, "startIn");
            if (start != null)
            {
                if (!Guid.TryParse(start, out var parsed))
                    throw new PilotToolException("Параметр startIn не GUID");
                request.StartIn = parsed;
            }

            var ids = await _gateway.PickObjectsAsync(request, ct).ConfigureAwait(false);
            if (ids == null || ids.Length == 0)
                return McpToolResult.Ok(new { cancelled = true, hint = "Пользователь закрыл окно, ничего не выбрав. Не открывай окно снова, спроси, что ему нужно." });

            var table = await _gateway.GetObjectsTableAsync(ids.Distinct().ToArray(), ProjectionOf(new JObject()), ct).ConfigureAwait(false);
            return TableResult(table, "Выбрано в окне (" + ids.Length + ")");
        }

        private async Task<McpToolResult> PickOrgUnitsAsync(JObject args, CancellationToken ct)
        {
            var kind = (Optional(args, "kind") ?? "any").ToLowerInvariant();
            if (kind != "any" && kind != "position" && kind != "unit")
                throw new PilotToolException("kind: position, unit или any.");

            var table = await _gateway.PickOrgUnitsAsync(new PickOrgUnitsRequest
            {
                Caption = Optional(args, "caption"),
                OkButton = Optional(args, "okButton"),
                Multi = Bool(args, "multi", true),
                Kind = kind,
            }, ct).ConfigureAwait(false);

            if (table == null || table.Rows.Count == 0)
                return McpToolResult.Ok(new { cancelled = true, hint = "Пользователь закрыл окно, ничего не выбрав. Не открывай окно снова, спроси, что ему нужно." });
            return TableResult(table, "Выбрано в окне (" + table.Rows.Count + ")");
        }

        private async Task<McpToolResult> ShowInClientAsync(JObject args, CancellationToken ct)
        {
            var id = Optional(args, "id");
            var tab = Optional(args, "tab");
            var activate = Optional(args, "activateTab");
            var given = new[] { id, tab, activate }.Count(v => v != null);
            if (given != 1)
                throw new PilotToolException("Нужно ровно одно из трёх: id (объект), tab (стандартная вкладка) или activateTab (заголовок открытой вкладки).");

            var request = new ShowInClientRequest { NewTab = Bool(args, "newTab", false), ActivateTab = activate };
            if (id != null)
            {
                request.ObjectId = GuidArg(args, "id");
                request.Version = Date(args, "version");
            }
            else if (tab != null)
            {
                var normalized = tab.Trim().ToLowerInvariant();
                if (!ClientTabs.Contains(normalized))
                    throw new PilotToolException("tab: " + string.Join(", ", ClientTabs) + ".");
                request.Tab = normalized;
            }

            var done = await _gateway.ShowInClientAsync(request, ct).ConfigureAwait(false);
            return McpToolResult.Ok(new { shown = true, done });
        }

        private async Task<McpToolResult> OpenDialogAsync(JObject args, CancellationToken ct)
        {
            var kind = (Required(args, "kind")).ToLowerInvariant();
            if (!DialogKinds.Contains(kind))
                throw new PilotToolException("kind: " + string.Join(", ", DialogKinds) + ".");

            var request = new OpenDialogRequest { Kind = kind, Preview = Bool(args, "preview", false), ReadOnly = Bool(args, "readOnly", false) };
            switch (kind)
            {
                case "edit":
                case "task":
                    request.Ids = new[] { GuidArg(args, "id") };
                    break;
                case "sharing":
                    request.Ids = ObjectIds(args, MaxSharingObjects);
                    break;
                case "create":
                    request.ParentId = GuidArg(args, "parent");
                    request.TypeName = Required(args, "type");
                    break;
            }

            var done = await _gateway.OpenDialogAsync(request, ct).ConfigureAwait(false);
            return McpToolResult.Ok(new { opened = true, done, hint = "Окно открыто у пользователя. Что он изменил, видно только после его действий: проверь get_object." });
        }

        private async Task<McpToolResult> NotifyAsync(JObject args, CancellationToken ct)
        {
            var message = Required(args, "message").Trim();
            if (message.Length > MaxNotifyLength)
                throw new PilotToolException("Уведомление длиннее " + MaxNotifyLength + " символов: сократи.");
            var icon = (Optional(args, "icon") ?? "info").ToLowerInvariant();
            if (icon != "info" && icon != "warning" && icon != "error")
                throw new PilotToolException("icon: info, warning или error.");

            await _gateway.NotifyAsync(Optional(args, "title"), message, icon, ct).ConfigureAwait(false);
            return McpToolResult.Ok(new { notified = true });
        }
    }
}
