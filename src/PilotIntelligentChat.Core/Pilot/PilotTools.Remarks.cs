using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Mcp;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>Страницы документов и замечания: картинка страницы для модели, чтение замечаний, рисование замечаний.</summary>
    public sealed partial class PilotTools
    {
        public const double DefaultPageScale = 1.5;
        public const double MinPageScale = 0.5;
        public const double MaxPageScale = 4;

        /// <summary>Длинная сторона картинки страницы в пикселях. Провайдеры моделей ужимают картинки больше примерно 1568 px, и тогда координаты модели не совпадают с пикселями.</summary>
        public const double MaxPageImageSide = 1568;
        private const int MaxRemarkDocuments = 200;

        private IEnumerable<ToolEntry> RemarksEntries()
        {
            const string g = PilotToolGroups.Remarks;

            yield return ReadTool(g, "get_page_image",
                "Страница документа (PDF или XPS) картинкой: чертёж, штамп, подписи. Нужна модель с изображениями. Фигуры add_remarks ставятся в пикселях этой картинки (от левого верха) с теми же page и scale.",
                Schema(new JObject
                {
                    ["id"] = Str("GUID документа"),
                    ["page"] = Num("Номер страницы с 1, по умолчанию 1"),
                    ["scale"] = new JObject { ["type"] = "number", ["description"] = "Пикселей на единицу страницы: 0.5-4, по умолчанию " + DefaultPageScale.ToString(CultureInfo.InvariantCulture) + ". Мелкое: 2-3" },
                    ["file"] = Str("Имя файла, если их несколько; без него XPS, иначе PDF"),
                }, "id"), PageImageAsync);

            var remarks = new JObject
            {
                ["max"] = Num("До 5000, по умолчанию 1000"),
                ["geometry"] = Flag("Границы фигур в единицах страницы (качает XPS)"),
            };
            AddObjectSelectors(remarks);
            yield return ReadTool(g, "get_remarks",
                "Замечания документов (до " + MaxRemarkDocuments + " документов): тип, текст, автор, дата, страницы, виды фигур. Набор sN (set_view, set_transform).",
                Schema(remarks), GetRemarksAsync);

            var shape = new JObject
            {
                ["shape"] = Str("rectangle (x,y левый верх), ellipse (x,y центр), triangle, arrow (x,y остриё, хвост +width,+height), line, polyline, polygon, ink, point"),
                ["unit"] = Str("px (по умолчанию) или fraction: доли 0-1"),
                ["x"] = new JObject { ["type"] = "number" },
                ["y"] = new JObject { ["type"] = "number" },
                ["width"] = new JObject { ["type"] = "number" },
                ["height"] = new JObject { ["type"] = "number" },
                ["page"] = Num("Страница с 1, по умолчанию 1"),
                ["color"] = Str(RemarkColors),
                ["strokeWidth"] = new JObject { ["type"] = "number" },
                ["points"] = Str("Вершины polyline, polygon, ink: x1,y1;x2,y2;..."),
                ["cloud"] = Flag("Облачная граница (polyline, polygon)"),
                ["startEnding"] = Str("Начало arrow, line: none или openarrow"),
                ["endEnding"] = Str("Конец arrow, line: openarrow (у arrow по умолчанию) или none"),
            };
            var item = new JObject
            {
                ["id"] = Str("GUID документа"),
                ["comment"] = Str("Текст замечания"),
                ["find"] = Str("Что выделить: ошибочное слово, не предложение; как в doc_text"),
                ["context"] = Str("Если find на странице не один раз: фраза из той же строки с find внутри; выделится только find"),
                ["page"] = Num("Страница с 1, где искать; без неё любая"),
                ["occurrence"] = Num("Вхождение с 0"),
                ["style"] = Str("highlight (по умолчанию), underline, strikeout"),
                ["color"] = Str(RemarkColors),
                ["shapes"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "object", ["properties"] = shape, ["required"] = new JArray("shape") }, ["description"] = "Фигуры: пиксели get_page_image или доли" },
                ["type"] = Str("Тип замечания, по умолчанию doc_issue"),
                ["file"] = Str("Файл, как у get_page_image"),
                ["attributes"] = new JObject { ["type"] = "object", ["description"] = "Имя → значение. При remark-required-attributes спроси значения у пользователя." },
            };
            yield return WriteTool(g, "add_remarks",
                "Замечания PDF/XPS (до " + MaxRemarkItems + ", одна карточка). Текст: find из doc_text и comment. Фигуры: shapes в пикселях get_page_image с теми же page и scale. Набор set как items. Проверь get_remarks. При «не подтверждено» уточни решение до повтора.",
                Schema(new JObject
                {
                    ["items"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "object", ["properties"] = item, ["required"] = new JArray("id") }, ["description"] = "Замечания" },
                    ["set"] = Str("Вместо items: набор, одна строка = одно замечание к тексту"),
                    ["scale"] = new JObject { ["type"] = "number", ["description"] = "Масштаб картинки get_page_image, по умолчанию " + DefaultPageScale.ToString(CultureInfo.InvariantCulture) },
                    ["dryRun"] = Flag("Только показать, что будет нарисовано"),
                }), AddRemarksAsync);
        }

        private const string RemarkColors = "Цвет: red, green, blue, yellow, orange, purple, black, gray или #RRGGBB";
        private const int MaxRemarkItems = 200;

        private async Task<McpToolResult> AddRemarksAsync(JObject args, CancellationToken ct)
        {
            var request = new RemarkRequest { Scale = Math.Min(MaxPageScale, Math.Max(MinPageScale, Double(args, "scale", DefaultPageScale))) };
            var setId = Optional(args, "set");
            if (setId != null)
            {
                var store = DataSetScope.Current ?? throw new PilotToolException("Наборы результатов здесь недоступны.");
                var set = store.Get(setId);
                var idIndex = set.ColumnIndex(Optional(args, "idColumn") ?? "id");
                int Column(string name) => set.TryColumnIndex(name);
                var comment = Column("comment");
                var find = Column("find");
                var page = Column("page");
                var style = Column("style");
                var color = Column("color");
                var occurrence = Column("occurrence");
                var contextColumn = Column("context");
                var fileColumn = Column("file");
                if (find < 0)
                    throw new PilotToolException("В наборе нет колонки find (фраза для выделения). Для фигур передай items.");
                foreach (var row in set.Rows)
                {
                    if (!Guid.TryParse(Cells.Text(row[idIndex]), out var documentId))
                        throw new PilotToolException("В колонке с id документа не GUID: «" + Cells.Text(row[idIndex]) + "».");
                    var phrase = Cells.Text(row[find]);
                    if (string.IsNullOrWhiteSpace(phrase))
                        continue;
                    var item = new RemarkItem { DocumentId = documentId, Comment = comment >= 0 ? Cells.Text(row[comment]) : null, Find = phrase };
                    if (page >= 0 && Cells.TryNumber(row[page], out var pageNumber))
                        item.Page = (int)pageNumber;
                    if (occurrence >= 0 && Cells.TryNumber(row[occurrence], out var occurrenceNumber))
                        item.Occurrence = (int)occurrenceNumber;
                    if (contextColumn >= 0 && !string.IsNullOrWhiteSpace(Cells.Text(row[contextColumn])))
                        item.Context = Cells.Text(row[contextColumn]);
                    if (fileColumn >= 0 && !string.IsNullOrWhiteSpace(Cells.Text(row[fileColumn])))
                        item.File = Cells.Text(row[fileColumn]);
                    if (style >= 0 && !string.IsNullOrWhiteSpace(Cells.Text(row[style])))
                        item.Style = Cells.Text(row[style]);
                    if (color >= 0 && !string.IsNullOrWhiteSpace(Cells.Text(row[color])))
                        item.Color = Cells.Text(row[color]);
                    request.Items.Add(item);
                }
            }
            else
            {
                var items = args["items"] as JArray ?? throw new PilotToolException("Не заданы замечания: передай items или set.");
                foreach (var token in items.OfType<JObject>())
                    request.Items.Add(ParseRemark(token));
            }

            if (request.Items.Count == 0)
                throw new PilotToolException("Нет ни одного замечания: у каждого нужны id документа и find или shapes.");
            if (request.Items.Count > MaxRemarkItems)
                throw new PilotToolException("Замечаний " + request.Items.Count + ", за один вызов не больше " + MaxRemarkItems + ".");
            for (var i = 0; i < request.Items.Count; i++)
            {
                var item = request.Items[i];
                if (string.IsNullOrWhiteSpace(item.Find) && item.Shapes.Count == 0)
                    throw new PilotToolException("Замечание " + (i + 1) + ": нужна фраза find или фигуры shapes.");
                if (!string.IsNullOrWhiteSpace(item.Context) && !string.IsNullOrWhiteSpace(item.Find) && item.Context.IndexOf(item.Find, StringComparison.OrdinalIgnoreCase) < 0)
                    throw new PilotToolException("Замечание " + (i + 1) + ": фраза context должна содержать find слово в слово (выделится только find).");
            }

            return await WriteAsync(() => _gateway.PlanAddRemarksAsync(request, ct), "add_remarks", ct, Bool(args, "dryRun", false)).ConfigureAwait(false);
        }

        private static RemarkItem ParseRemark(JObject token)
        {
            var item = new RemarkItem
            {
                DocumentId = GuidArg(token, "id"),
                Comment = Optional(token, "comment"),
                Find = Optional(token, "find"),
                Context = Optional(token, "context"),
                Page = Math.Max(0, Int(token, "page", 0)),
                Occurrence = Math.Max(0, Int(token, "occurrence", 0)),
                Style = Optional(token, "style") ?? "highlight",
                Color = Optional(token, "color") ?? "red",
                TypeName = Optional(token, "type"),
                File = Optional(token, "file"),
                Attributes = Attributes(token),
            };
            if (token["shapes"] is JArray shapes)
            {
                foreach (var shape in shapes.OfType<JObject>())
                {
                    // Размер по умолчанию: 100×60 пикселей или 0.1×0.05 страницы.
                    var fractions = string.Equals((Optional(shape, "unit") ?? "").Trim(), "fraction", StringComparison.OrdinalIgnoreCase);
                    item.Shapes.Add(new RemarkShape
                    {
                        Shape = Optional(shape, "shape"),
                        X = Double(shape, "x", 0),
                        Y = Double(shape, "y", 0),
                        Unit = Optional(shape, "unit") ?? "px",
                        Width = Double(shape, "width", fractions ? 0.1 : 100),
                        Height = Double(shape, "height", fractions ? 0.05 : 60),
                        Page = Int(shape, "page", 1),
                        Color = Optional(shape, "color") ?? "red",
                        StrokeWidth = Double(shape, "strokeWidth", 2),
                        Points = Optional(shape, "points") ?? "",
                        Cloud = Bool(shape, "cloud", false),
                        StartEnding = Optional(shape, "startEnding") ?? "",
                        EndEnding = Optional(shape, "endEnding") ?? "",
                    });
                }
            }
            return item;
        }

        private async Task<McpToolResult> PageImageAsync(JObject args, CancellationToken ct)
        {
            var id = GuidArg(args, "id");
            var page = Math.Max(1, Int(args, "page", 1));
            var scale = Math.Min(MaxPageScale, Math.Max(MinPageScale, Double(args, "scale", DefaultPageScale)));

            var image = await _gateway.GetPageImageAsync(id, page, scale, Optional(args, "file"), ct).ConfigureAwait(false);
            var caption = "страница " + image.Page + " из " + image.Pages + ", " + image.PixelWidth + "x" + image.PixelHeight + " px";
            var answer = new JObject
            {
                ["file"] = image.FileName,
                ["page"] = image.Page,
                ["pages"] = image.Pages,
                ["pixelWidth"] = image.PixelWidth,
                ["pixelHeight"] = image.PixelHeight,
                ["scale"] = Math.Round(image.Scale, 3),
                ["pageWidth"] = Math.Round(image.PageWidth, 1),
                ["pageHeight"] = Math.Round(image.PageHeight, 1),
                ["note"] = "Координаты x и y в пикселях картинки, начало слева сверху. " + (image.Kind == "pdf"
                    ? "Это PDF: замечания на него рисуются так же, как на XPS. Для фигур передавай в add_remarks тот же page и scale=" + Math.Round(image.Scale, 3).ToString(CultureInfo.InvariantCulture) + "."
                    : "Для фигур в add_remarks передавай тот же page и scale=" + Math.Round(image.Scale, 3).ToString(CultureInfo.InvariantCulture) + "."),
            };
            if (image.Kind == "pdf")
                answer["kind"] = "pdf";
            answer["note"] = (string)answer["note"] + " Или в долях страницы: unit=fraction, x, y, width, height от 0 до 1 (не зависят от размера картинки у модели).";
            if (image.Scale < scale * 0.97)
                answer["note"] = "Масштаб уменьшен с " + scale.ToString(CultureInfo.InvariantCulture) + " до " + Math.Round(image.Scale, 3).ToString(CultureInfo.InvariantCulture) + ": картинка не больше " + MaxPageImageSide.ToString(CultureInfo.InvariantCulture) + " px по длинной стороне. " + (string)answer["note"];
            return McpToolResult.OkWithImages(answer.ToString(Newtonsoft.Json.Formatting.None), new[] { new ToolImage("image/png", image.Png, caption) });
        }

        private async Task<McpToolResult> GetRemarksAsync(JObject args, CancellationToken ct)
        {
            var ids = ObjectIds(args, MaxRemarkDocuments);
            var max = Clamp(Int(args, "max", 1000), 1, 5000);
            var table = await _gateway.GetRemarksAsync(ids, Bool(args, "geometry", false), ct).ConfigureAwait(false);
            if (table.Rows.Count > max)
            {
                table.Note = (table.Note == null ? "" : table.Note + ". ") + "Замечаний " + table.Rows.Count + ", показаны первые " + max;
                table.Rows.RemoveRange(max, table.Rows.Count - max);
            }
            return TableResult(table, "Замечания (" + table.Total + ")");
        }

        private static double Double(JObject args, string name, double fallback)
        {
            var token = args[name];
            if (token == null || token.Type == JTokenType.Null)
                return fallback;
            return token.Type == JTokenType.Float || token.Type == JTokenType.Integer
                ? (double)token
                : double.TryParse((string)token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;
        }
    }
}
