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
            "6. save_report draft=r1: новый отчёт в корне отчётов (name=...) или новая версия существующего (id). types=[имена типов]: для каких объектов отчёт появится в меню «Построить отчёт»; без них отчёт только в списке отчётов. У .frx типы по умолчанию берутся из параметра source_types_names, у .repx их из файла нет (поле «Имена типов» после «Добавить отчёт с диска» остаётся пустым), поэтому для .repx types задавай всегда. Показывается карточка с проверкой и отличиями.\n" +
            "Чего проверить нельзя: что отчёт построится в клиенте и покажет нужные данные. После сохранения скажи пользователю открыть отчёт и сверить.\n" +
            "Темы справки: frx (структура .frx, данные, таблицы), frx_script (скрипт и правила C# 5), frx_api (контейнер отчёта клиента: объекты, типы, люди, файлы), format, script, api (то же для .repx).";

        private const string Frx =
            "ФОРМАТ .frx (FastReport .NET, встроен в клиент Pilot 26.20). Все правила ниже проверены построением в настоящем FastReport клиента.\n" +
            "Корень: <Report ScriptLanguage=\"CSharp\" StartReportEvent=\"_StartReport\" ...> и дочерние <ScriptText> (скрипт), <Styles>, <Dictionary> (источники, параметры, итоги), <ReportPage> (страницы). Без ScriptLanguage и StartReportEvent данные не загрузятся.\n" +
            "DICTIONARY\n" +
            "- <TableDataSource Name=\"Objects\" ReferenceName=\"Objects\" DataType=\"System.Int32\" Enabled=\"true\"><Column Name=\"Title\" DataType=\"System.String\"/>…</TableDataSource>: таблица, которую скрипт заполнит и зарегистрирует (колонки и типы совпадают с DataTable скрипта).\n" +
            "- <Parameter Name=\"source_types_names\" DataType=\"System.String\" AsString=\"ecm_doc\"/>: типы объектов (через «;»), для которых отчёт в меню «Построить отчёт»; save_report берёт их оттуда, если не задан types. Свои параметры: <Parameter Name=\"DateFrom\" DataType=\"System.DateTime\" AsString=\"2026-01-01\" Description=\"Создан не раньше\"/>; значения, которые скрипт вычисляет, объявляй без AsString (<Parameter Name=\"ObjCount\" DataType=\"System.Int32\"/>) и задавай Report.SetParameterValue.\n" +
            "- Итоги: <Total Name=\"GroupCount\" TotalType=\"Count\" Evaluator=\"Data1\" PrintOn=\"GroupFooter1\"/> (TotalType Count, Sum…; без TotalType сумма выражения), <Total Name=\"GroupSize\" Expression=\"[Items.SizeMb]\" Evaluator=\"Data1\" PrintOn=\"GroupFooter1\"/>. Выводятся как [GroupCount]. Агрегатов в выражениях нет: [Count(Data1)] и [Sum(…)] не компилируются.\n" +
            "СТРАНИЦА\n" +
            "- <ReportPage Name=\"Page1\" PaperWidth=\"210\" PaperHeight=\"297\" LeftMargin=\"10\" TopMargin=\"10\" RightMargin=\"10\" BottomMargin=\"10\">; размеры бумаги и поля в мм. Ориентацию задают ТОЛЬКО PaperWidth и PaperHeight: Landscape=\"true\" при 210x297 остаётся книжным. Альбомная A4: Landscape=\"true\" PaperWidth=\"297\" PaperHeight=\"210\"; A3: 297x420 и 420x297.\n" +
            "- Размеры полос и объектов в пикселях (96 dpi, 1 см = 37.8), дробная часть через ТОЧКУ: Width=\"718.2\". Ширина полосы A4 книжной с полями 10 мм: 718.2; альбомной: 1047.06; A3 альбомной: 1512.\n" +
            "ПОЛОСЫ внутри страницы сверху вниз: ReportTitleBand, PageHeaderBand, GroupHeaderBand (Condition=\"[Items.ParentId]\" SortOrder=\"None\" KeepWithData=\"true\"; внутри него DataBand и GroupFooterBand), DataBand (DataSource=\"Items\", CanGrow=\"true\", EvenStyle=\"EvenRow\"), ReportSummaryBand, PageFooterBand. Без групп DataBand лежит прямо в странице. Top полос идёт подряд, как в образцах.\n" +
            "ОБЪЕКТЫ: TextObject (Name, Left, Top, Width, Height, Text, Font=\"Arial, 9pt, style=Bold\", HorzAlign, VertAlign=\"Center\", Padding=\"4, 0, 2, 0\", Border.Lines=\"All\" или \"Top, Bottom\", Border.TopLine.Width=\"2\", Fill.Color=\"LightSteelBlue\", CanGrow, CanShrink, GrowToBottom, WordWrap, VisibleExpression=\"[Found] == 0\"), PictureObject (Image=\"base64 PNG\", логотип), LineObject, ShapeObject, CheckBoxObject, SubreportObject. У TextObject нет AutoSize.\n" +
            "ВЫРАЖЕНИЯ в Text: [Items.Name], [ИмяПараметра], [Итог1], [Date], номер страницы [Page#], число страниц [TotalPages#] (без решётки [TotalPages] даёт 0), номер строки [Row#]; в тексте может быть несколько выражений: «Выбрано: [Selected]; найдено: [Found]». Вызов метода скрипта: [Status([Items.Qty])], формат: [Format(\"{0:dd.MM.yyyy}\", [Items.Created])]. Условие: [Iif([Items.Done], \"Да\", \"Нет\")].\n" +
            "ФОРМАТ ЧИСЕЛ И ДАТ у TextObject (применяется к каждому выражению в тексте отдельно): Format=\"Date\" Format.Format=\"dd.MM.yyyy HH:mm\", Format=\"Custom\" Format.Format=\"dd.MM.yyyy\"; Format=\"Number\" Format.UseLocale=\"false\" Format.DecimalDigits=\"2\" Format.DecimalSeparator=\",\" Format.GroupSeparator=\" \" Format.NegativePattern=\"1\" даёт «1 234,50»; Format=\"Currency\" Format.UseLocale=\"true\" даёт «1 234,50 ₽».\n" +
            "СТИЛИ: <Styles><Style Name=\"EvenRow\" Fill.Color=\"WhiteSmoke\" ApplyBorder=\"false\" ApplyTextFill=\"false\" ApplyFont=\"false\"/></Styles>, у DataBand EvenStyle=\"EvenRow\" (зебра). Условная подсветка: <Highlight><Condition Expression=\"Value == 0\" Fill.Color=\"…\"/></Highlight> внутри TextObject.\n" +
            "ЧТО КЛИЕНТ МОЛЧА ПРОПУСКАЕТ (ошибки нет, отчёт получается неверным): неизвестный элемент, атрибут, значение перечисления, шрифт или цвет; DataSource полосы на несуществующую таблицу (одна строка вместо данных); Evaluator итога на несуществующую полосу (итог 0); дробная часть через запятую в размерах (объекты налезают друг на друга). validate_report ловит часть таких случаев предупреждениями, остальное проверяй сверкой с образцом.\n" +
            "ОШИБКИ, которые клиент показывает: компилятор скрипта по-русски с номером строки и столбца («(21,15): Error CS1056: Непредусмотренный символ \"$\"» это C# 6; ?. даёт CS1525; out var даёт CS1026), опечатка в колонке «Error CS0103: Имя \"Rows\" отсутствует в текущем контексте» (называет источник, а не колонку), испорченный XML «Cannot load the file. Unknown file format» без строки.\n" +
            "КЛИЕНТ. «Построить отчёт» в меню есть только при выделении ровно одного объекта и только для типов из source_types_names (у документов типа ecm_doc нет меню для папок). Отчёт по нескольким объектам делай через окно выбора: образец «Отчёт с диалогом выбора» открывает его, когда objects_ids пуст, то есть при запуске из вкладки «Отчёты» без выделения (из меню на одном объекте он строится сразу). «Состав выбранных объектов» в образце объявлен для ecm_doc; для папок и проектов задай их тип (list_types) в параметре source_types_names и в types при сохранении.\n" +
            "КАК ПИСАТЬ ОТЧЁТ: ближайший образец (find_reports samples=true) → open_report sample → patch_report (колонки: Dictionary, скрипт, текст и размеры объектов) → validate_report → save_report. Клиентский шаблон ReportTemplate.frx не копируй. Скрипт и контейнер: report_help topic=frx_script и frx_api.";

        private const string FrxScript =
            "СКРИПТ .frx (<ScriptText>)\n" +
            "Язык C# 5 (старый компилятор FastReport): НЕЛЬЗЯ $\"…\", ?. и ?[], nameof, члены с телом-выражением (=>), out var, is T x, ??=, значения по умолчанию у автосвойств, using static. Можно лямбды, LINQ, async/await, string.Format, out T x с объявлением выше. validate_report ищет запрещённое; настоящую компиляцию выполнит клиент.\n" +
            "Проверенный каркас (все три образца собираются так):\n" +
            "using System; using System.Collections.Generic; using System.Data; using System.Linq; using System.Threading; using FastReport; using FastReport.Data; using Ascon.Pilot.DataModifier; using Ascon.Pilot.DataClasses; using Ascon.Pilot.ReportCommon;\n" +
            "namespace FastReport\n" +
            "{\n" +
            "  public class ReportScript\n" +
            "  {\n" +
            "    private DataTable _objects;\n" +
            "\n" +
            "    private void _StartReport(object sender, EventArgs e)\n" +
            "    {\n" +
            "      _objects = new DataTable(\"Objects\");\n" +
            "      _objects.Columns.Add(\"Name\", typeof(string));   // колонки как в Dictionary\n" +
            "      var accessKey = (string)Report.GetParameterValue(ReportConstants.ACCESS_KEY_PARAM_NAME);\n" +
            "      var connectionId = (string)Report.GetParameterValue(ReportConstants.CONNECTION_ID_PARAM_NAME);\n" +
            "      ReportContainerKeeper.BuildReportData(accessKey, connectionId, BuildReportData);   // окно прогресса клиента; возвращается, когда данные собраны\n" +
            "      Report.RegisterData(_objects, \"Objects\");\n" +
            "      Report.GetDataSource(\"Objects\").Enabled = true;\n" +
            "      Data1.DataSource = Report.GetDataSource(\"Objects\");\n" +
            "      Report.SetParameterValue(\"ObjCount\", _objects.Rows.Count);\n" +
            "    }\n" +
            "\n" +
            "    private void BuildReportData(IReportContainer container, IReportProgressListener progress, CancellationToken cancel)\n" +
            "    {\n" +
            "      // читаем Pilot через container, заполняем _objects; progress.BeginStage(\"Сбор данных\", n); progress.AddProgress(1); cancel.ThrowIfCancellationRequested();\n" +
            "    }\n" +
            "  }\n" +
            "}\n" +
            "Правила:\n" +
            "- Имя Data1 в скрипте это DataBand отчёта по Name; переименовал полосу, поправь скрипт.\n" +
            "- RegisterData и SetParameterValue вызывай в _StartReport после BuildReportData (так во всех проверенных образцах); перегрузки RegisterData(DataTable, string, bool) нет.\n" +
            "- Параметры клиента: ReportConstants.ACCESS_KEY_PARAM_NAME, CONNECTION_ID_PARAM_NAME, TIME_ZONE_OFFSET_PARAM_NAME (минуты), OBJECTS_IDS_PARAM_NAME (GUID через «;», пусто если объекты не выделены). Параметры из Dictionary читай Report.GetParameterValue(\"DateFrom\"); даты Pilot хранит в UTC, прибавляй timezone_offset вручную.\n" +
            "- Отмена пользователем: cancel.ThrowIfCancellationRequested() в циклах (OperationCanceledException). Ошибку для пользователя бросай InvalidOperationException(\"понятный текст\"); как клиент покажет исключение скрипта, на устройстве не проверялось.\n" +
            "- Подключённые сборки: Ascon.Pilot.ClientCore/DataModifier/DataClasses/Common/ReportCommon, netstandard, WindowsBase (в BIM ещё BIM-сборки); сторонних библиотек нет.\n" +
            "- Объекты, получаемые от backend.GetObjects, могут быть null или с Id=Guid.Empty (не найдены): пропускай.\n" +
            "Контейнер и модель данных: report_help topic=frx_api.";

        private const string FrxApi =
            "API КОНТЕЙНЕРА ОТЧЁТА (Ascon.Pilot.ReportCommon + DataModifier/DataClasses, .frx; проверено по сборкам клиента 26.20 и построением)\n" +
            "IReportContainer: DialogsService, FilesProvider, ModifierBackend, ReportMessageBackend, SearchService.\n" +
            "- container.ModifierBackend: CurrentPerson() (метод!), GetObjects(Guid[]) (синхронно; ненайденные приходят как null или Guid.Empty) и GetObject(id), GetTypes() → IReadOnlyDictionary<int, INType> (TryGetValue(obj.TypeId, out type)), GetPeople() → словарь по CreatorId, GetOrganisationUnits(), GetMetadata(), GetUserStates(), GetObjectSecurity(id), GetSubscribers(id); есть Async-варианты.\n" +
            "- container.DialogsService.SelectObjects(connectionId, new ObjectSelectionParameters { AllowMultiSelect = true, TypeNames = new[] { \"ecm_doc\" } }) → список GUID выбранного или пусто/null, если пользователь закрыл окно. Блокирует поток отчёта до ответа; SelectOrgUnits(...) для оргструктуры.\n" +
            "- container.FilesProvider.OpenFile(INFile) → Stream (дорого, открывай только нужное). container.SearchService.Search(string) → Guid. container.ReportMessageBackend: LoadChat, LoadMessages.\n" +
            "- progress (IReportProgressListener): BeginStage(\"Текст этапа\", число шагов), AddProgress(n).\n" +
            "INObject: Id, TypeId (int), ParentId, Created (UTC), CreatorId (int), Attributes (TryGetValue(системное_имя, out DValue)), Children (c.ObjectId, c.TypeId), ActualFileSnapshot.Files (INFile: Name, Size, Md5, IsDeleted; ActualFileSnapshot может быть null), Relations, StateInfo.\n" +
            "DValue: Value (object), DateValue (DateTime?), ArrayValue, StrValue, IntValue… INType: Id, Name, Title, IsService (служебные типы пользователю не показывай), Attributes (a.Name, a.ShowInTree, a.DisplaySortOrder). INPerson: Id, DisplayName, Login. INOrganisationUnit, INMessage (LoadMessages).\n" +
            "Приёмы из образцов: имя объекта строится из атрибутов типа с ShowInTree по DisplaySortOrder (так клиент показывает его в дереве); дата атрибута AttrText: value.DateValue.Value.ToString(\"dd.MM.yyyy\"); вес файлов files.Sum(f => f.Size) / 1048576.0.\n" +
            "Системные имена типов и атрибутов бери из list_types и get_type (в отчёте они идут как есть). Служебные объекты (замечания, отчёты, папки замечаний) обычный поиск не видит: обходи их от родителя.";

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
