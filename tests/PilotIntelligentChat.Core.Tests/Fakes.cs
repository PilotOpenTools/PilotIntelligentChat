using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Mcp;
using PilotIntelligentChat.Core.Pilot;

namespace PilotIntelligentChat.Core.Tests
{
    internal sealed class RecordingSink : IChatSink
    {
        private readonly object _gate = new object();
        public List<string> Events { get; } = new List<string>();
        public StringBuilder Text { get; } = new StringBuilder();
        public StringBuilder Thoughts { get; } = new StringBuilder();
        public List<string> Errors { get; } = new List<string>();
        public List<string> Notices { get; } = new List<string>();
        public List<string> Finished { get; } = new List<string>();
        public List<ChatState> States { get; } = new List<ChatState>();
        public Func<AcpPermissionRequest, string> PermissionAnswer { get; set; } = r => null;
        public List<AcpPermissionRequest> PermissionRequests { get; } = new List<AcpPermissionRequest>();

        public string AllText
        {
            get
            {
                lock (_gate)
                    return Text.ToString();
            }
        }

        public void StateChanged(ChatState state, string detail)
        {
            lock (_gate)
                States.Add(state);
        }

        public void AssistantText(string chunk)
        {
            lock (_gate)
                Text.Append(chunk);
        }

        public void AssistantThought(string chunk)
        {
            lock (_gate)
                Thoughts.Append(chunk);
        }

        public void ToolActivity(string id, string title, string status)
        {
            lock (_gate)
                Events.Add("tool:" + id + ":" + title + ":" + status);
        }

        public void TurnFinished(string stopReason)
        {
            lock (_gate)
                Finished.Add(stopReason);
        }

        public void Error(string message)
        {
            lock (_gate)
                Errors.Add(message);
        }

        public void Notice(string message)
        {
            lock (_gate)
                Notices.Add(message);
        }

        public Task<string> AskPermissionAsync(AcpPermissionRequest request, CancellationToken cancellation)
        {
            lock (_gate)
                PermissionRequests.Add(request);
            return Task.FromResult(PermissionAnswer(request));
        }
    }

    /// <summary>HTTP-обработчик, отвечающий по заданному сценарию; запоминает тела запросов.</summary>
    internal sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<int, HttpRequestMessage, string, HttpResponseMessage> _respond;
        public List<string> Bodies { get; } = new List<string>();
        public List<HttpRequestMessage> Requests { get; } = new List<HttpRequestMessage>();
        private int _count;

        public FakeHandler(Func<int, HttpRequestMessage, string, HttpResponseMessage> respond)
        {
            _respond = respond;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync().ConfigureAwait(false);
            int index;
            lock (Bodies)
            {
                Bodies.Add(body);
                Requests.Add(request);
                index = _count++;
            }
            return _respond(index, request, body);
        }

