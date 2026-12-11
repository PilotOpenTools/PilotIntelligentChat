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
        public static readonly string[] Topics = { "workflow", "frx", "frx_script", "frx_api", "format", "script", "api" };

        public static string Get(string topic)
        {
            switch ((topic ?? "").Trim().ToLowerInvariant())
            {
                case "":
                case "workflow":
                    return Workflow;
                case "frx":
                    return Frx;
                case "frx_script":
                    return FrxScript;
                case "frx_api":
                    return FrxApi;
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
            "Форматов два, и клиент выбирает построитель по расширению файла: .frx (FastReport .NET, встроен в клиент 26.20, скрипт C# 5) и .repx (DevExpress, нужен отдельный модуль расширения «Отчёты DevExpress»; без него клиент пишет «Не загружен модуль расширения…»). Новые отчёты делай в .frx, а у существующего формат не меняется. Создавать и править отчёты можно только в Pilot-ICE Enterprise и Pilot-BIM.\n" +
            "1. find_reports: отчёты базы; samples=true: встроенные образцы обоих форматов (формат, параметры, полосы). Новый отчёт начинай с ближайшего образца.\n" +
            "2. open_report id=<GUID> или sample=<имя>: рабочая копия r1 в памяти беседы и краткое описание (параметры, данные, полосы, обработчики, скрипт).\n" +
            "3. get_report draft=r1 part=...: outline (по умолчанию), script (C# с номерами строк), element:<Name> (XML одного элемента), xml (весь файл кусками). Файл целиком читай только когда нужно.\n" +
            "4. patch_report draft=r1 edits=[...]: точечные правки. НЕ присылай файл целиком. Тексты, размеры, шрифты: set_attributes; логика: script_replace или script_set; структура: element_insert/element_replace/element_remove. У .repx номера Ref выравниваются сами.\n" +
            "5. validate_report draft=r1: проверка без клиента (XML, структура, имена, скрипт, привязки). Исправь все error до сохранения.\n" +
            "6. save_report draft=r1: новый отчёт в корне отчётов (name=...) или новая версия существующего (id). types=[имена типов]: для каких объектов отчёт появится в меню «Построить отчёт»; без них отчёт только в списке отчётов. Показывается карточка с проверкой и отличиями.\n" +
            "Чего проверить нельзя: что отчёт построится в клиенте и покажет нужные данные. После сохранения скажи пользователю открыть отчёт и сверить.\n" +
            "Темы справки: frx (структура .frx, данные, таблицы), frx_script (скрипт и правила C# 5), frx_api (контейнер отчёта клиента: объекты, типы, люди, файлы), format, script, api (то же для .repx).";

        private const string Frx =
            "ФОРМАТ .frx (FastReport .NET, клиент Pilot 26.20)\n" +
            "Корень: <Report ScriptLanguage=\"CSharp\" StartReportEvent=\"_StartReport\" ...> с дочерними <ScriptText> (скрипт), <Dictionary> (параметры, источники, итоги), <ReportPage> (одна или несколько страниц).\n" +
            "- ScriptLanguage=\"CSharp\" и StartReportEvent=\"_StartReport\": точка входа, сюда клиент передаёт параметры и вызывает скрипт. Без них данные не загрузятся.\n" +
            "- Dictionary: <Parameter Name=\"source_types_names\" DataType=\"System.String\" AsString=\"ecm_doc\"/> (при добавлении отчёта с диска клиент читает из него типы, для которых отчёт в меню «Построить отчёт»; несколько через «;»); <Parameter Name=\"DateFrom\" DataType=\"System.DateTime\"/> и прочие свои параметры; <TableDataSource Name=\"Objects\" ReferenceName=\"Objects\" DataType=\"System.Int32\" Enabled=\"true\"><Column Name=\"Title\" DataType=\"System.String\"/></TableDataSource> (таблица, которую скрипт заполнит); <Total Name=\"Total1\" Expression=\"[Objects.Size]\" Evaluator=\"Data1\"/> (итог по полосе данных, Total по умолчанию Sum, TotalType=\"Count\" и т. д.).\n" +
            "- Страница: <ReportPage Name=\"Page1\" PaperWidth=\"210\" PaperHeight=\"297\" Landscape=\"true\" ...>; ширина и высота в миллиметрах, поля RawPaperSize/LeftMargin/TopMargin/RightMargin/BottomMargin в мм. Для A4 книжной ширина рабочей области 718.2, альбомной 1047.06 (единицы размеров полос и объектов).\n" +
            "- Полосы внутри страницы по порядку сверху вниз: ReportTitleBand, PageHeaderBand, ColumnHeaderBand, GroupHeaderBand (Condition=\"[Objects.Group]\", вложенный DataBand), DataBand (DataSource=\"Objects\"), GroupFooterBand, ReportSummaryBand, PageFooterBand. У каждой Name, Top, Width, Height.\n" +
            "- Объекты в полосе: TextObject (Text=\"[Objects.Title]\", Font=\"Arial, 10pt, style=Bold\", HorzAlign=\"Center\", Border.Lines=\"All\", Fill.Color=\"…\", Format=\"Date\"/\"Number\", CanGrow=\"true\" для переноса длинных значений), LineObject, ShapeObject, PictureObject (Image в base64), SubreportObject, CheckBoxObject. Размеры в пикселях при 96 dpi: 1 см = 37.8, Top/Left/Width/Height в этих единицах.\n" +
            "- Выражения в тексте: [Objects.Title], [ПараметрИмя], [Page], [TotalPages], [Date], [Total1], арифметика и вызовы в квадратных скобках: [Iif([Objects.Done], \"Да\", \"Нет\")], [Objects.Size] / 1024. Фигурные скобки не нужны.\n" +
            "- Стили: <Styles><Style Name=\"Header\" Font=\"…\" Fill.Color=\"…\"/></Styles>, <Highlight> внутри TextObject для условной подсветки.\n" +
            "ДАННЫЕ. Таблица не заполняется сама: объявленный в Dictionary источник скрипт наполняет после чтения Pilot (см. frx_script). Колонки в Dictionary и в DataTable должны совпадать по именам и типам; DataBand ссылается на источник через DataSource.\n" +
            "ЧЕГО НЕЛЬЗЯ. Клиентский шаблон ReportTemplate.frx не копируй: начни с образца. Имена Name у объектов, полос, параметров и колонок уникальны. Для картинок и логотипов используй base64 в PictureObject, внешних файлов нет. Несколько страниц и SubreportObject в клиенте не проверялись: для них сверяй результат с пользователем.\n" +
            "Правки делай через patch_report: set_attributes для текста и размеров, element_insert (xml с одним элементом, before/after Name или в конец полосы name=...), script_replace для логики. validate_report проверит XML, имена, DataBand без источника, колонки [Источник.Колонка], вызов RegisterData и синтаксис C# 5.";

        private const string FrxScript =
            "СКРИПТ .frx (<ScriptText>)\n" +
            "Язык C# 5: НЕЛЬЗЯ интерполяцию $\"…\", ?. и ?[], nameof, члены с телом-выражением (=>), out var, is T x, ??=, значения по умолчанию у автосвойств. Можно лямбды, async/await, LINQ, string.Format. validate_report ищет запрещённые конструкции.\n" +
            "Структура: namespace FastReport { public class ReportScript { … } }, внутри класса поля и методы; обработчик старта вызывается по StartReportEvent.\n" +
            "Каркас (проверен в клиенте 26.20, на нём собираются отчёты):\n" +
            "namespace FastReport\n" +
            "{\n" +
            "    public class ReportScript\n" +
            "    {\n" +
            "        private void _StartReport(object sender, EventArgs e)\n" +
            "        {\n" +
            "            var accessKey = (string)Report.GetParameterValue(ReportConstants.ACCESS_KEY_PARAM_NAME);\n" +
            "            var connectionId = (string)Report.GetParameterValue(ReportConstants.CONNECTION_ID_PARAM_NAME);\n" +
            "            ReportContainerKeeper.BuildReportData(accessKey, connectionId, BuildReportData);\n" +
            "        }\n" +
            "\n" +
            "        private void BuildReportData(IReportContainer container, IReportProgressListener progress, CancellationToken cancel)\n" +
            "        {\n" +
            "            var table = new System.Data.DataTable(\"Objects\");\n" +
            "            table.Columns.Add(\"Title\", typeof(string));\n" +
            "            // … читаем Pilot через container, заполняем table …\n" +
            "            Report.RegisterData(table, \"Objects\");\n" +
            "            Report.GetDataSource(\"Objects\").Enabled = true;\n" +
            "            Data1.DataSource = Report.GetDataSource(\"Objects\");\n" +
            "            Report.SetParameterValue(\"ObjCount\", table.Rows.Count);\n" +
            "        }\n" +
            "    }\n" +
            "}\n" +
            "Заголовок usings: System, System.Threading, System.Collections.Generic, System.Linq, System.Data, Ascon.Pilot.DataModifier, Ascon.Pilot.ClientCore.Search, Ascon.Pilot.DataClasses, Ascon.Pilot.ReportCommon. Подключённые сборки: Ascon.Pilot.ClientCore/DataModifier/DataClasses/Common/ReportCommon, netstandard, WindowsBase (в BIM ещё BIM-сборки).\n" +
            "Что передаёт клиент (параметры отчёта): access_key (ключ контейнера, берётся константой выше), connection_id (пустая строка), timezone_offset (минуты, число), objects_ids (GUID через «;», только если объекты выбраны в клиенте: Report.GetParameterValue(\"objects_ids\")). Остальные параметры задаются в Dictionary и запрашиваются у пользователя при запуске.\n" +
            "Правила:\n" +
            "- BuildReportData работает в фоне (Task.Run) с окном прогресса: SetParameterValue и RegisterData вызывай в конце, после чтения данных. cancel.ThrowIfCancellationRequested() в циклах, progress для прогресса.\n" +
            "- Report.RegisterData(DataTable, имя): перегрузки (DataTable, string, bool) нет. Колонки таблицы и Dictionary совпадают.\n" +
            "- Итоги и [Page]/[TotalPages] считает сам FastReport. Свои итоги через <Total> в Dictionary, не в скрипте.\n" +
            "- Исключение в BuildReportData показывается пользователю как ошибка построения: проверяй входные данные и бросай InvalidOperationException(\"понятный текст\").\n" +
            "- Время: даты Pilot лежат в UTC; со сдвигом timezone_offset (минуты) переводи в местное время вручную.\n" +
            "Подробности контейнера: report_help topic=frx_api.";

        private const string FrxApi =
            "API КОНТЕЙНЕРА ОТЧЁТА (Ascon.Pilot.ReportCommon, .frx)\n" +
            "IReportContainer: DialogsService, FilesProvider, ModifierBackend, ReportMessageBackend, SearchService.\n" +
            "- DialogsService.SelectObjects(connectionId, new ObjectSelectionParameters { AllowMultiSelect = true, TypeNames = new[] { \"ecm_doc\" } }) → выбранные объекты (диалог выбора клиента); SelectOrgUnits(...) для оргструктуры. Вызов блокирует поток отчёта до ответа пользователя.\n" +
            "- FilesProvider.OpenFile(INFile) → Stream файла. Чтение файла дорогое: открывай только нужные.\n" +
            "- ModifierBackend: CurrentPerson, GetObject(id) / GetObjects(ids) и Async-варианты, GetTypes(), GetPeople(), GetOrganisationUnits(), GetMetadata(), GetUserStates(), GetObjectSecurity(id), GetSubscribers(id).\n" +
            "- ReportMessageBackend: LoadChat(chatId), LoadMessages(chatId, …).\n" +
            "- SearchService.Search(string) → Guid объектов (полнотекстовый поиск клиента).\n" +
            "INObject: Id, TypeId, ParentId, Attributes[системное_имя] (DValue: StrValue, IntValue, DoubleValue, DateValue, …), Children (DChild { ObjectId, TypeId }), Created, CreatorId, ActualFileSnapshot.Files (INFile: Name, Size, Md5), Relations, StateInfo.\n" +
            "INType: Id, Name, Title, Attributes. INPerson: Id, Login, DisplayName, Positions. INOrganisationUnit: Id, Title, IsPosition, Children. INMessage: Id, Creator, Date, Type, Text.\n" +
            "Типичный путь: ids из параметра objects_ids (или DialogsService.SelectObjects) → container.ModifierBackend.GetObjects(ids) → для каждого читаем Attributes, Children, файлы → строка DataTable.\n" +
            "Системные имена типов и атрибутов бери из list_types и get_type, в отчёте они идут как есть. Внутренние (служебные) объекты поиск не видит, обходи их от корня.";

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
