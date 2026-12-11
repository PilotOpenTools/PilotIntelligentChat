using System;
using System.Collections.Generic;
using System.Linq;

namespace PilotIntelligentChat.Core.Reports
{
    /// <summary>
    /// Справка по отчётам Pilot для модели. Лежит не в описаниях инструментов (они уходят с каждым запросом), а отдаётся по требованию через report_help.
    /// Основа: справка PilotMCP и разбор 15 образцов отчётов.
    /// </summary>
    public static class ReportHelp
    {
        public static readonly string[] Topics = { "workflow", "format", "script", "api" };

        public static string Get(string topic)
        {
            switch ((topic ?? "").Trim().ToLowerInvariant())
            {
                case "":
                case "workflow":
                    return Workflow;
                case "format":
                    return Format;
                case "script":
                    return Script;
                case "api":
                    return Api;
                default:
                    return null;
            }
        }

        private const string Workflow =
            "КАК РАБОТАТЬ С ОТЧЁТАМИ\n" +
            "1. find_reports: отчёты базы; samples=true: 15 образцов (параметры, полосы). Новый отчёт почти всегда начинается с ближайшего образца.\n" +
            "2. open_report id=<GUID> или sample=<имя>: рабочая копия r1 в памяти беседы и краткое описание (параметры, полосы, обработчики, скрипт).\n" +
            "3. get_report draft=r1 part=...: outline (по умолчанию), script (C# с номерами строк), element:<Name> (XML одного элемента), xml (весь файл кусками). Файл целиком читай только когда нужно.\n" +
            "4. patch_report draft=r1 edits=[...]: точечные правки. НЕ присылай файл целиком. Для текста и размеров set_attributes, для логики script_replace или script_set, для структуры element_insert/element_replace/element_remove. Номера Ref выравниваются сами.\n" +
            "5. validate_report draft=r1: проверка без клиента (XML, Ref, три расширения PilotReportContext, имена, скрипт на C# 4, привязки). Исправь все error до сохранения.\n" +
            "6. save_report draft=r1: новый отчёт в корне отчётов (name=...) или новая версия существующего (id). types=[имена типов]: для каких объектов отчёт появится в меню «Построить отчёт», без них отчёт только в списке отчётов. Показывается карточка с проверкой и отличиями.\n" +
            "Чего проверить нельзя: что отчёт откроется в клиенте и покажет нужные данные. После сохранения скажи пользователю открыть отчёт и сверить.\n" +
            "Темы справки: workflow (этот порядок), format (структура .repx), script (скрипт и правила C# 4), api (классы контекста отчёта).";