        public static HttpResponseMessage Sse(params object[] chunks)
        {
            var sb = new StringBuilder();
            foreach (var chunk in chunks)
                sb.Append("data: ").Append(chunk is string s ? s : JObject.FromObject(chunk).ToString(Newtonsoft.Json.Formatting.None)).Append("\n\n");
            sb.Append("data: [DONE]\n\n");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sb.ToString(), new UTF8Encoding(false), "text/event-stream") };
        }

        public static object TextDelta(string text, string finish = null) =>
            new { choices = new[] { new { delta = new { content = text }, finish_reason = finish } } };

        public static object ToolDelta(int index, string id, string name, string arguments) =>
            new { choices = new[] { new { delta = new { tool_calls = new[] { new { index, id, function = new { name, arguments } } } }, finish_reason = (string)null } } };

        public static HttpResponseMessage Json(HttpStatusCode status, string json) =>
            new HttpResponseMessage(status) { Content = new StringContent(json, new UTF8Encoding(false), "application/json") };
    }

    internal sealed class FakeConfirmations : IConfirmationService
    {
        public ConfirmationDecision Decision { get; set; } = ConfirmationDecision.Approved;
        public List<ConfirmationRequest> Requests { get; } = new List<ConfirmationRequest>();
        public Action<ConfirmationRequest> OnRequest { get; set; }

        public Task<ConfirmationDecision> RequestAsync(ConfirmationRequest request, TimeSpan timeout, CancellationToken cancellation)
        {
            Requests.Add(request);
            OnRequest?.Invoke(request);
            return Task.FromResult(Decision);
        }
    }

    internal sealed class FakeGateway : IPilotGateway
    {
        public List<string> Calls { get; } = new List<string>();
        public WriteOutcome Outcome { get; set; } = new WriteOutcome { Status = WriteStatus.Synchronized, SettleMs = 30 };
        public bool ThrowNotFound { get; set; }

        /// <summary>Если задан, get_object бросает отказ с этим кодом и текстом (журнал ошибок инструментов).</summary>
        public PilotToolException ThrowInstead { get; set; }
        public int BigAttributeChars { get; set; }

        public Task<PilotUser> GetCurrentUserAsync(CancellationToken c)
        {
            Calls.Add("whoami");
            return Task.FromResult(new PilotUser { Id = Guid.Parse("11111111-1111-1111-1111-111111111111"), Login = "demo", Name = "Демо", Positions = new string[0] });
        }

        /// <summary>Что вернуть из пачечных методов: по имени метода. Нет записи: одна строка-заглушка.</summary>
        public Dictionary<string, Func<PilotTable>> Tables { get; } = new Dictionary<string, Func<PilotTable>>();

        public static PilotTable Table(string[] columns, params object[][] rows)
        {
            var table = new PilotTable { Columns = columns, Total = rows.Length };
            table.Rows.AddRange(rows);
            return table;
        }

        private Task<PilotTable> Batch(string name, string call)
        {
            Calls.Add(call);
            return Task.FromResult(Tables.TryGetValue(name, out var make)
                ? make()
                : Table(new[] { "id", "name", "type", "created", "creator", "modified" }, new object[] { Guid.NewGuid().ToString(), "Проект", "Project", "2026-01-01T00:00:00", "Демо", null }));
        }

        public ObjectQuery LastQuery { get; private set; }
        public Projection LastProjection { get; private set; }

        public Task<PilotTable> SearchTableAsync(ObjectQuery query, Projection projection, CancellationToken c)
        {
            LastQuery = query;
            LastProjection = projection;
            return Batch("search", "search:" + query.Text + ":" + query.TypeName + ":" + query.Max);
        }

        public Guid[] LastIds { get; private set; }

        public Task<PilotTable> GetObjectsTableAsync(Guid[] ids, Projection projection, CancellationToken c)
        {
            LastIds = ids;
            LastProjection = projection;
            return Batch("objects", "get_objects:" + ids.Length);
        }

        public Guid LastWalkRoot { get; private set; }
        public string LastWalkType { get; private set; }

        public Task<PilotTable> WalkTreeAsync(Guid rootId, int maxDepth, string typeName, int max, Projection projection, CancellationToken c)
        {
            LastWalkRoot = rootId;
            LastWalkType = typeName;
            LastProjection = projection;
            return Batch("walk", "walk:" + rootId + ":" + maxDepth + ":" + typeName + ":" + max);
        }

        public Task<PilotTable> FindPeopleAsync(string query, bool includeDeleted, int max, CancellationToken c) => Batch("people", "people:" + query + ":" + max);
        public Task<PilotTable> FindOrgUnitsAsync(string query, string kind, int max, CancellationToken c) => Batch("units", "units:" + query + ":" + kind);
        public Task<PilotTable> GetWorkflowAsync(string filter, string mode, CancellationToken c) => Batch("workflow", "workflow:" + filter + ":" + mode);

        public Task<PilotTable> GetHistoryAsync(Guid[] ids, int max, CancellationToken c)
        {
            LastIds = ids;
            return Batch("history", "history:" + ids.Length + ":" + max);
        }

        public Task<PilotTable> GetAccessAsync(Guid id, CancellationToken c) => Batch("access", "access:" + id);

        public BulkEditRequest LastEdit { get; private set; }
        public BulkCreateRequest LastCreate { get; private set; }
        public AccessRequest LastAccess { get; private set; }

        /// <summary>Что вернёт ApplyAsync для плана пачки; по умолчанию все приняты.</summary>
        public Func<object, WriteOutcome> BulkApply { get; set; }

        public Task<WritePlan> PlanBulkEditAsync(BulkEditRequest request, CancellationToken c)
        {
            LastEdit = request;
            Calls.Add("plan_bulk_edit:" + request.Ids.Length);
            return Task.FromResult(new WritePlan { Title = "Изменить объекты: " + request.Ids.Length, Lines = new[] { "Объектов: " + request.Ids.Length }, State = request });
        }

        public Task<WritePlan> PlanBulkCreateAsync(BulkCreateRequest request, CancellationToken c)
        {
            LastCreate = request;
            Calls.Add("plan_bulk_create:" + request.Rows.Count);
            return Task.FromResult(new WritePlan { Title = "Создать объекты: " + request.Rows.Count, Lines = new[] { "Тип: " + request.TypeName }, State = request });
        }

        public Task<WritePlan> PlanEditAccessAsync(AccessRequest request, CancellationToken c)
        {
            LastAccess = request;
            Calls.Add("plan_access:" + request.Ids.Length);
            return Task.FromResult(new WritePlan { Title = "Изменить права", Lines = new[] { "Объектов: " + request.Ids.Length }, State = request });
        }


        // ---- права, связи, подписи, задания, чаты, настройки ----

        public LinksRequest LastLinks { get; private set; }
        public SignatureRequestRequest LastSignatures { get; private set; }
        public TaskQuery LastTaskQuery { get; private set; }
        public NewTaskRequest LastNewTask { get; private set; }
        public NewWorkflowRequest LastNewWorkflow { get; private set; }
        public ChatQuery LastChatQuery { get; private set; }
        public ChatMessagesQuery LastChatMessages { get; private set; }
        public ChatSendRequest LastChatSend { get; private set; }
        public string LastWho { get; private set; }
        public string LastSettingsKey { get; private set; }

        public Task<PilotTable> GetEffectiveAccessAsync(Guid id, string who, CancellationToken c)
        {
            LastWho = who;
            return Batch("effective", "effective:" + id + ":" + who);
        }

        public Task<WritePlan> PlanEditLinksAsync(LinksRequest request, CancellationToken c)
        {
            LastLinks = request;
            Calls.Add("plan_links:" + request.Pairs.Count + ":" + request.Remove);
            return Task.FromResult(new WritePlan { Title = "Связи", Lines = new[] { "Пар: " + request.Pairs.Count }, State = request });
        }

        public Task<WritePlan> PlanRequestSignaturesAsync(SignatureRequestRequest request, CancellationToken c)
        {
            LastSignatures = request;
            Calls.Add("plan_signatures:" + request.Ids.Length);
            return Task.FromResult(new WritePlan { Title = "Подписи", Lines = new[] { request.Who + ": " + request.Role }, State = request });
        }

        public Task<PilotTable> GetSignaturesAsync(Guid[] ids, CancellationToken c)
        {
            Calls.Add("get_signatures:" + ids.Length);
            var table = new PilotTable { Columns = new[] { "objectId", "object", "fileId", "file", "signatureId", "position", "role", "requestedSigner", "signed" } };
            table.Rows.Add(new object[] { ids[0].ToString(), "Акт", Guid.NewGuid().ToString(), "акт.pdf", Guid.NewGuid().ToString(), "Главный инженер", "Утверждающий", "", false });
            table.Total = table.Rows.Count;
            return Task.FromResult(table);
        }

        public Task<PilotTable> FindTasksAsync(TaskQuery query, CancellationToken c)
        {
            LastTaskQuery = query;
            return Batch("tasks", "find_tasks:" + query.Max);
        }

        public Task<WritePlan> PlanCreateTasksAsync(NewTaskRequest request, CancellationToken c)
        {
            LastNewTask = request;
            Calls.Add("plan_task:" + request.Executors.Length);
            return Task.FromResult(new WritePlan { Title = "Задание", Lines = new[] { request.Type ?? "task" }, State = request });
        }

        public Task<WritePlan> PlanCreateWorkflowAsync(NewWorkflowRequest request, CancellationToken c)
        {
            LastNewWorkflow = request;
            Calls.Add("plan_workflow:" + request.Stages.Count);
            return Task.FromResult(new WritePlan { Title = "Процесс", Lines = new[] { request.Type ?? "workflow" }, State = request });
        }

        public Task<PilotTable> GetChatsAsync(ChatQuery query, CancellationToken c)
        {
            LastChatQuery = query;
            return Batch("chats", "chats:" + query.Max);
        }

        public Task<PilotTable> GetChatMessagesAsync(ChatMessagesQuery query, CancellationToken c)
        {
            LastChatMessages = query;
            return Batch("messages", "chat_messages:" + query.ChatId);
        }

        public Task<WritePlan> PlanChatSendAsync(ChatSendRequest request, CancellationToken c)
        {
            LastChatSend = request;
            Calls.Add("plan_chat_send:" + request.ChatId);
            return Task.FromResult(new WritePlan { Title = "Сообщение", Lines = new[] { request.Text ?? request.NewName }, State = request });
        }

        public Task<PilotTable> GetSettingsAsync(string key, CancellationToken c)
        {
            LastSettingsKey = key;
            return Batch("settings", "settings:" + key);
        }

        // ---- файлы ----

        public sealed class FakeFile
        {
            public Guid ObjectId { get; set; }
            public string ObjectName { get; set; }
            public Guid FileId { get; set; } = Guid.NewGuid();
            public string Name { get; set; }
            public byte[] Bytes { get; set; } = new byte[0];

            /// <summary>Что Pilot сообщает как md5; по умолчанию настоящая сумма содержимого.</summary>
            public string Md5 { get; set; }

            /// <summary>Исходный файл: ObjectId = дочерний объект типа File, ParentId = документ.</summary>
            public Guid? ParentId { get; set; }
        }

        public List<FakeFile> FileStore { get; } = new List<FakeFile>();
        public int FileReads { get; private set; }
        public UploadRequest LastUpload { get; private set; }

        /// <summary>Значение includeSource каждого вызова GetFilesTableAsync по порядку.</summary>
        public List<bool> IncludeSourceCalls { get; } = new List<bool>();
        public DeleteFilesRequest LastDeleteFiles { get; private set; }

        /// <summary>Подменяет сумму, которую «посчитал» CopyFileToDiskAsync (проверка несовпадения).</summary>
        public string CopiedMd5Override { get; set; }

        public FakeFile AddFile(Guid objectId, string objectName, string name, byte[] bytes)
        {
            var file = new FakeFile { ObjectId = objectId, ObjectName = objectName, Name = name, Bytes = bytes };
            FileStore.Add(file);
            return file;
        }

        private static string HexMd5(byte[] bytes)
        {
            using (var md5 = System.Security.Cryptography.MD5.Create())
                return string.Concat(md5.ComputeHash(bytes).Select(b => b.ToString("x2")));
        }

        public Task<PilotTable> GetFilesTableAsync(Guid[] ids, bool includeSource, CancellationToken c)
        {
            Calls.Add("get_files:" + ids.Length);
            IncludeSourceCalls.Add(includeSource);
            var table = new PilotTable { Columns = new[] { "objectId", "object", "fileId", "name", "size", "md5", "modified", "kind", "parentId" } };
            foreach (var f in FileStore.Where(x => ids.Contains(x.ObjectId) || (includeSource && x.ParentId.HasValue && ids.Contains(x.ParentId.Value))))
                table.Rows.Add(new object[] { f.ObjectId.ToString(), f.ObjectName, f.FileId.ToString(), f.Name, (long)f.Bytes.Length, f.Md5 ?? HexMd5(f.Bytes), "2026-01-02T03:04:05", f.ParentId.HasValue ? "source" : "file", f.ParentId?.ToString() });
            table.Total = table.Rows.Count;
            return Task.FromResult(table);
        }

        public Task<PilotTable> GetFileVersionsAsync(Guid[] ids, CancellationToken c)
        {
            Calls.Add("get_file_versions:" + ids.Length);
            var table = new PilotTable { Columns = new[] { "objectId", "object", "version", "created", "by", "reason", "fileId", "name", "size", "md5" } };
            foreach (var f in FileStore.Where(x => ids.Contains(x.ObjectId)))
                table.Rows.Add(new object[] { f.ObjectId.ToString(), f.ObjectName, "current", "2026-01-02T03:04:05Z", "Иван", "", f.FileId.ToString(), f.Name, (long)f.Bytes.Length, f.Md5 ?? HexMd5(f.Bytes) });
            table.Rows.Add(new object[] { ids[0].ToString(), "объект", "previous", "2026-01-01T03:04:05Z", "Иван", "ИИ-чат: удаление файлов", Guid.NewGuid().ToString(), "старый.pdf", 10L, "abc" });
            table.Total = table.Rows.Count;
            return Task.FromResult(table);
        }

        public Task<FileData> ReadFileAsync(Guid objectId, Guid fileId, long maxBytes, CancellationToken c)
        {
            FileReads++;
            var f = FileStore.FirstOrDefault(x => x.ObjectId == objectId && x.FileId == fileId) ?? throw new PilotToolException("Файла нет");
            if (f.Bytes.Length > maxBytes)
                return Task.FromResult(new FileData { Name = f.Name, Size = f.Bytes.Length, TooLarge = true });
            return Task.FromResult(new FileData { Name = f.Name, Size = f.Bytes.Length, Bytes = f.Bytes });
        }

        public Task<FileCopyResult> CopyFileToDiskAsync(Guid objectId, Guid fileId, string path, CancellationToken c)
        {
            var f = FileStore.FirstOrDefault(x => x.ObjectId == objectId && x.FileId == fileId) ?? throw new PilotToolException("Файла нет");
            System.IO.File.WriteAllBytes(path, f.Bytes);
            return Task.FromResult(new FileCopyResult { Bytes = f.Bytes.Length, Md5 = CopiedMd5Override ?? HexMd5(f.Bytes) });
        }

        public Task<WritePlan> PlanUploadFilesAsync(UploadRequest request, CancellationToken c)
        {
            LastUpload = request;
            Calls.Add("plan_upload:" + request.Items.Count);
            return Task.FromResult(new WritePlan { Title = "Загрузить файлы", Lines = new[] { "Файлов: " + request.Items.Count }, State = request });
        }

        public Task<WritePlan> PlanDeleteFilesAsync(DeleteFilesRequest request, CancellationToken c)
        {
            LastDeleteFiles = request;
            Calls.Add("plan_delete_files:" + request.Items.Count);
            return Task.FromResult(new WritePlan { Title = "Убрать файлы", Lines = new[] { "Файлов: " + request.Items.Count }, State = request });
        }

        /// <summary>Картинка, которую вернёт get_page_image (по умолчанию PNG 1x1).</summary>
        public PageImage PageImageResult { get; set; }

        public Guid LastImageDocument { get; private set; }
        public int LastImagePage { get; private set; }
        public double LastImageScale { get; private set; }
        public RemarkRequest LastRemarks { get; private set; }
        public PilotTable RemarksTable { get; set; }
        public bool LastRemarksGeometry { get; private set; }

        public Task<PageImage> GetPageImageAsync(Guid documentId, int page, double scale, string fileName, CancellationToken c)
        {
            LastImageDocument = documentId;
            LastImagePage = page;
            LastImageScale = scale;
            Calls.Add("page_image:" + documentId + ":" + page);
            if (PageImageResult != null)
                return Task.FromResult(PageImageResult);
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
            return Task.FromResult(new PageImage { Png = png, FileName = fileName ?? "doc.xps", Page = page, Pages = 3, PixelWidth = 1, PixelHeight = 1, Scale = scale, PageWidth = 793, PageHeight = 1122 });
        }

        public Task<PilotTable> GetRemarksAsync(Guid[] documentIds, bool withGeometry, CancellationToken c)
        {
            LastRemarksGeometry = withGeometry;
            Calls.Add("get_remarks:" + documentIds.Length);
            if (RemarksTable != null)
                return Task.FromResult(RemarksTable);
            var table = new PilotTable { Columns = new[] { "remarkId", "documentId", "document", "type", "text", "author", "created", "format", "pages", "shapes", "current" } };
            foreach (var id in documentIds)
                table.Rows.Add(new object[] { Guid.NewGuid().ToString(), id.ToString(), "Док", "doc_issue", "Исправить", "Автор", "2026-01-02T03:04:05", "markup", "1", "rectangle p1", true });
            table.Total = table.Rows.Count;
            return Task.FromResult(table);
        }

        /// <summary>Если задано, план замечаний «делать нечего» (все такие замечания уже есть).</summary>
        public string RemarksNothingToDo { get; set; }

        public Task<WritePlan> PlanAddRemarksAsync(RemarkRequest request, CancellationToken c)
        {
            LastRemarks = request;
            Calls.Add("plan_remarks:" + request.Items.Count);
            return Task.FromResult(new WritePlan { Title = "Замечания", Lines = new[] { "Замечаний: " + request.Items.Count }, State = request, NothingToDo = RemarksNothingToDo });
        }

        public SaveReportRequest LastSaveReport { get; private set; }

        public Task<WritePlan> PlanSaveReportAsync(SaveReportRequest request, CancellationToken c)
        {
            LastSaveReport = request;
            Calls.Add("plan_save_report");
            return Task.FromResult(new WritePlan
            {
                Title = request.ObjectId == null ? "Создать отчёт" : "Сохранить отчёт новой версией",
                Lines = new[] { "Отчёт: " + request.Name }.Concat(request.Summary ?? new string[0]).ToArray(),
                State = request,
            });
        }

        public Task<PilotTable> GetRelationsAsync(Guid id, CancellationToken c) => Batch("relations", "relations:" + id);

        /// <summary>Дополнительные атрибуты, которые get_object вернёт у любого объекта.</summary>
        public Dictionary<string, object> ObjectAttributes { get; } = new Dictionary<string, object>();

        public Task<ObjectDetails> GetObjectAsync(Guid id, CancellationToken c)
        {
            Calls.Add("get_object:" + id);
            if (ThrowInstead != null)
                throw ThrowInstead;
            if (ThrowNotFound)
                throw new PilotToolException("Объект не найден или нет доступа");
            var attributes = new Dictionary<string, object> { ["Code"] = BigAttributeChars > 0 ? new string('x', BigAttributeChars) : "A-1" };
            foreach (var pair in ObjectAttributes)
                attributes[pair.Key] = pair.Value;
            return Task.FromResult(new ObjectDetails { Id = id, Name = "Объект", Type = "Project", Attributes = attributes });
        }

        public Task<ChildrenOutcome> GetChildrenAsync(Guid id, int max, CancellationToken c)
        {
            Calls.Add("get_children:" + id + ":" + max);
            return Task.FromResult(new ChildrenOutcome { Total = 0, Items = new ObjectBrief[0] });
        }

        public Task<ObjectBrief[]> GetPathAsync(Guid id, CancellationToken c) => Task.FromResult(new ObjectBrief[0]);

        public SelectionInfo Selection { get; set; } = new SelectionInfo { ActiveTab = "Обозреватель", Selected = new SelectedObject[0], AllSelectedIds = new Guid[0] };

        public Task<SelectionInfo> GetSelectionAsync(CancellationToken c)
        {
            Calls.Add("get_selection");
            return Task.FromResult(Selection);
        }

        public Guid[] PickedObjects { get; set; } = new Guid[0];
        public PilotTable PickedOrgUnits { get; set; } = new PilotTable { Columns = new[] { "id" } };
        public PickObjectsRequest LastPickObjects { get; private set; }
        public PickOrgUnitsRequest LastPickOrgUnits { get; private set; }
        public ShowInClientRequest LastShow { get; private set; }
        public OpenDialogRequest LastDialog { get; private set; }
        public string[] LastNotify { get; private set; }

        public Task<Guid[]> PickObjectsAsync(PickObjectsRequest request, CancellationToken c)
        {
            LastPickObjects = request;
            Calls.Add("pick_objects");
            return Task.FromResult(PickedObjects);
        }

        public Task<PilotTable> PickOrgUnitsAsync(PickOrgUnitsRequest request, CancellationToken c)
        {
            LastPickOrgUnits = request;
            Calls.Add("pick_org_units");
            return Task.FromResult(PickedOrgUnits);
        }

        public Task<string> ShowInClientAsync(ShowInClientRequest request, CancellationToken c)
        {
            LastShow = request;
            Calls.Add("show_in_client");
            return Task.FromResult("показано");
        }

        public Task<string> OpenDialogAsync(OpenDialogRequest request, CancellationToken c)
        {
            LastDialog = request;
            Calls.Add("open_dialog:" + request.Kind);
            return Task.FromResult("открыто");
        }

        public Task NotifyAsync(string title, string message, string icon, CancellationToken c)
        {
            LastNotify = new[] { title, message, icon };
            Calls.Add("notify");
            return Task.FromResult(0);
        }

        public Task<TypeInfo> GetTypeAsync(string name, CancellationToken c) => Task.FromResult(new TypeInfo { Name = name, Attributes = new AttributeInfo[0] });

        public Task<TypeBrief[]> ListTypesAsync(CancellationToken c) => Task.FromResult(new[] { new TypeBrief { Name = "Project", Title = "Проект" } });

        public Task<WritePlan> PlanSetAttributeAsync(Guid id, string attribute, string value, CancellationToken c)
        {
            Calls.Add("plan_set:" + id + ":" + attribute + ":" + value);
            return Task.FromResult(new WritePlan { Title = "Изменить атрибут", Lines = new[] { attribute + " → " + value }, State = "set" });
        }

        public Task<WriteOutcome> ApplyAsync(WritePlan plan, CancellationToken c)
        {
            Calls.Add("apply:" + (plan.State is string ? plan.State : plan.State.GetType().Name));
            if (BulkApply != null && !(plan.State is string))
                return Task.FromResult(BulkApply(plan.State));
            return Task.FromResult(Outcome);
        }

        public Task<WritePlan> PlanCreateObjectAsync(Guid parentId, string typeName, IDictionary<string, string> attributes, CancellationToken c)
        {
            Calls.Add("plan_create:" + parentId + ":" + typeName);
            return Task.FromResult(new WritePlan { Title = "Создать объект", Lines = new[] { typeName }, State = "create" });
        }
    }
}
