using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>Ошибка, текст которой безопасно показать модели и пользователю («объект не найден», «нет такого атрибута»).</summary>
    public sealed class PilotToolException : Exception
    {
        public PilotToolException(string message) : base(message)
        {
        }

        public PilotToolException(string message, string code) : base(message)
        {
            Code = code;
        }

        /// <summary>Короткий код причины для журнала чата (например, «load-timeout»); пусто у обычных отказов.</summary>
        public string Code { get; }
    }

    public sealed class PilotUser
    {
        public Guid? Id { get; set; }
        public string Login { get; set; }
        public string Name { get; set; }
        public bool IsAdmin { get; set; }
        public string[] Positions { get; set; }
        /// <summary>Идентификатор базы. Это не идентификатор объекта: деревом он не пользуется.</summary>
        public Guid DatabaseId { get; set; }

        /// <summary>Идентификатор корневого объекта дерева: с него начинается обход через get_children.</summary>
        public Guid? RootId { get; set; }
    }

    public sealed class ObjectBrief
    {
        public int? Children { get; set; }
        public int? Files { get; set; }
        public Guid Id { get; set; }
        public string Name { get; set; }
        public string Type { get; set; }

        /// <summary>Заголовок типа («Проект», «Папка проектов»): по нему понятно, что за объект, без лишнего запроса get_object.</summary>
        public string TypeTitle { get; set; }

        /// <summary>Объект не существует или к нему нет доступа.</summary>
        public bool? Missing { get; set; }
    }

    public sealed class ChildrenOutcome
    {
        public int Total { get; set; }
        public ObjectBrief[] Items { get; set; }
    }

    public sealed class FileInfoDto
    {
        public string Name { get; set; }
        public long Size { get; set; }

        /// <summary>Контрольная сумма из метаданных: по ней находят одинаковые файлы, не скачивая их.</summary>
        public string Md5 { get; set; }
    }

    public sealed class ObjectDetails
    {
        public Guid Id { get; set; }
        public string Name { get; set; }
        public string Type { get; set; }
        public string TypeTitle { get; set; }
        public Guid ParentId { get; set; }
        public int Children { get; set; }
        public string Created { get; set; }
        public string Creator { get; set; }
        public string Modified { get; set; }
        public string ModifiedBy { get; set; }
        public string State { get; set; }

        /// <summary>Кто заблокировал файлы объекта (пусто, если не заблокирован).</summary>
        public string LockedBy { get; set; }

        /// <summary>Подписчики на уведомления об изменениях объекта (не больше 20, остальное счётчиком).</summary>
        public string[] Subscribers { get; set; }

        public string Sync { get; set; }
        public IDictionary<string, object> Attributes { get; set; }
        public FileInfoDto[] Files { get; set; }
    }

    public sealed class AttributeInfo
    {
        public string Name { get; set; }
        public string Title { get; set; }
        public string Type { get; set; }
        public bool Obligatory { get; set; }
        public bool Service { get; set; }
    }

    public sealed class TypeInfo
    {
        public string Name { get; set; }
        public string Title { get; set; }

        /// <summary>Схема состояний (workflow) типа, если есть: названия состояний и переходов смотри get_workflow_states.</summary>
        public string StateMachine { get; set; }

        public AttributeInfo[] Attributes { get; set; }
    }

    public sealed class TypeBrief
    {
        public string Name { get; set; }
        public string Title { get; set; }
    }

    public sealed class SelectedObject
    {
        public Guid Id { get; set; }
        public string Name { get; set; }
        public string Type { get; set; }
    }

    public sealed class SelectionInfo
    {
        public string ActiveTab { get; set; }
        public SelectedObject[] Selected { get; set; }

        /// <summary>Сколько объектов выбрано всего: в Selected не больше 100.</summary>
        public int SelectedTotal { get; set; }

        /// <summary>Id всех выбранных объектов (для набора результатов); в ответ модели не попадает.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public Guid[] AllSelectedIds { get; set; }

        /// <summary>Откуда взято выделение (панель инструментов, контекстное меню) и когда: в SDK нет сервиса выделения.</summary>
        public string Source { get; set; }

        /// <summary>Когда клиент прислал последний выбор: UTC с суффиксом Z.</summary>
        public string CapturedAt { get; set; }

        /// <summary>true: в обозревателе выбрана сама открытая папка, а не элементы списка (ObjectsViewContext.IsContext).</summary>
        public bool? IsContext { get; set; }

        /// <summary>Заголовки всех открытых вкладок клиента.</summary>
        public string[] Tabs { get; set; }

        /// <summary>Документ, открытый в просмотрщике (последний контекст XpsRenderContext).</summary>
        public OpenDocumentInfo Document { get; set; }

        /// <summary>Выбранные в списке заданий клиента.</summary>
        public SelectedObject[] SelectedTasks { get; set; }

        /// <summary>Когда клиент последний раз прислал выбор заданий: список заданий не шлёт событий, значение может быть старым.</summary>
        public string SelectedTasksAt { get; set; }

        /// <summary>Выбранные в списке замечаний документа.</summary>
        public SelectedObject[] SelectedRemarks { get; set; }

        public string SelectedRemarksAt { get; set; }

        public ClientBrief Client { get; set; }
    }

    public sealed class OpenDocumentInfo
    {
        public Guid Id { get; set; }
        public string Name { get; set; }
        public string Type { get; set; }

        /// <summary>Версия файла, выбранная в просмотрщике (время создания снимка), если не последняя.</summary>
        public string Version { get; set; }

        public bool Loaded { get; set; }
        public string CapturedAt { get; set; }
    }

    public sealed class ClientBrief
    {
        /// <summary>Вид клиента: Ice, IceEnterprise, ThreeDStorage, Ecm, Bim.</summary>
        public string Kind { get; set; }

        /// <summary>Тема клиента: Jedi (светлая) или Sith (тёмная).</summary>
        public string Theme { get; set; }

        public string Database { get; set; }
        public string Server { get; set; }

        /// <summary>Смещение часового пояса пользователя от UTC (+03:00): время в ответах инструментов в UTC, пользователю его называют в этом поясе.</summary>
        public string UtcOffset { get; set; }

        /// <summary>Часовой пояс компьютера пользователя (идентификатор Windows).</summary>
        public string TimeZone { get; set; }
    }

    public sealed class PickObjectsRequest
    {
        public string Caption { get; set; }
        public string OkButton { get; set; }
        public string Info { get; set; }
        public bool Multi { get; set; } = true;

        /// <summary>Показывать только объекты этих типов (имена типов).</summary>
        public string[] Types { get; set; } = new string[0];
    }

    public sealed class PickOrgUnitsRequest
    {
        public string Caption { get; set; }
        public string OkButton { get; set; }
        public bool Multi { get; set; } = true;

        /// <summary>position, unit или any: что можно отмечать.</summary>
        public string Kind { get; set; } = "any";
    }

    public sealed class ShowInClientRequest
    {
        /// <summary>Объект, который показать в обозревателе документов.</summary>
        public Guid? ObjectId { get; set; }

        /// <summary>Версия объекта (время создания снимка), если нужна не последняя.</summary>
        public DateTime? Version { get; set; }

        public bool NewTab { get; set; }

        /// <summary>Стандартная вкладка: docs, reports, chats, tasks, calendar, xps_merger.</summary>
        public string Tab { get; set; }

        /// <summary>Заголовок уже открытой вкладки, которую сделать активной.</summary>
        public string ActivateTab { get; set; }
    }

    public sealed class OpenDialogRequest
    {
        /// <summary>edit, sharing, create или task.</summary>
        public string Kind { get; set; }

        public Guid[] Ids { get; set; } = new Guid[0];
        public Guid? ParentId { get; set; }
        public string TypeName { get; set; }
        public bool Preview { get; set; }
        public bool ReadOnly { get; set; }
    }

    /// <summary>
    /// Табличный ответ шлюза: колонки и строки. Ядро не показывает его модели целиком, а кладёт в набор результатов
    /// (первые строки в ответе, остальное для set_view и set_transform). Ячейки: строка, число, bool или null.
    /// </summary>
    public sealed class PilotTable
    {
        public string[] Columns { get; set; } = new string[0];
        public List<object[]> Rows { get; } = new List<object[]>();

        /// <summary>Сколько нашёл сервер; больше числа строк, если ответ обрезан лимитом.</summary>
        public long Total { get; set; }

        /// <summary>Пояснение для модели: что не вошло и почему.</summary>
        public string Note { get; set; }
    }

    /// <summary>Условия поиска объектов. Пустое условие не применяется.</summary>
    public sealed class ObjectQuery
    {
        public string Text { get; set; }
        public string TypeName { get; set; }

        /// <summary>Искать только внутри этого объекта (папки, проекта), включая вложенные.</summary>
        public Guid? UnderId { get; set; }

        /// <summary>Логин или имя автора.</summary>
        public string Creator { get; set; }

        /// <summary>Название состояния (workflow) объекта.</summary>
        public string State { get; set; }

        public DateTime? CreatedFrom { get; set; }
        public DateTime? CreatedTo { get; set; }
        public DateTime? ModifiedFrom { get; set; }
        public DateTime? ModifiedTo { get; set; }

        /// <summary>Равенство атрибутов: имя из get_type и значение.</summary>
        public IDictionary<string, string> Attributes { get; set; }

        /// <summary>Общий размер файлов объекта не меньше, байт.</summary>
        public long? MinFileSize { get; set; }

        /// <summary>created, modified или size; пусто: порядок сервера.</summary>
        public string SortBy { get; set; }

        public bool Descending { get; set; }

        /// <summary>Искать в корзине, а не среди живых объектов.</summary>
        public bool InRecycleBin { get; set; }

        public int Max { get; set; } = 50;
    }

    /// <summary>Какие колонки показать для объектов: служебные поля и атрибуты типа.</summary>
    public sealed class Projection
    {
        /// <summary>Поля из <see cref="KnownFields"/>; пусто: <see cref="DefaultFields"/>.</summary>
        public string[] Fields { get; set; }

        /// <summary>Имена атрибутов; «*» вместо имён: все атрибуты, которые есть у найденных объектов.</summary>
        public string[] Attributes { get; set; }

        public static readonly string[] DefaultFields = { "id", "name", "type", "created", "creator", "modified" };

        public static readonly string[] KnownFields =
        {
            "id", "name", "type", "typeTitle", "parentId", "path", "created", "creator", "modified", "modifiedBy",
            "state", "children", "files", "size", "secret", "sync", "level",
        };
    }

    /// <summary>Подготовленная запись: проверенные данные для карточки подтверждения и исполнения.</summary>
    public sealed class WritePlan
    {
        /// <summary>Заголовок карточки, например «Изменить атрибут».</summary>
        public string Title { get; set; }

        /// <summary>Строки карточки: что именно изменится.</summary>
        public string[] Lines { get; set; }

        /// <summary>Если задано, делать нечего (всё уже так, как просили): карточка не показывается, модель получает это сообщение.</summary>
        public string NothingToDo { get; set; }

        /// <summary>Данные шлюза для исполнения (типизированное значение и т.п.). Ядро их не разбирает.</summary>
        public object State { get; set; }
    }

    public enum WriteStatus
    {
        /// <summary>Сервер принял изменение.</summary>
        Synchronized,

        /// <summary>Сервер отклонил изменение; оно осталось в очереди клиента.</summary>
        Rejected,

        /// <summary>Ответ сервера не дождались: изменение в очереди отправки клиента.</summary>
        Unconfirmed,

        /// <summary>Пачка: часть объектов принята сервером, часть нет (подробности в отчёте).</summary>
        Partial,
    }

    public sealed class WriteOutcome
    {
        public WriteStatus Status { get; set; }
        public string Message { get; set; }
        public Guid? ObjectId { get; set; }
        public long? SettleMs { get; set; }

        /// <summary>Пачка: сколько объектов принято сервером и сколько нет или осталось без ответа.</summary>
        public int Done { get; set; }
        public int Failed { get; set; }

        /// <summary>Пачка: что стало с каждым объектом (колонки id, name, result, message). Ядро кладёт отчёт в набор результатов.</summary>
        public PilotTable Report { get; set; }
    }

    /// <summary>Содержимое файла объекта в памяти. Файл больше лимита не читается: <see cref="TooLarge"/> и пустые <see cref="Bytes"/>.</summary>
    public sealed class FileData
    {
        public string Name { get; set; }
        public long Size { get; set; }
        public byte[] Bytes { get; set; }
        public bool TooLarge { get; set; }
    }

    /// <summary>Итог выгрузки файла на диск: сколько записано и контрольная сумма записанного.</summary>
    public sealed class FileCopyResult
    {
        public long Bytes { get; set; }
        public string Md5 { get; set; }
    }

    public sealed class UploadItem
    {
        public Guid ObjectId { get; set; }

        /// <summary>Полный путь файла на компьютере (уже проверен по разрешённым папкам).</summary>
        public string Path { get; set; }

        public string FileName { get; set; }
        public long Size { get; set; }
    }

    public sealed class UploadRequest
    {
        public List<UploadItem> Items { get; set; } = new List<UploadItem>();

        /// <summary>Файл с таким именем у объекта уже есть: добавить ещё один (иначе пропустить).</summary>
        public bool AddWhenExists { get; set; }

        /// <summary>
        /// Загрузить как исходные файлы документа: на каждый файл дочерний объект типа File (так делает клиент в «Добавить исходный файл», их показывает вкладка «ФАЙЛЫ»).
        /// Иначе файл ложится в состав самого объекта.
        /// </summary>
        public bool AsSource { get; set; }
    }

    public sealed class DeleteFileItem
    {
        public Guid ObjectId { get; set; }
        public Guid FileId { get; set; }
    }

    public sealed class DeleteFilesRequest
    {
        public List<DeleteFileItem> Items { get; set; } = new List<DeleteFileItem>();
    }

    /// <summary>Страница документа картинкой. Координаты замечаний задаются в пикселях именно этой картинки (страница и масштаб те же).</summary>
    public sealed class PageImage
    {
        public byte[] Png { get; set; }
        public string FileName { get; set; }

        /// <summary>Из какого файла страница: «xps» (по умолчанию) или «pdf». Замечания рисуются и на PDF, и на XPS.</summary>
        public string Kind { get; set; } = "xps";

        /// <summary>Номер страницы с 1 и число страниц.</summary>
        public int Page { get; set; }

        public int Pages { get; set; }
        public int PixelWidth { get; set; }
        public int PixelHeight { get; set; }

        /// <summary>Масштаб картинки: пикселей на единицу страницы (1/96 дюйма). Если запрошенный не помещался в лимит, это уже уменьшенный.</summary>
        public double Scale { get; set; }

        public double PageWidth { get; set; }
        public double PageHeight { get; set; }
    }

    /// <summary>Фигура замечания в пикселях картинки страницы (<see cref="PageImage"/>): начало слева сверху.</summary>
    public sealed class RemarkShape
    {
        /// <summary>rectangle, ellipse, triangle, arrow, line, polyline, polygon, ink, point.</summary>
        public string Shape { get; set; }

        /// <summary>
        /// Единицы x, y, width, height и points: «px» (по умолчанию) пиксели картинки get_page_image, «fraction» доли страницы от 0 до 1 от левого верха.
        /// Доли не зависят от того, во что провайдер ужал картинку модели.
        /// </summary>
        public string Unit { get; set; } = "px";

        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; } = 100;
        public double Height { get; set; } = 60;

        /// <summary>Страница с 1.</summary>
        public int Page { get; set; } = 1;

        public string Color { get; set; } = "red";
        public double StrokeWidth { get; set; } = 2;

        /// <summary>Вершины для polyline, polygon, ink: «x1,y1;x2,y2;...».</summary>
        public string Points { get; set; } = "";

        public bool Cloud { get; set; }
        public string StartEnding { get; set; } = "";
        public string EndEnding { get; set; } = "";
    }

    /// <summary>Одно замечание к документу: либо к найденному тексту (<see cref="Find"/>), либо из фигур.</summary>
    public sealed class RemarkItem
    {
        public Guid DocumentId { get; set; }
        public string Comment { get; set; }

        /// <summary>Фраза для выделения, как она написана в документе.</summary>
        public string Find { get; set; }

        /// <summary>
        /// Фраза из той же строки, которая содержит <see cref="Find"/> слово в слово: ищется она, а выделяется только <see cref="Find"/>.
        /// Нужна, когда одно слово стоит на странице несколько раз. Пусто: ищется сам <see cref="Find"/>.
        /// </summary>
        public string Context { get; set; }

        /// <summary>Страница с 1, на которой искать (0: на любой).</summary>
        public int Page { get; set; }

        /// <summary>Какое вхождение брать, с 0 (среди найденных по <see cref="Context"/>, если он задан).</summary>
        public int Occurrence { get; set; }

        /// <summary>highlight, underline или strikeout.</summary>
        public string Style { get; set; } = "highlight";

        public string Color { get; set; } = "red";
        public List<RemarkShape> Shapes { get; } = new List<RemarkShape>();

        /// <summary>Системное имя типа замечания; пусто: doc_issue.</summary>
        public string TypeName { get; set; }

        /// <summary>Имя файла документа (PDF или XPS), по которому заданы текст и пиксели; пусто: XPS, а если его нет, PDF (как у get_page_image).</summary>
        public string File { get; set; }

        /// <summary>Поля замечания (имя или заголовок атрибута типа → значение). Нужны, если у типа замечания есть обязательные поля.</summary>
        public IDictionary<string, string> Attributes { get; set; } = new Dictionary<string, string>();
    }

    public sealed class RemarkRequest
    {
        public List<RemarkItem> Items { get; } = new List<RemarkItem>();

        /// <summary>Масштаб картинки страницы, по которой заданы пиксели фигур.</summary>
        public double Scale { get; set; } = 1.5;
    }

    /// <summary>Сохранение отчёта (.repx) в Pilot: новый объект в папке отчётов или новая версия файла существующего.</summary>
    public sealed class SaveReportRequest
    {
        /// <summary>Существующий отчёт: записать новую версию его файла .repx. Пусто: создать новый объект.</summary>
        public Guid? ObjectId { get; set; }

        /// <summary>Идентификатор нового объекта (задаёт ядро, чтобы после записи знать, что создано).</summary>
        public Guid NewObjectId { get; set; }

        /// <summary>Файл .repx, который был у отчёта при открытии копии: если сейчас другой, отчёт изменили, запись не делается.</summary>
        public Guid? ExpectedFileId { get; set; }

        public string Name { get; set; }
        public string FileName { get; set; }

        /// <summary>
        /// Типы объектов, для которых отчёт появляется в меню «Построить отчёт» (атрибут «Имена типов для построения отчёта»).
        /// null: не менять (у нового отчёта поле остаётся пустым).
        /// </summary>
        public string[] SourceTypes { get; set; }

        /// <summary>Папка отчётов для нового отчёта; пусто: корень отчётов базы (клиент ищет отчёты для меню только под ним).</summary>
        public Guid? ParentId { get; set; }

        public byte[] Content { get; set; }

        /// <summary>Строки карточки подтверждения от ядра: проверка и отличия. Шлюз добавляет свои (куда и под каким именем).</summary>
        public string[] Summary { get; set; } = new string[0];
    }

    /// <summary>Массовое изменение объектов: что сделать с каждым из <see cref="Ids"/>.</summary>
    public sealed class BulkEditRequest
    {
        public Guid[] Ids { get; set; } = new Guid[0];

        /// <summary>Атрибут → значение, одинаковое для всех объектов.</summary>
        public IDictionary<string, string> Values { get; set; } = new Dictionary<string, string>();

        /// <summary>Свои значения у объектов (из колонок набора): перекрывают <see cref="Values"/>.</summary>
        public IDictionary<Guid, IDictionary<string, string>> PerObject { get; set; }

        /// <summary>Название нового состояния (workflow).</summary>
        public string State { get; set; }

        public Guid? MoveTo { get; set; }
        public bool Delete { get; set; }
        public bool Restore { get; set; }
        public bool? Secret { get; set; }

        /// <summary>true: заблокировать файлы для правки, false: снять блокировку.</summary>
        public bool? Lock { get; set; }

        /// <summary>true: заморозить объект, false: разморозить.</summary>
        public bool? Freeze { get; set; }

        /// <summary>Подписать на уведомления: логины, id пользователей или «me».</summary>
        public string[] Subscribe { get; set; } = new string[0];

        public string[] Unsubscribe { get; set; } = new string[0];

        /// <summary>Объекты с ошибкой в значениях пропустить, а не отменять всё.</summary>
        public bool SkipInvalid { get; set; }
    }

    public sealed class BulkCreateRow
    {
        public Guid? ParentId { get; set; }
        public IDictionary<string, string> Attributes { get; set; } = new Dictionary<string, string>();
    }

    public sealed class BulkCreateRequest
    {
        public string TypeName { get; set; }
        public List<BulkCreateRow> Rows { get; set; } = new List<BulkCreateRow>();
        public bool SkipInvalid { get; set; }
    }

    public sealed class AccessGrant
    {
        /// <summary>Название или id подразделения или должности.</summary>
        public string Who { get; set; }

        /// <summary>Имя уровня доступа (View, ViewEdit, Full…).</summary>
        public string Level { get; set; }

        /// <summary>Allow или Deny; пусто: Allow.</summary>
        public string Type { get; set; }

        /// <summary>None, InheritUntilSecret или InheritWholeSubtree; пусто: InheritWholeSubtree.</summary>
        public string Inheritance { get; set; }

        public DateTime? Until { get; set; }
    }

    public sealed class AccessRequest
    {
        public Guid[] Ids { get; set; } = new Guid[0];
        public List<AccessGrant> Add { get; set; } = new List<AccessGrant>();

        /// <summary>Убрать собственные записи прав этих подразделений и должностей.</summary>
        public string[] Remove { get; set; } = new string[0];

        public bool RemoveAll { get; set; }
    }


    public sealed class LinkPair
    {
        public Guid From { get; set; }
        public Guid To { get; set; }
    }

    /// <summary>Создать или удалить двусторонние связи между парами объектов.</summary>
    public sealed class LinksRequest
    {
        public List<LinkPair> Pairs { get; set; } = new List<LinkPair>();

        /// <summary>Custom (по умолчанию), SourceFiles, TaskAttachments, TaskInitiatorAttachments, MessageAttachments.</summary>
        public string Type { get; set; }

        public string Name { get; set; }

        /// <summary>Удалить связи (по паре; тип и имя, если заданы, сужают отбор), а не создать.</summary>
        public bool Remove { get; set; }
    }

    /// <summary>Запрос подписи на файл объектов у должности.</summary>
    public sealed class SignatureRequestRequest
    {
        public Guid[] Ids { get; set; } = new Guid[0];

        /// <summary>Название или id должности подписанта. При отзыве (Cancel) необязательно: сужает отбор запросов.</summary>
        public string Who { get; set; }

        /// <summary>Роль подписанта. При отзыве (Cancel) необязательна: сужает отбор запросов.</summary>
        public string Role { get; set; }

        /// <summary>Имя файла; пусто: первый файл актуальной версии (при отзыве: все файлы).</summary>
        public string File { get; set; }

        /// <summary>true: отозвать неподписанные запросы подписи вместо нового запроса. Уже поставленные подписи не снимаются.</summary>
        public bool Cancel { get; set; }
    }

    public sealed class TaskQuery
    {
        public string Text { get; set; }

        /// <summary>Логин, имя или id исполнителя; «me» — текущий пользователь; можно название должности.</summary>
        public string Executor { get; set; }

        public string Initiator { get; set; }

        /// <summary>Название пользовательского состояния задания (из get_workflow_states).</summary>
        public string State { get; set; }

        public DateTime? DeadlineFrom { get; set; }
        public DateTime? DeadlineTo { get; set; }
        public DateTime? CreatedFrom { get; set; }
        public DateTime? CreatedTo { get; set; }

        /// <summary>Только задания с этим вложением (находятся по связям объекта).</summary>
        public Guid? Attached { get; set; }

        public int Max { get; set; } = 50;
    }

    /// <summary>Задание: объект типа task_* с исполнителем, инициатором, сроком и вложениями.</summary>
    public sealed class NewTaskRequest
    {
        /// <summary>Имя типа task_*; пусто: единственный тип заданий в базе.</summary>
        public string Type { get; set; }

        /// <summary>Атрибуты типа (название, описание и т. п.): имя и значение.</summary>
        public IDictionary<string, string> Attributes { get; set; } = new Dictionary<string, string>();

        /// <summary>Должности или пользователи исполнителей: по заданию каждому.</summary>
        public string[] Executors { get; set; } = new string[0];

        /// <summary>Инициатор: должность или пользователь; пусто: основная должность текущего пользователя.</summary>
        public string Initiator { get; set; }

        public DateTime? Deadline { get; set; }
        public Guid[] Attachments { get; set; } = new Guid[0];
    }

    public sealed class StageRequest
    {
        public string[] Executors { get; set; } = new string[0];

        /// <summary>Атрибуты, одинаковые для всех заданий стадии.</summary>
        public IDictionary<string, string> Attributes { get; set; } = new Dictionary<string, string>();
    }

    /// <summary>Процесс: объект workflow_* со стадиями stage_*, в каждой по заданию task_* на исполнителя.</summary>
    public sealed class NewWorkflowRequest
    {
        public string Type { get; set; }
        public string StageType { get; set; }
        public string TaskType { get; set; }
        public IDictionary<string, string> Attributes { get; set; } = new Dictionary<string, string>();
        public string Initiator { get; set; }
        public Guid[] Attachments { get; set; } = new Guid[0];
        public List<StageRequest> Stages { get; set; } = new List<StageRequest>();
    }

    public sealed class ChatQuery
    {
        public string Text { get; set; }

        /// <summary>personal, group или object.</summary>
        public string Kind { get; set; }

        /// <summary>Только чаты с этим участником (логин, имя, id).</summary>
        public string Member { get; set; }

        /// <summary>Только чаты, связанные с этим объектом.</summary>
        public Guid? Object { get; set; }

        public int Max { get; set; } = 30;
    }

    public sealed class ChatMessagesQuery
    {
        /// <summary>Пусто: искать по последним чатам пользователя (нужен Text).</summary>
        public Guid? ChatId { get; set; }

        public string Text { get; set; }
        public DateTime? From { get; set; }
        public DateTime? To { get; set; }
        public int Max { get; set; } = 50;

        /// <summary>Вместо сообщений вернуть участников чата.</summary>
        public bool Members { get; set; }
    }

    /// <summary>Сообщение в существующий чат или новый чат с первым сообщением.</summary>
    public sealed class ChatSendRequest
    {
        public Guid? ChatId { get; set; }
        public string Text { get; set; }

        /// <summary>Id сообщения, на которое отвечаем (ответ клиента; если клиент не принял, в текст вставляется цитата).</summary>
        public Guid? ReplyTo { get; set; }

        /// <summary>Id своего сообщения, текст которого заменяем на Text (правка).</summary>
        public Guid? Edit { get; set; }

        public string NewName { get; set; }
        public string NewDescription { get; set; }

        /// <summary>group (по умолчанию), personal или object.</summary>
        public string NewKind { get; set; }

        public string[] Members { get; set; } = new string[0];

        /// <summary>Объекты Pilot, к которым привязать новый чат или приложить к сообщению.</summary>
        public Guid[] Objects { get; set; } = new Guid[0];
    }

    /// <summary>
    /// Доступ к данным Pilot. Реализация в модуле клиента работает на Ascon.Pilot.SDK от имени вошедшего пользователя;
    /// в тестах подставляется заглушка. Все методы могут выбрасывать <see cref="PilotToolException"/>.
    /// </summary>
    public interface IPilotGateway
    {
        Task<PilotUser> GetCurrentUserAsync(CancellationToken cancellation);
        Task<ObjectDetails> GetObjectAsync(Guid id, CancellationToken cancellation);
        Task<ChildrenOutcome> GetChildrenAsync(Guid id, int max, CancellationToken cancellation);
        Task<ObjectBrief[]> GetPathAsync(Guid id, CancellationToken cancellation);
        Task<SelectionInfo> GetSelectionAsync(CancellationToken cancellation);

        // ---- контекст клиента: окна выбора, переходы, уведомления (всё на UI-потоке клиента) ----

        /// <summary>Окно выбора объектов Pilot. Пустой результат: пользователь закрыл окно без выбора.</summary>
        Task<Guid[]> PickObjectsAsync(PickObjectsRequest request, CancellationToken cancellation);

        /// <summary>Окно выбора подразделений и должностей. Строки как у find_org_units; пусто: пользователь отказался.</summary>
        Task<PilotTable> PickOrgUnitsAsync(PickOrgUnitsRequest request, CancellationToken cancellation);

        /// <summary>Показать объект или стандартную вкладку в клиенте. Возвращает короткое описание того, что сделано.</summary>
        Task<string> ShowInClientAsync(ShowInClientRequest request, CancellationToken cancellation);

        /// <summary>Открыть штатное окно клиента (карточка, права, создание, задание): записывает данные только сам пользователь кнопками окна.</summary>
        Task<string> OpenDialogAsync(OpenDialogRequest request, CancellationToken cancellation);

        /// <summary>Всплывающее уведомление клиента. icon: info, warning, error.</summary>
        Task NotifyAsync(string title, string message, string icon, CancellationToken cancellation);
        Task<TypeInfo> GetTypeAsync(string name, CancellationToken cancellation);
        Task<TypeBrief[]> ListTypesAsync(CancellationToken cancellation);

        Task<WritePlan> PlanSetAttributeAsync(Guid id, string attribute, string value, CancellationToken cancellation);
        Task<WriteOutcome> ApplyAsync(WritePlan plan, CancellationToken cancellation);
        Task<WritePlan> PlanCreateObjectAsync(Guid parentId, string typeName, IDictionary<string, string> attributes, CancellationToken cancellation);

        // ---- чтение пачками: ответ таблицей ----

        /// <summary>Поиск с условиями; до <see cref="ObjectQuery.Max"/> объектов с колонками по <paramref name="projection"/>.</summary>
        Task<PilotTable> SearchTableAsync(ObjectQuery query, Projection projection, CancellationToken cancellation);

        /// <summary>Много объектов по id одним запросом (недоступные и несуществующие остаются строками с пустыми полями и пометкой в Note).</summary>
        Task<PilotTable> GetObjectsTableAsync(Guid[] ids, Projection projection, CancellationToken cancellation);

        /// <summary>Поддерево обходом в ширину: колонка level есть всегда.</summary>
        Task<PilotTable> WalkTreeAsync(Guid rootId, int maxDepth, string typeName, int max, Projection projection, CancellationToken cancellation);

        Task<PilotTable> FindPeopleAsync(string query, bool includeDeleted, int max, CancellationToken cancellation);
        Task<PilotTable> FindOrgUnitsAsync(string query, string kind, int max, CancellationToken cancellation);

        /// <summary>mode: states (состояния) или transitions (переходы схем); filter по названию состояния или схемы.</summary>
        Task<PilotTable> GetWorkflowAsync(string filter, string mode, CancellationToken cancellation);

        Task<PilotTable> GetHistoryAsync(Guid[] ids, int max, CancellationToken cancellation);
        Task<PilotTable> GetAccessAsync(Guid id, CancellationToken cancellation);

        // ---- файлы ----

        /// <summary>
        /// Файлы объектов таблицей: колонки objectId, object, fileId, name, size, md5, modified, kind (file или source), parentId.
        /// includeSource: добавить исходные файлы документа (его дочерние объекты типа File): у таких строк kind=source, objectId = дочерний объект, parentId = документ.
        /// </summary>
        Task<PilotTable> GetFilesTableAsync(Guid[] ids, bool includeSource, CancellationToken cancellation);

        /// <summary>Версии файлов (действующая и прежние): колонки objectId, object, version (current или previous), created, by, reason, fileId, name, size, md5.</summary>
        Task<PilotTable> GetFileVersionsAsync(Guid[] ids, CancellationToken cancellation);

        Task<FileData> ReadFileAsync(Guid objectId, Guid fileId, long maxBytes, CancellationToken cancellation);

        /// <summary>Записывает файл объекта на диск по уже проверенному пути (временный файл, затем переименование).</summary>
        Task<FileCopyResult> CopyFileToDiskAsync(Guid objectId, Guid fileId, string path, CancellationToken cancellation);

        Task<WritePlan> PlanUploadFilesAsync(UploadRequest request, CancellationToken cancellation);

        /// <summary>Убрать файлы из объектов (карточка подтверждения).</summary>
        Task<WritePlan> PlanDeleteFilesAsync(DeleteFilesRequest request, CancellationToken cancellation);

        // ---- страницы и замечания ----

        /// <summary>Страница документа (XPS) картинкой PNG. <paramref name="fileName"/> выбирает файл, если их несколько; пустое значение: первый XPS.</summary>
        Task<PageImage> GetPageImageAsync(Guid documentId, int page, double scale, string fileName, CancellationToken cancellation);

        /// <summary>Замечания документов таблицей: по строке на замечание.</summary>
        Task<PilotTable> GetRemarksAsync(Guid[] documentIds, bool withGeometry, CancellationToken cancellation);

        /// <summary>План сохранения отчёта: проверяет объект, папку и тип, собирает карточку; запись идёт в ApplyAsync.</summary>
        Task<WritePlan> PlanSaveReportAsync(SaveReportRequest request, CancellationToken cancellation);

        /// <summary>План рисования замечаний: проверяет документы, ищет текст, считает фигуры и собирает карточку; запись идёт в ApplyAsync.</summary>
        Task<WritePlan> PlanAddRemarksAsync(RemarkRequest request, CancellationToken cancellation);

        // ---- запись пачками: план для карточки подтверждения, исполнение в ApplyAsync ----

        Task<WritePlan> PlanBulkEditAsync(BulkEditRequest request, CancellationToken cancellation);
        Task<WritePlan> PlanBulkCreateAsync(BulkCreateRequest request, CancellationToken cancellation);
        Task<WritePlan> PlanEditAccessAsync(AccessRequest request, CancellationToken cancellation);
        Task<PilotTable> GetRelationsAsync(Guid id, CancellationToken cancellation);

        // ---- права, связи, подписи ----

        /// <summary>Эффективный уровень доступа к объекту у пользователя или должности (логин, имя, id): по строке на должность.</summary>
        Task<PilotTable> GetEffectiveAccessAsync(Guid id, string who, CancellationToken cancellation);

        Task<WritePlan> PlanEditLinksAsync(LinksRequest request, CancellationToken cancellation);
        Task<WritePlan> PlanRequestSignaturesAsync(SignatureRequestRequest request, CancellationToken cancellation);

        /// <summary>Запросы подписи и подписи на файлах актуальной версии: объект, файл, должность, роль, подписано ли.</summary>
        Task<PilotTable> GetSignaturesAsync(Guid[] ids, CancellationToken cancellation);

        // ---- задания, чаты, настройки ----

        Task<PilotTable> FindTasksAsync(TaskQuery query, CancellationToken cancellation);
        Task<WritePlan> PlanCreateTasksAsync(NewTaskRequest request, CancellationToken cancellation);
        Task<WritePlan> PlanCreateWorkflowAsync(NewWorkflowRequest request, CancellationToken cancellation);
        Task<PilotTable> GetChatsAsync(ChatQuery query, CancellationToken cancellation);
        Task<PilotTable> GetChatMessagesAsync(ChatMessagesQuery query, CancellationToken cancellation);
        Task<WritePlan> PlanChatSendAsync(ChatSendRequest request, CancellationToken cancellation);

        /// <summary>Настройки пользователя и общие: по ключу или все известные ключи клиента. Значения обрезаются.</summary>
        Task<PilotTable> GetSettingsAsync(string key, CancellationToken cancellation);
    }
}