        private const string Format =
            "ФОРМАТ .repx (DevExpress XtraReports, SerializerVersion 20.1.8.0)\n" +
            "Корень <XtraReportsLayoutSerializer SerializerVersion Ref=\"1\" ControlType=\"Ascon.Pilot.Pilot.Reports.PilotReport, Ascon.Pilot.Pilot, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null\" Name=\"PilotReport\" ScriptsSource=\"...\" PaperKind=\"A4\" PageWidth=\"827\" PageHeight=\"1169\" Version=\"20.1\" DataSource=\"#Ref-0\" Font=...>.\n" +
            "- Extensions: всегда три Item: Key=DataSerializationExtension, DataEditorExtension, ParameterEditorExtension; у каждого Value=\"PilotReportContext\".\n" +
            "- Parameters: <Item Ref Description=\"Проект\" Name=\"Project\" Type=\"#Ref-5\"/>. Тип лежит в ObjectStorage: <Item ObjectType=\"DevExpress.XtraReports.Serialization.ObjectStorageInfo, DevExpress.XtraReports.v20.1\" Ref=\"5\" Content=\"Ascon.Pilot.Pilot.Reports.RObject\" Type=\"System.Type\"/> (RObject: выбор объекта; System.Int32, System.DateTime, System.String; ValueInfo задаёт значение по умолчанию).\n" +
            "- Bands: Detail, ReportHeader, PageHeader, PageFooter, TopMargin, BottomMargin, GroupHeaderBand, ReportFooterBand, DetailReportBand (вложенный отчёт с DataMember и своими Bands); у полос ControlType с суффиксом Band (DetailBand, PageHeaderBand…). Внутри Controls: XRLabel, XRTable (Rows/XRTableRow/Cells/XRTableCell), XRPageInfo, XRPictureBox, XRPanel, XRLine, XRShape, XRChart.\n" +
            "- Привязка данных: Text=\"[Поле]\" или <ExpressionBindings><Item EventName=\"BeforePrint\" PropertyName=\"Text\" Expression=\"Iif([Done], 'Да', 'Нет')\"/></ExpressionBindings>. Поля берутся из свойств элементов DataSource, который скрипт назначает отчёту.\n" +
            "- CalculatedFields: вычисляемые поля (Expression или Scripts OnGetValue).\n" +
            "- Scripts: обработчики событий <Scripts Ref OnBeforePrint=\"имя\"/>: у корня OnDataSourceDemanded, OnParametersRequestBeforeShow, OnAfterPrint; у элементов OnBeforePrint, OnPrintOnPage, OnGetValue. Имя метода есть в скрипте.\n" +
            "- StyleSheet: именованные стили. ObjectStorage: типы параметров и Ref=\"0\" для пустого источника (BindingSource ~Xtra#NULL).\n" +
            "ПРАВИЛА:\n" +
            "- Ref: у каждого элемента с Ref свой номер; номера идут подряд 0..N без пропусков; ссылка «#Ref-N» ведёт на существующий Ref. Новые элементы пиши с Ref=\"new\": patch_report пронумерует сам.\n" +
            "- Имена (Name) элементов и параметров уникальны.\n" +
            "- ScriptsSource хранит скрипт одной строкой: переводы строк &#xD;&#xA;, табуляция &#x9;, кавычка &quot;, < и > как &lt; &gt;. Править скрипт надо через script_replace/script_set (они экранируют сами), а не replace по XML.\n" +
            "- Размеры в единицах 1/100 дюйма, SizeF=\"ширина,высота\", LocationFloat=\"x,y\". Ширина страницы A4 827, поля задают TopMargin/BottomMargin, ширина таблиц у образцов около 627.\n" +
            "- Новые элементы пиши как <Item .../> (тег любого номера): patch_report сам проставит Item1, Item2…";

        private const string Script =
            "СКРИПТ ОТЧЁТА (ScriptsSource)\n" +
            "Язык C# 4, как в DevExpress: НЕЛЬЗЯ интерполяцию строк $\"\", ?., =>-члены с телом-выражением (лямбды можно), nameof, pattern matching (is T x), out var, async/await, ??=, значения по умолчанию у автосвойств. Используй string.Format, if (x != null), явные return, var для локальных, лямбды. validate_report ищет такие конструкции.\n" +
            "Заголовок (во всех образцах):\n" +
            "using Ascon.Pilot.ProjectionsRepository; using Ascon.Pilot.ClientCore.Search; using System.Linq; using System.Collections.Generic; using Ascon.Pilot.Core; using Ascon.Pilot.DataClasses; using Ascon.Pilot.Client.Search; using Ascon.Pilot.Common.Search; using Ascon.Pilot.Pilot.Reports; using DevExpress.XtraReports.Parameters;\n" +
            "Каркас:\n" +
            "ReportContext _context = new ReportContext();\n" +
            "private void PilotReport_DataSourceDemanded(object sender, System.EventArgs e)\n" +
            "{\n" +
            "\tLongRunning.Start(this, () => {\n" +
            "\t\tvar project = Parameters[\"Project\"].Value as RObject;\n" +
            "\t\tif (project == null)\n" +
            "\t\t\tthrow new ReportException(\"Проект не выбран\");\n" +
            "\t\tvar builder = QueryBuilder.CreateObjectQueryBuilder();\n" +
            "\t\tbuilder.Must(ObjectFields.TypeId.BeAnyOf(typeIds));\n" +
            "\t\tvar rows = _context.GetObjects(builder, project.Id).Select(x => new Row { Title = x.Title }).ToList();\n" +
            "\t\tDataSource = rows;   // список объектов с публичными свойствами; поля для привязок [Title]\n" +
            "\t});\n" +
            "}\n" +
            "Правила из образцов:\n" +
            "- Тяжёлая работа с данными идёт внутри LongRunning.Start(this, () => { ... }); ошибки для пользователя через throw new ReportException(\"текст\").\n" +
            "- Параметры: Parameters[\"Имя\"].Value; объекты Pilot приходят как RObject (параметр типа RObject). Ярлык (SystemTypes.SHORTCUT) раскрывай через SystemAttributes.SHORTCUT_OBJECT_ID и _context.GetObject(id); не забудь проверить IsInRecycleBin.\n" +
            "- Вложенный отчёт: у DetailReportBand задай DataMember (например MessagesDetailReport.DataMember = \"Messages\") в обработчике DataSourceDemanded; вложенные списки класса строки отображаются как таблицы.\n" +
            "- Вычисляемые поля и ячейки: методы Имя_GetValue(object sender, DevExpress.XtraReports.UI.GetValueEventArgs e) { e.Value = ...; }, Имя_BeforePrint(object sender, System.Drawing.Printing.PrintEventArgs e), Имя_PrintOnPage(object sender, DevExpress.XtraReports.UI.PrintOnPageEventArgs e), PilotReport_ParametersRequestBeforeShow(object sender, DevExpress.XtraReports.Parameters.ParametersRequestEventArgs e).\n" +
            "- Свои классы строк объявляй прямо в скрипте (public class ReportRow { public string Title { get; set; } }): без инициализаторов у автосвойств.\n" +
            "- Ссылка на объект в Pilot: _context.GetPilotUrl(object.Id) (образцы «[BIM] Журнал проверок модели», «[BIM] Матрица пересечений»), открытие файла: _context.OpenFile(file) (образец «Контроль подписания документов по проекту»).\n" +
            "Подробности API: report_help topic=api. Образцы с живым кодом: find_reports samples=true, open_report sample=...";

