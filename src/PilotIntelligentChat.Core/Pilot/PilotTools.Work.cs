using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Mcp;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>Задания и процессы, чаты, настройки клиента. Группа выключена по умолчанию: чаты и настройки личные.</summary>
    public sealed partial class PilotTools
    {
        private const int MaxTaskRows = 500;
        private const int MaxChatMessages = 500;
        private const int MaxChatTextChars = 4000;

        private IEnumerable<ToolEntry> WorkEntries()
        {
            const string g = PilotToolGroups.Work;

            yield return ReadTool(g, "find_tasks",
                "Задания Pilot, доступные пользователю: название, состояние, инициатор, исполнитель, срок, вложения. Фильтры: слова, executor и initiator (логин, имя или me), state (Assigned, InProgress, OnValidation, Completed, Revoked), tag, сроки, вложение. Ответ набором sN.",
                Schema(new JObject
                {
                    ["query"] = Str("Слова из названия и описания"),
                    ["executor"] = Str("Исполнитель: логин, имя, id или me"),
                    ["initiator"] = Str("Инициатор"),
                    ["state"] = Str("Assigned, InProgress, OnValidation, Completed или Revoked"),
                    ["tag"] = Str("Тег"),
                    ["deadlineFrom"] = Str("Срок не раньше, 2026-12-31"),
                    ["deadlineTo"] = Str("Срок не позже"),
                    ["createdFrom"] = Str("Создано не раньше"),
                    ["createdTo"] = Str("Создано не позже"),
                    ["attached"] = Str("GUID объекта-вложения"),
                    ["max"] = Num("До 500, по умолчанию 50"),
                }), FindTasksAsync);

            yield return ReadTool(g, "chat_list",
                "Чаты пользователя: название, вид (personal, group, object), участники, последнее сообщение, непрочитанные, связанные объекты. Фильтры: query (в названии), kind, member (логин, имя, id), object (чаты объекта). Ответ набором sN.",
                Schema(new JObject
                {
                    ["query"] = Str("Часть названия чата"),
                    ["kind"] = Str("personal, group или object"),
                    ["member"] = Str("Участник: логин, имя или id"),
                    ["object"] = Str("GUID объекта: чаты, связанные с ним"),
                    ["max"] = Num("До 100, по умолчанию 30"),
                }), ChatListAsync);

            yield return ReadTool(g, "chat_read",
                "Сообщения чата за период (новые первыми): автор, время, текст, вложения. Без chat и с query: поиск по последним чатам. members=true: участники чата. Ответ набором sN.",
                Schema(new JObject
                {
                    ["chat"] = Str("GUID чата из chat_list"),
                    ["query"] = Str("Фильтр по тексту сообщений"),
                    ["from"] = Str("Не раньше, 2026-12-31"),
                    ["to"] = Str("Не позже"),
                    ["max"] = Num("До " + MaxChatMessages + ", по умолчанию 50"),
                    ["members"] = Flag("Вернуть участников чата вместо сообщений"),
                }), ChatReadAsync);

            yield return ReadTool(g, "get_settings",
                "Настройки клиента Pilot: личные и общие по ключу, без ключа значения известных ключей (избранное, фильтры заданий, расширения и т.п.). Длинные значения обрезаются.",
                Schema(new JObject { ["key"] = Str("Ключ настройки; пусто: известные ключи клиента") }),
                async (args, ct) => TableResult(await _gateway.GetSettingsAsync(Optional(args, "key"), ct).ConfigureAwait(false), "Настройки", 50));

            yield return WriteTool(g, "create_task",
                "Создать задание: каждому исполнителю своё. executors: должности или пользователи (название, логин, id; find_org_units, find_people). Срок и вложения (объекты Pilot) по желанию. Одна карточка подтверждения.",
                Schema(new JObject
                {
                    ["title"] = Str("Название задания"),
                    ["description"] = Str("Описание"),
                    ["executors"] = StrList("Исполнители: должность, пользователь или id"),
                    ["deadline"] = Str("Срок, 2026-12-31 или с временем"),
                    ["attachments"] = StrList("GUID объектов-вложений"),
                    ["kind"] = Str("Task (по умолчанию), Agreement (согласование) или Acquaintance (ознакомление)"),
                    ["auditors"] = StrList("Контролирующие: должности"),
                    ["tags"] = StrList("Теги"),
                    ["dryRun"] = Flag("Только показать, что будет создано"),
                }, "title", "executors"), CreateTaskAsync);

            yield return WriteTool(g, "create_workflow",
                "Создать процесс: название, описание, вложения и стадии по порядку; в каждой стадии executors (должности) и kind. Одна карточка подтверждения.",
                Schema(new JObject
                {
                    ["title"] = Str("Название процесса"),
                    ["description"] = Str("Описание"),
                    ["attachments"] = StrList("GUID объектов-вложений"),
                    ["stages"] = new JObject
                    {
                        ["type"] = "array",
                        ["description"] = "Стадии: {executors: [должности], kind: Task|Agreement|Acquaintance}",
                        ["items"] = new JObject { ["type"] = "object" },
                    },
                    ["dryRun"] = Flag("Только показать, что будет создано"),
                }, "title", "stages"), CreateWorkflowAsync);

            yield return WriteTool(g, "chat_send",
                "Написать в чат от вашего имени или создать чат. chat: существующий чат (chat_list), либо newName и members для нового (kind group, personal или object с objects). replyTo добавляет цитату сообщения; править и удалять сообщения SDK не умеет. Одна карточка подтверждения.",
                Schema(new JObject
                {
                    ["chat"] = Str("GUID чата"),
                    ["text"] = Str("Текст сообщения"),
                    ["replyTo"] = Str("GUID сообщения для цитаты"),
                    ["newName"] = Str("Название нового чата"),
                    ["newDescription"] = Str("Описание нового чата"),
                    ["kind"] = Str("Вид нового чата: group (по умолчанию), personal, object"),
                    ["members"] = StrList("Участники нового чата: логин, имя или id"),
                    ["objects"] = StrList("GUID объектов: связать с новым чатом"),
                    ["dryRun"] = Flag("Только показать, что будет отправлено"),
                }), ChatSendAsync);
        }

        private async Task<McpToolResult> FindTasksAsync(JObject args, CancellationToken ct)
        {
            var query = new TaskQuery
            {
                Text = Optional(args, "query"),
                Executor = Optional(args, "executor"),
                Initiator = Optional(args, "initiator"),
                State = Optional(args, "state"),
                Tag = Optional(args, "tag"),
                DeadlineFrom = Date(args, "deadlineFrom"),
                DeadlineTo = Date(args, "deadlineTo", true),
                CreatedFrom = Date(args, "createdFrom"),
                CreatedTo = Date(args, "createdTo", true),
                Max = Clamp(Int(args, "max", 50), 1, MaxTaskRows),
            };
            var attached = Optional(args, "attached");
            if (attached != null)
            {
                if (!Guid.TryParse(attached, out var id))
                    throw new PilotToolException("Параметр attached не GUID");
                query.Attached = id;
            }
            var table = await _gateway.FindTasksAsync(query, ct).ConfigureAwait(false);
            return TableResult(table, "Задания");
        }

        private async Task<McpToolResult> ChatListAsync(JObject args, CancellationToken ct)
        {
            var kind = Optional(args, "kind");
            if (kind != null && !new[] { "personal", "group", "object" }.Contains(kind.ToLowerInvariant()))
                throw new PilotToolException("kind: personal, group или object.");
            var query = new ChatQuery
            {
                Text = Optional(args, "query"),
                Kind = kind?.ToLowerInvariant(),
                Member = Optional(args, "member"),
                Max = Clamp(Int(args, "max", 30), 1, 100),
            };
            var obj = Optional(args, "object");
            if (obj != null)
            {
                if (!Guid.TryParse(obj, out var id))
                    throw new PilotToolException("Параметр object не GUID");
                query.Object = id;
            }
            return TableResult(await _gateway.GetChatsAsync(query, ct).ConfigureAwait(false), "Чаты");
        }

        private async Task<McpToolResult> ChatReadAsync(JObject args, CancellationToken ct)
        {
            var query = new ChatMessagesQuery
            {
                Text = Optional(args, "query"),
                From = Date(args, "from"),
                To = Date(args, "to", true),
                Max = Clamp(Int(args, "max", 50), 1, MaxChatMessages),
                Members = Bool(args, "members", false),
            };
            var chat = Optional(args, "chat");
            if (chat != null)
            {
                if (!Guid.TryParse(chat, out var id))
                    throw new PilotToolException("Параметр chat не GUID");
                query.ChatId = id;
            }
            if (query.ChatId == null && (query.Members || query.Text == null))
                throw new PilotToolException("Укажи chat (GUID из chat_list) или query для поиска по последним чатам.");
            return TableResult(await _gateway.GetChatMessagesAsync(query, ct).ConfigureAwait(false), query.Members ? "Участники чата" : "Сообщения чата");
        }

        private async Task<McpToolResult> CreateTaskAsync(JObject args, CancellationToken ct)
        {
            var request = new NewTaskRequest
            {
                Title = Required(args, "title"),
                Description = Optional(args, "description"),
                Executors = Strings(args, "executors"),
                Deadline = Date(args, "deadline"),
                Attachments = Guids(args, "attachments"),
                Kind = Optional(args, "kind"),
                Auditors = Strings(args, "auditors"),
                Tags = Strings(args, "tags"),
            };
            if (request.Executors.Length == 0)
                throw new PilotToolException("Не заданы исполнители: executors (должности или пользователи).");
            if (request.Kind != null && !new[] { "task", "agreement", "acquaintance" }.Contains(request.Kind.ToLowerInvariant()))
                throw new PilotToolException("kind: Task, Agreement или Acquaintance.");
            return await WriteAsync(() => _gateway.PlanCreateTasksAsync(request, ct), "create_task", ct, Bool(args, "dryRun", false)).ConfigureAwait(false);
        }

        private async Task<McpToolResult> CreateWorkflowAsync(JObject args, CancellationToken ct)
        {
            var request = new NewWorkflowRequest
            {
                Title = Required(args, "title"),
                Description = Optional(args, "description"),
                Attachments = Guids(args, "attachments"),
            };
            if (!(args["stages"] is JArray stages) || stages.Count == 0)
                throw new PilotToolException("Не заданы стадии: stages [{executors, kind}].");
            foreach (var token in stages)
            {
                if (!(token is JObject stage))
                    throw new PilotToolException("В stages нужны объекты {executors, kind}.");
                var executors = Strings(stage, "executors");
                if (executors.Length == 0)
                    throw new PilotToolException("В каждой стадии нужны executors.");
                var kind = Optional(stage, "kind");
                if (kind != null && !new[] { "task", "agreement", "acquaintance" }.Contains(kind.ToLowerInvariant()))
                    throw new PilotToolException("kind стадии: Task, Agreement или Acquaintance.");
                request.Stages.Add(new StageRequest { Executors = executors, Kind = kind });
            }
            return await WriteAsync(() => _gateway.PlanCreateWorkflowAsync(request, ct), "create_workflow", ct, Bool(args, "dryRun", false)).ConfigureAwait(false);
        }

        private async Task<McpToolResult> ChatSendAsync(JObject args, CancellationToken ct)
        {
            var request = new ChatSendRequest
            {
                Text = Optional(args, "text"),
                NewName = Optional(args, "newName"),
                NewDescription = Optional(args, "newDescription"),
                NewKind = Optional(args, "kind")?.ToLowerInvariant(),
                Members = Strings(args, "members"),
                Objects = Guids(args, "objects"),
            };
            var chat = Optional(args, "chat");
            if (chat != null)
            {
                if (!Guid.TryParse(chat, out var id))
                    throw new PilotToolException("Параметр chat не GUID");
                request.ChatId = id;
            }
            var reply = Optional(args, "replyTo");
            if (reply != null)
            {
                if (!Guid.TryParse(reply, out var id))
                    throw new PilotToolException("Параметр replyTo не GUID");
                request.ReplyTo = id;
            }
            if (request.ChatId == null && request.NewName == null && request.NewKind != "personal")
                throw new PilotToolException("Укажи chat (GUID из chat_list) или newName для нового чата.");
            if (request.ChatId != null && (request.NewName != null || request.Members.Length > 0))
                throw new PilotToolException("chat и newName вместе нельзя: либо пишем в существующий чат, либо создаём новый.");
            if (request.NewKind != null && !new[] { "group", "personal", "object" }.Contains(request.NewKind))
                throw new PilotToolException("kind: group, personal или object.");
            if (string.IsNullOrWhiteSpace(request.Text) && request.ChatId != null)
                throw new PilotToolException("Не задан text.");
            if (request.Text != null && request.Text.Length > MaxChatTextChars)
                throw new PilotToolException("Текст сообщения длиннее " + MaxChatTextChars + " знаков: раздели на части.");
            return await WriteAsync(() => _gateway.PlanChatSendAsync(request, ct), "chat_send", ct, Bool(args, "dryRun", false)).ConfigureAwait(false);
        }

        private static Guid[] Guids(JObject args, string name)
        {
            var list = new List<Guid>();
            foreach (var raw in Strings(args, name))
            {
                if (!Guid.TryParse(raw, out var id))
                    throw new PilotToolException("В " + name + " есть не GUID: «" + raw + "».");
                list.Add(id);
            }
            return list.Distinct().ToArray();
        }
    }
}