        private const string Api =
            "API ОТЧЁТОВ PILOT (скрипт и выражения)\n" +
            "ReportContext (создаётся new ReportContext()): CurrentPerson, GetType(name), GetTypes(), GetObject(id), GetObjects(builder, contextId?), GetPeople(), GetOrganisationUnit(id), GetPersonOnPosition(...), GetUserStates(), GetPilotUrl(...), OpenFile(file), LoadChat(chatId), LoadMessages(chatId, from, to, count).\n" +
            "RObject: Id, Type, Parent, Creator, CreatedUtc, Title, Attributes (словарь имя → значение), Children, Files, Relations, Subscribers, SourceFiles, IsSecret, IsDeleted, IsInRecycleBin, Access, FilesSnapshots.\n" +
            "RType: Id, Name, Title, HasFiles, Kind, Attributes, Children. RPerson: Id, Login, DisplayName, Comment, IsAdmin, MainPosition, Positions. ROrganisationUnit: Id, Title, IsPosition, Person, Children.\n" +
            "RRelation: Id, Type (SourceFiles/TaskAttachments/Custom), Target, Name. RChatInfo: Id, Name, Description, Creator, Type, LastMessageId. RChatMessage: Id, Creator, Type (RMessageType.TextMessage, EditTextMessage…), Date, Text, RelatedMessages.\n" +
            "Поиск (QueryBuilder):\n" +
            "- QueryBuilder.CreateObjectQueryBuilder(): только неудалённые пользовательские типы; QueryBuilder.CreateEmptyQueryBuilder(): пустой.\n" +
            "- builder.Must(term), MustNot(term), MustAnyOf(terms).\n" +
            "- ObjectFields: Id.Be(guid), ParentId.Be(guid), TypeId.Be(id) / BeAnyOf(ids), CreatorId.Be(id), CreatedDate.BeInRange(from, to), IsSecret.Be(bool), AllText.Be(\"текст*\"), ObjectState.\n" +
            "- AttributeFields: String(name).Be(v), Integer(name).Be(v), Double(name).BeInRange(a, b), DateTime(name).BeInRange(from, to), DateTime(name).Exists(), OrgUnit(name).Be(id), State(name).Be(guid).\n" +
            "Системные имена: SystemTypes.SHORTCUT, SystemAttributes.SHORTCUT_OBJECT_ID, SystemStates.NONE_STATE_ID, SystemStates.TASK_REVOKED_STATE_ID.\n" +
            "Нужные атрибуты и типы своей базы смотри через get_type и list_types: в отчёте они берутся по системным именам (r.Attributes[\"имя\"]).";
    }
}
