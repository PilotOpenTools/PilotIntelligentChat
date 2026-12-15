using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Ascon.Pilot.SDK;
using PilotIntelligentChat.Core.Documents;
using PilotIntelligentChat.Core.Pilot;
using PilotIntelligentChat.Markup;
using PilotIntelligentChat.Plugin.Hosting;
using AsconMarkup = Ascon.Pilot.DataClasses.Markups.Markup;
using NetIntelligentChat.Core.Localization;

namespace PilotIntelligentChat.Plugin.Pilot
{
    /// <summary>
    /// Страницы документов и замечания. Замечание Pilot лежит так: документ → папка doc_remarksFolder (секретная, атрибут annotation_version =
    /// время текущего файла) → объект замечания (атрибуты markups, markups_version, text). Так их создаёт сам клиент.
    /// </summary>
    internal sealed partial class PilotGateway
    {
        private const string RemarksFolderType = "doc_remarksFolder";
        private const string DefaultRemarkType = "doc_issue";
        private const long MaxPageFileBytes = 120L * 1024 * 1024;
        private const double MaxImageSide = PilotTools.MaxPageImageSide;
        private const int GeometryDocuments = 30;

        // ---- файл документа для страниц и замечаний (XPS или PDF) ----

        /// <summary>
        /// Файл, по которому строятся картинка страницы и замечания. Размеры страниц и положение текста берутся из него же,
        /// поэтому пиксели get_page_image и замечания всегда считаются по одному и тому же файлу.
        /// </summary>
        private sealed class PageFile
        {
            public IFile File;
            public byte[] Bytes;
            public bool IsPdf;
            public List<XpsPageSize> Sizes;
            private List<XpsPage> _xpsPages;
            private List<XpsTextBlock> _blocks;

            /// <summary>Куски текста со страниц (у XPS из Glyphs, у PDF слова PdfPig) в единицах 1/96 дюйма.</summary>
            public List<XpsTextBlock> Blocks()
            {
                if (_blocks != null)
                    return _blocks;
                if (IsPdf)
                    return _blocks = PdfSupport.Blocks(Bytes);
                _xpsPages = _xpsPages ?? XpsPackage.Pages(Bytes);
                return _blocks = XpsText.Blocks(_xpsPages);
            }

            /// <param name="context">Если задана, ищется она, а выделяется только <paramref name="phrase"/> внутри неё.</param>
            public List<XpsTextBlock> Find(string phrase, string context = null)
            {
                var gap = IsPdf ? PilotIntelligentChat.Pdf.PdfTextReader.ColumnGapEm : 0;
                return string.IsNullOrWhiteSpace(context) ? XpsText.Find(Blocks(), phrase, gap) : XpsText.FindWithin(Blocks(), context, phrase, gap);
            }
        }

        private static readonly string[] XpsExtensions = { ".xps", ".oxps" };
        private static readonly string[] PdfExtensions = { ".pdf" };

        /// <summary>Файл по имени (точному или части) среди файлов с нужными расширениями; без имени первый.</summary>
        private static IFile PickByName(IList<IFile> files, string fileName, params string[] extensions)
        {
            var candidates = files.Where(f => extensions.Any(e => f.Name.EndsWith(e, StringComparison.OrdinalIgnoreCase))).ToList();
            return string.IsNullOrWhiteSpace(fileName)
                ? candidates.FirstOrDefault()
                : candidates.FirstOrDefault(f => string.Equals(f.Name, fileName, StringComparison.OrdinalIgnoreCase)) ?? candidates.FirstOrDefault(f => f.Name.IndexOf(fileName, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>XPS предпочтительнее (клиент рисует его как есть); PDF берётся, если XPS нет или файл назван явно. Один выбор для картинки и для замечаний.</summary>
        private static IFile PickPageFile(IList<IFile> files, string fileName, out bool isPdf)
        {
            var xps = PickByName(files, fileName, XpsExtensions);
            if (xps != null)
            {
                isPdf = false;
                return xps;
            }
            var pdf = PickByName(files, fileName, PdfExtensions);
            isPdf = pdf != null;
            return pdf;
        }

        private static PilotToolException NoPageFile(IList<IFile> files, string fileName)
        {
            if (files.Count == 0)
                return new PilotToolException("У документа нет файлов.", "no-files");
            if (!string.IsNullOrWhiteSpace(fileName) && files.Any(f => f.Name.IndexOf(fileName, StringComparison.OrdinalIgnoreCase) >= 0))
                return new PilotToolException("Файл «" + fileName + "» не PDF и не XPS: страницы и замечания работают только с этими форматами (есть: " + string.Join(", ", files.Take(10).Select(f => f.Name)) + ").", "not-pdf-xps");
            return new PilotToolException("У документа нет PDF или XPS файла" + (string.IsNullOrWhiteSpace(fileName) ? "" : " с именем «" + fileName + "»") + " (есть: " + string.Join(", ", files.Take(10).Select(f => f.Name)) +
                                          "). Страницы и замечания работают только с PDF и XPS: другие форматы (docx и т. п.) не поддержаны, нужна PDF- или XPS-копия.", "not-pdf-xps");
        }

        private async Task<byte[]> DownloadFileAsync(IFile file, CancellationToken cancellation)
        {
            if (file.Size > MaxPageFileBytes)
                throw new PilotToolException("Файл «" + file.Name + "» больше " + MaxPageFileBytes / 1048576 + " МБ: страница не строится.");
            using (var memory = new MemoryStream((int)Math.Min(file.Size, int.MaxValue)))
            {
                await StreamFileAsync(file, (buffer, count) =>
                {
                    memory.Write(buffer, 0, count);
                    return Task.FromResult(0);
                }, cancellation).ConfigureAwait(false);
                return memory.ToArray();
            }
        }

        private async Task<PageFile> LoadPageFileAsync(IDataObject document, string fileName, CancellationToken cancellation)
        {
            RequireFiles();
            var files = await OnUi(() => document.Files.ToList()).ConfigureAwait(false);
            var picked = PickPageFile(files, fileName, out var isPdf);
            if (picked == null)
                throw NoPageFile(files, fileName);
            var documentName = await OnUi(() => document.DisplayName).ConfigureAwait(false);
            var file = new PageFile { File = picked, IsPdf = isPdf, Bytes = await DownloadFileAsync(picked, cancellation).ConfigureAwait(false) };
            file.Sizes = PageSizes(file, documentName);
            return file;
        }

        private static List<XpsPageSize> PageSizes(PageFile file, string documentName)
        {
            try
            {
                return file.IsPdf ? PdfSupport.Pages(file.Bytes) : XpsGeometry.Pages(file.Bytes);
            }
            catch (InvalidDataException ex)
            {
                throw new PilotToolException("«" + documentName + "» (" + file.File.Name + "): " + ex.Message);
            }
        }

        // ---- картинка страницы ----

        public async Task<PageImage> GetPageImageAsync(Guid documentId, int page, double scale, string fileName, CancellationToken cancellation)
        {
            var document = await LoadOneAsync(documentId).ConfigureAwait(false);
            var name = await OnUi(() => document.DisplayName).ConfigureAwait(false);

            // Тот же выбор файла, что и у add_remarks (XPS, иначе PDF): пиксели картинки и замечания считаются по одному файлу.
            RequireFiles();
            var files = await OnUi(() => document.Files.ToList()).ConfigureAwait(false);
            var picked = PickPageFile(files, fileName, out var isPdf);
            if (picked == null)
                throw NoPageFile(files, fileName);
            if (isPdf)
                return await GetPdfPageImageAsync(picked, name, page, scale, cancellation).ConfigureAwait(false);

            var xps = new PageFile { File = picked, Bytes = await DownloadFileAsync(picked, cancellation).ConfigureAwait(false) };
            var sizes = PageSizes(xps, name);
            if (page > sizes.Count)
                throw new PilotToolException("В «" + xps.File.Name + "» страниц: " + sizes.Count + ", запрошена " + page + ".");

            var size = sizes[page - 1];
            var effective = Math.Min(scale, MaxImageSide / Math.Max(size.Width, size.Height));
            XpsPageRenderer.Rendered rendered;
            try
            {
                rendered = await OnUi(() => XpsPageRenderer.Render(xps.Bytes, page - 1, effective)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidOperationException || ex is FileFormatException || ex is ArgumentException)
            {
                throw new PilotToolException("Страницу «" + xps.File.Name + "» не удалось нарисовать: " + ex.Message);
            }

            return new PageImage
            {
                Png = rendered.Png,
                FileName = xps.File.Name,
                Page = page,
                Pages = sizes.Count,
                PixelWidth = rendered.PixelWidth,
                PixelHeight = rendered.PixelHeight,
                Scale = effective,
                PageWidth = size.Width,
                PageHeight = size.Height,
            };
        }

        private async Task<PageImage> GetPdfPageImageAsync(IFile pdf, string documentName, int page, double scale, CancellationToken cancellation)
        {
            var bytes = await DownloadFileAsync(pdf, cancellation).ConfigureAwait(false);
            PdfPageRenderer.Rendered rendered;
            try
            {
                rendered = await PdfPageRenderer.RenderAsync(bytes, page, scale, MaxImageSide).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TypeLoadException || ex is FileNotFoundException || ex is DllNotFoundException || ex is EntryPointNotFoundException || ex is PlatformNotSupportedException)
            {
                throw new PilotToolException("Рендер PDF встроен в Windows 10 и новее, на этом компьютере он недоступен (" + ex.GetType().Name + ").");
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException || ex is IOException || ex is InvalidOperationException || ex is ArgumentException || ex is UnauthorizedAccessException)
            {
                throw new PilotToolException("PDF «" + pdf.Name + "» (" + documentName + ") не открылся: файл повреждён, защищён паролем или это не PDF (" + ex.Message.Trim() + ").");
            }

            return new PageImage
            {
                Png = rendered.Png,
                FileName = pdf.Name,
                Kind = "pdf",
                Page = page,
                Pages = rendered.Pages,
                PixelWidth = rendered.PixelWidth,
                PixelHeight = rendered.PixelHeight,
                Scale = rendered.Scale,
                PageWidth = rendered.PageWidth,
                PageHeight = rendered.PageHeight,
            };
        }

        // ---- чтение замечаний ----

        private sealed class RemarkRef
        {
            public Guid DocumentId;
            public Guid FolderId;
            public Guid RemarkId;
        }

        public async Task<PilotTable> GetRemarksAsync(Guid[] ids, bool withGeometry, CancellationToken cancellation)
        {
            var documents = await LoadManyAsync(ids).ConfigureAwait(false);
            RequireSomeLoaded(ids, documents);
            var folderTypeId = await OnUi(() => _repository.GetType(RemarksFolderType)?.Id ?? -1).ConfigureAwait(false);
            if (folderTypeId < 0)
                throw new PilotToolException("В этой базе нет типа " + RemarksFolderType + ": замечаний нет.");

            var folderOf = new Dictionary<Guid, Guid>(); // папка → документ
            await OnUi(() =>
            {
                foreach (var document in documents.Values.Where(d => d.State == DataState.Loaded))
                    foreach (var child in document.Children)
                        if (document.TypesByChildren != null && document.TypesByChildren.TryGetValue(child, out var typeId) && typeId == folderTypeId)
                            folderOf[child] = document.Id;
                return 0;
            }).ConfigureAwait(false);

            var folders = await LoadManyAsync(folderOf.Keys.ToList()).ConfigureAwait(false);
            var refs = new List<RemarkRef>();
            await OnUi(() =>
            {
                foreach (var folder in folders.Values.Where(f => f.State == DataState.Loaded))
                    foreach (var remark in folder.Children)
                        refs.Add(new RemarkRef { DocumentId = folderOf[folder.Id], FolderId = folder.Id, RemarkId = remark });
                return 0;
            }).ConfigureAwait(false);

            var remarks = await LoadManyAsync(refs.Select(r => r.RemarkId).ToList()).ConfigureAwait(false);

            // Границы фигур требуют высоты страниц: качаем XPS только тех документов, где есть разметка, и только по просьбе.
            var heights = new Dictionary<Guid, List<XpsPageSize>>();
            var note = new List<string>();
            if (withGeometry)
            {
                var wanted = refs.Where(r => remarks.TryGetValue(r.RemarkId, out var o) && o.State == DataState.Loaded).Select(r => r.DocumentId).Distinct().ToList();
                if (wanted.Count > GeometryDocuments)
                {
                    note.Add("Границы посчитаны для первых " + GeometryDocuments + " документов из " + wanted.Count);
                    wanted = wanted.Take(GeometryDocuments).ToList();
                }
                foreach (var id in wanted)
                {
                    cancellation.ThrowIfCancellationRequested();
                    try
                    {
                        var document = documents[id];
                        heights[id] = (await LoadPageFileAsync(document, null, cancellation).ConfigureAwait(false)).Sizes;
                    }
                    catch (PilotToolException)
                    {
                        // у документа нет XPS или PDF: границ не будет, остальное читается
                    }
                }
            }

            var table = await OnUi(() =>
            {
                var result = new PilotTable { Columns = new[] { "remarkId", "documentId", "document", "type", "text", "author", "created", "format", "pages", "shapes", "current" } };
                var unreadable = 0;
                foreach (var r in refs)
                {
                    if (!remarks.TryGetValue(r.RemarkId, out var remark) || remark.State != DataState.Loaded || InBin(remark) || Gone(remark))
                        continue;
                    var document = documents[r.DocumentId];
                    var attributes = remark.Attributes;
                    var text = attributes.TryGetValue("text", out var textValue) ? textValue as string : null;
                    var format = "none";
                    var pages = new SortedSet<int>();
                    var shapes = new List<string>();
                    bool? current = null;
                    try
                    {
                        if (attributes.TryGetValue("annotation", out var legacy) && legacy is string xml && xml.Length > 0)
                        {
                            format = "legacy";
                            foreach (var item in XpsAnnotationSerializers.Deserialize(xml))
                            {
                                pages.Add(item.PageNumber + 1);
                                shapes.Add(item.Kind + " p" + (item.PageNumber + 1));
                            }
                        }
                        else if (attributes.TryGetValue("markups", out var raw) && raw is byte[] bytes && bytes.Length > 0)
                        {
                            format = "markup";
                            var ticks = document.ActualFileSnapshot?.Created.ToUniversalTime().Ticks ?? 0;
                            heights.TryGetValue(r.DocumentId, out var sizes);
                            var description = MarkupCodec.Describe(bytes, ticks, p => sizes != null && p >= 1 && p <= sizes.Count ? sizes[p - 1].Height : (double?)null);
                            current = description.IsCurrent;
                            foreach (var shape in description.Shapes)
                            {
                                pages.Add(shape.Page);
                                shapes.Add(shape.Subtype + " p" + shape.Page + (shape.X == null ? "" : " [" + Num(shape.X) + "," + Num(shape.Y) + "," + Num(shape.Width) + "," + Num(shape.Height) + "]"));
                            }
                        }
                    }
                    catch (Exception ex) when (!(ex is OperationCanceledException))
                    {
                        unreadable++;
                        format += " (не разобрано: " + ex.GetType().Name + ")";
                    }

                    result.Rows.Add(new object[]
                    {
                        r.RemarkId.ToString(), r.DocumentId.ToString(), document.DisplayName, remark.Type?.Name, text,
                        remark.Creator?.DisplayName, PilotTime.Iso(remark.Created), format,
                        string.Join(",", pages), string.Join("; ", shapes), current,
                    });
                }
                result.Total = result.Rows.Count;
                if (unreadable > 0)
                    note.Add("Не разобрана разметка у " + unreadable + " замечаний");
                if (documents.Values.Any(d => d.State != DataState.Loaded))
                    note.Add("Часть документов не загрузилась или недоступна");
                if (withGeometry)
                    note.Add("Границы фигур [x,y,ширина,высота] в единицах страницы 1/96 дюйма, от левого верхнего угла");
                result.Note = note.Count == 0 ? null : string.Join(". ", note);
                return result;
            }).ConfigureAwait(false);
            return table;
        }

        private static string Num(double? value) => value?.ToString("0.#", CultureInfo.InvariantCulture);

        // ---- рисование замечаний ----

        private sealed class RemarkEntry
        {
            public Guid RemarkId;
            public Guid DocumentId;
            public Guid FolderId;
            public bool NewFolder;
            public DateTime FolderVersion;
            public int TypeId;
            public byte[] Markups;
            public long Ticks;
            public string Comment;
            public string Label;

            /// <summary>Поля типа замечания, которые задал вызов (обязательные поля типа и другие).</summary>
            public List<KeyValuePair<IAttribute, object>> Fields = new List<KeyValuePair<IAttribute, object>>();

            /// <summary>Те же поля словами для карточки подтверждения.</summary>
            public string FieldsText;

            /// <summary>Такое же замечание уже есть у документа (или повторено в этом же вызове): не создаётся.</summary>
            public bool Duplicate;
        }

        /// <summary>Замечания папки текущей версии: байты markups и текст, для поиска повторов.</summary>
        private async Task<List<KeyValuePair<byte[], string>>> ReadExistingRemarksAsync(IDataObject folder)
        {
            var childIds = await OnUi(() => folder.Children.ToList()).ConfigureAwait(false);
            if (childIds.Count == 0)
                return new List<KeyValuePair<byte[], string>>();
            var children = await LoadManyAsync(childIds).ConfigureAwait(false);
            return await OnUi(() => children.Values
                .Where(c => c.State == DataState.Loaded && !InBin(c) && !Gone(c))
                .Select(c => new KeyValuePair<byte[], string>(
                    c.Attributes.TryGetValue("markups", out var raw) ? raw as byte[] : null,
                    c.Attributes.TryGetValue("text", out var text) ? text as string : null))
                .Where(p => p.Key != null && p.Key.Length > 0)
                .ToList()).ConfigureAwait(false);
        }

        private sealed class RemarkPlan
        {
            public readonly List<RemarkEntry> Items = new List<RemarkEntry>();
            public int FolderTypeId;
        }

        private static List<XpsTextBlock> FindOnPages(PageFile file, string phrase, string context = null)
        {
            try
            {
                return file.Find(phrase, context);
            }
            catch (InvalidDataException ex)
            {
                throw new PilotToolException("«" + file.File.Name + "»: " + ex.Message);
            }
        }

        /// <summary>Страницы PDF с поворотом (/Rotate) не поддержаны: как клиент кладёт замечания на повёрнутую страницу, не проверено.</summary>
        private static void RequireNotRotated(PageFile file, RemarkItem item)
        {
            var pages = item.Shapes.Select(s => s.Page).Concat(item.Page > 0 ? new[] { item.Page } : new int[0]).Distinct();
            foreach (var number in pages)
                if (number >= 1 && number <= file.Sizes.Count && file.Sizes[number - 1].Rotated)
                    throw new PilotToolException("страница " + number + " в «" + file.File.Name + "» повёрнута (/Rotate): замечания на повёрнутые страницы PDF не рисуются. Поверни страницу в исходнике или возьми XPS-копию", "page-rotated");
        }

        private static string NotFoundMessage(PageFile file, RemarkItem item)
        {
            var where = item.Page > 0 ? " на странице " + item.Page : "";
            if (file.Blocks().Count == 0)
                return "в «" + file.File.Name + "» нет текстового слоя" + (file.IsPdf ? " (скан, фото или чертёж" + (file.Sizes.Any(p => p.Rotated) ? ", либо страницы повёрнуты" : "") + ")" : "") +
                       ": фразу не найти, обводи нужное фигурами shapes по картинке get_page_image";
            var searched = string.IsNullOrWhiteSpace(item.Context) ? item.Find : item.Context;
            return "текст «" + Short(searched, 40) + "» не найден" + where + " в «" + file.File.Name + "»: ищи точно как написано в документе (doc_text), по одной строке и без переноса";
        }

        private static AttributeInfo ToInfo(IAttribute a) => new AttributeInfo { Name = a.Name, Title = a.Title, Type = a.Type.ToString(), Obligatory = a.IsObligatory, Service = a.IsService };

        /// <summary>Должность, подразделение или сотрудник (его основная должность) по имени или id.</summary>
        private int ResolveOrgUnit(string token)
        {
            try
            {
                return ResolvePositionId(token);
            }
            catch (PilotToolException first)
            {
                try
                {
                    return FindOrgUnitId(token);
                }
                catch (PilotToolException)
                {
                    throw first;
                }
            }
        }

        private object ParseRemarkField(IAttribute attribute, string raw)
        {
            switch (attribute.Type)
            {
                case AttributeType.OrgUnit:
                    var units = raw.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim()).Where(t => t.Length > 0).Select(ResolveOrgUnit).Distinct().ToArray();
                    if (units.Length == 0)
                        throw new PilotToolException("Поле " + attribute.Name + " («" + attribute.Title + "»): не названа должность или сотрудник.");
                    return units;
                case AttributeType.UserState:
                    return FindUserState(raw);
                case AttributeType.Array:
                    return raw.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim()).Where(t => t.Length > 0).ToArray();
                case AttributeType.ElementBook:
                    return raw;
                default:
                    return Parse(attribute.Type, raw, attribute.Name);
            }
        }

        private string ShowRemarkField(object value)
        {
            if (value is int[] units)
                return string.Join(", ", units.Select(PositionLabel));
            if (value is string[] texts)
                return string.Join(", ", texts);
            if (value is Guid state)
                return ObjectRepositoryExtensions.GetUserStates(_repository).FirstOrDefault(s => s.Id == state)?.Title ?? state.ToString();
            return Short(Show(value), 40);
        }

        /// <summary>
        /// Поля замечания из вызова и обязательные поля типа, которых в них нет. Идёт в потоке клиента: имена
        /// должностей и сотрудников берутся из репозитория.
        /// </summary>
        private List<KeyValuePair<IAttribute, object>> RemarkFieldValues(IType type, IDictionary<string, string> given, string comment, out List<AttributeInfo> missing)
        {
            var attributes = type.Attributes.ToList();
            var infos = attributes.Select(ToInfo).ToList();
            var values = new List<KeyValuePair<IAttribute, object>>();
            foreach (var pair in given ?? new Dictionary<string, string>())
            {
                var info = RemarkFields.Find(infos, pair.Key)
                           ?? throw new PilotToolException("У типа " + type.Name + " нет поля «" + pair.Key + "». Поля типа: get_type.");
                if (info.Service || RemarkFields.IsOwn(info.Name))
                    throw new PilotToolException("Поле " + info.Name + " служебное или его ставит сам модуль (текст замечания это comment): в attributes его передавать не нужно.");
                if (!RemarkFields.CanSet(info.Type))
                    throw new PilotToolException("Поле " + info.Name + " («" + info.Title + "») типа " + info.Type + " модуль не заполняет.");
                var attribute = attributes.First(a => a.Name == info.Name);
                values.RemoveAll(v => v.Key.Name == attribute.Name);
                values.Add(new KeyValuePair<IAttribute, object>(attribute, ParseRemarkField(attribute, pair.Value ?? "")));
            }
            missing = RemarkFields.Missing(infos, values.Select(v => v.Key.Name));
            // Обязательный текст замечания: без comment клиент тоже спросит его окном.
            if (string.IsNullOrWhiteSpace(comment) && infos.Any(a => a.Name == "text" && a.Obligatory && !a.Service))
                throw new PilotToolException("У типа " + type.Name + " обязателен текст замечания: задай comment.");
            return values;
        }

        public async Task<WritePlan> PlanAddRemarksAsync(RemarkRequest request, CancellationToken cancellation)
        {
            RequireModifier();
            RequireFiles();
            var ids = request.Items.Select(i => i.DocumentId).Distinct().ToList();
            var documents = await LoadManyAsync(ids).ConfigureAwait(false);

            var folderTypeId = await OnUi(() => _repository.GetType(RemarksFolderType)?.Id ?? -1).ConfigureAwait(false);
            if (folderTypeId < 0)
                throw new PilotToolException("В этой базе нет типа " + RemarksFolderType + ": замечания создавать некуда.");

            // Существующие папки замечаний нужны, чтобы положить новое замечание в папку текущей версии файла, а не плодить вторую.
            var folderOf = new Dictionary<Guid, Guid>();
            await OnUi(() =>
            {
                foreach (var document in documents.Values.Where(d => d.State == DataState.Loaded))
                    foreach (var child in document.Children)
                        if (document.TypesByChildren != null && document.TypesByChildren.TryGetValue(child, out var typeId) && typeId == folderTypeId)
                            folderOf[child] = document.Id;
                return 0;
            }).ConfigureAwait(false);
            var folders = await LoadManyAsync(folderOf.Keys.ToList()).ConfigureAwait(false);

            var plan = new RemarkPlan { FolderTypeId = folderTypeId };
            var problems = new List<string>();
            var missingByName = new List<AttributeInfo>();
            var missingTypes = new SortedSet<string>(StringComparer.Ordinal);
            var missingRemarks = 0;
            var newFolders = new Dictionary<Guid, Guid>();

            foreach (var group in request.Items.GroupBy(i => i.DocumentId))
            {
                cancellation.ThrowIfCancellationRequested();
                if (!documents.TryGetValue(group.Key, out var document) || document.State != DataState.Loaded)
                {
                    problems.Add(group.Key + ": документ не загрузился или недоступен");
                    continue;
                }

                var name = await OnUi(() => document.DisplayName).ConfigureAwait(false);
                var snapshot = await OnUi(() => document.ActualFileSnapshot?.Created).ConfigureAwait(false);
                if (snapshot == null)
                {
                    problems.Add(Quote(Short(name, 40)) + ": у документа нет текущей версии файла");
                    continue;
                }
                var versionUtc = snapshot.Value.ToUniversalTime();

                // Папка текущей версии: по атрибуту annotation_version с точностью до секунды (клиент пишет его в местном времени).
                Guid folderId = Guid.Empty;
                await OnUi(() =>
                {
                    foreach (var pair in folderOf.Where(f => f.Value == document.Id))
                    {
                        if (folders.TryGetValue(pair.Key, out var folder) && folder.State == DataState.Loaded && !InBin(folder) && !Gone(folder)
                            && folder.Attributes.TryGetValue("annotation_version", out var value) && value is DateTime date
                            && Math.Abs((date.ToUniversalTime() - versionUtc).TotalSeconds) < 1)
                            folderId = pair.Key;
                    }
                    return 0;
                }).ConfigureAwait(false);
                var isNewFolder = folderId == Guid.Empty;
                if (isNewFolder)
                    folderId = newFolders.TryGetValue(document.Id, out var made) ? made : newFolders[document.Id] = Guid.NewGuid();

                // Файл страниц (XPS, иначе PDF; или тот, что назван в file) скачивается один раз на документ и имя.
                var pageFiles = new Dictionary<string, PageFile>(StringComparer.OrdinalIgnoreCase);
                var firstOfDocument = true;

                // Отпечатки замечаний, которые у документа уже есть (в папке текущей версии), и тех, что добавятся этим вызовом.
                var existing = isNewFolder || !folders.TryGetValue(folderId, out var currentFolder)
                    ? new List<KeyValuePair<byte[], string>>()
                    : await ReadExistingRemarksAsync(currentFolder).ConfigureAwait(false);
                HashSet<string> known = null;
                foreach (var item in group)
                {
                    var label = Quote(Short(name, 30));
                    try
                    {
                        var typeName = string.IsNullOrWhiteSpace(item.TypeName) ? DefaultRemarkType : item.TypeName.Trim();
                        var type = await OnUi(() => _repository.GetType(typeName)).ConfigureAwait(false);
                        if (type == null || string.IsNullOrEmpty(type.Name))
                            throw new PilotToolException("Тип замечания «" + typeName + "» не найден в базе. Типы замечаний ищи через list_types.");

                        // Поля типа проверяются до скачивания файла и до карточки: без обязательных клиент откроет своё окно и будет ждать человека.
                        List<AttributeInfo> missingFields = null;
                        var fields = await OnUi(() => RemarkFieldValues(type, item.Attributes, item.Comment, out missingFields)).ConfigureAwait(false);
                        if (missingFields.Count > 0)
                        {
                            missingRemarks++;
                            foreach (var field in missingFields.Where(f => missingByName.All(m => m.Name != f.Name)))
                                missingByName.Add(field);
                            missingTypes.Add(typeName);
                            continue;
                        }

                        var pageKey = item.File ?? "";
                        if (!pageFiles.TryGetValue(pageKey, out var pageFile))
                            pageFiles[pageKey] = pageFile = await LoadPageFileAsync(document, item.File, cancellation).ConfigureAwait(false);
                        var sizes = pageFile.Sizes;

                        var markups = new List<AsconMarkup>();
                        var parts = new List<string>();
                        RequireNotRotated(pageFile, item);
                        if (!string.IsNullOrWhiteSpace(item.Find))
                        {
                            var hits = FindOnPages(pageFile, item.Find, item.Context).Where(b => item.Page <= 0 || b.Page == item.Page).ToList();
                            if (hits.Count == 0)
                                throw new PilotToolException(NotFoundMessage(pageFile, item), "find-not-found");
                            if (item.Occurrence >= hits.Count)
                                throw new PilotToolException("вхождения №" + item.Occurrence + " нет: найдено " + hits.Count);
                            var hit = hits[item.Occurrence];
                            markups.Add(MarkupBuilder.TextDecoration(markups.Count + 1, hit.Page, hit.X, hit.Y, hit.Width, hit.FontSize * 1.2, item.Style, item.Color, sizes[hit.Page - 1].Height));
                            parts.Add(item.Style + " " + MarkupBuilder.DescribeColor(item.Color) + " «" + Short(item.Find, 30) + "» стр. " + hit.Page);
                        }
                        foreach (var shape in item.Shapes)
                        {
                            if (shape.Page < 1 || shape.Page > sizes.Count)
                                throw new PilotToolException("страницы " + shape.Page + " нет: в документе " + sizes.Count);
                            var pageSize = sizes[shape.Page - 1];
                            markups.Add(MarkupBuilder.Build(markups.Count + 1, MarkupBuilder.ToPixels(shape, request.Scale, pageSize.Width, pageSize.Height), request.Scale, pageSize.Height));
                            parts.Add(shape.Shape + " " + MarkupBuilder.DescribeColor(shape.Color) + " стр. " + shape.Page);
                        }

                        var ticks = versionUtc.Ticks;
                        var packed = MarkupCodec.Pack(ticks, markups);
                        Func<int, double?> heightOf = p => p >= 1 && p <= sizes.Count ? sizes[p - 1].Height : (double?)null;
                        if (known == null)
                        {
                            known = new HashSet<string>();
                            foreach (var old in existing)
                            {
                                try
                                {
                                    known.Add(MarkupCodec.Signature(old.Key, ticks, heightOf, old.Value));
                                }
                                catch (Exception ex) when (!(ex is OperationCanceledException))
                                {
                                    // Замечание в другом или нечитаемом формате: с ним сравнивать нечего.
                                }
                            }
                        }
                        var duplicate = !known.Add(MarkupCodec.Signature(packed, ticks, heightOf, item.Comment));
                        plan.Items.Add(new RemarkEntry
                        {
                            Duplicate = duplicate,
                            RemarkId = Guid.NewGuid(),
                            DocumentId = document.Id,
                            FolderId = folderId,
                            NewFolder = isNewFolder && firstOfDocument && !duplicate,
                            FolderVersion = snapshot.Value,
                            TypeId = type.Id,
                            Markups = packed,
                            Ticks = ticks,
                            Comment = item.Comment,
                            Fields = fields,
                            FieldsText = fields.Count == 0 ? null : await OnUi(() => string.Join("; ", fields.Take(4).Select(f => f.Key.Title + " = " + ShowRemarkField(f.Value)))).ConfigureAwait(false),
                            Label = label + ": " + string.Join(", ", parts) + (string.IsNullOrWhiteSpace(item.Comment) ? "" : " — " + Short(item.Comment, 50)),
                        });
                        firstOfDocument = firstOfDocument && duplicate;
                    }
                    catch (Exception ex) when (ex is PilotToolException || ex is ArgumentException || ex is InvalidDataException)
                    {
                        problems.Add(label + ": " + ex.Message);
                    }
                }
            }
            if (missingRemarks > 0)
                throw new PilotToolException(RemarkFields.MissingMessage(string.Join(", ", missingTypes), missingByName, missingRemarks, request.Items.Count), "remark-required-attributes");
            RaiseProblems(problems, request.Items.Count);

            var fresh = plan.Items.Where(i => !i.Duplicate).ToList();
            var repeats = plan.Items.Count - fresh.Count;
            var lines = new List<string> { "Замечаний: " + fresh.Count + " в документах: " + fresh.Select(i => i.DocumentId).Distinct().Count() };
            lines.AddRange(fresh.Take(6).Select(i => i.Label));
            if (fresh.Count > 6)
                lines.Add("…и ещё " + (fresh.Count - 6));
            var fieldTexts = fresh.Select(i => i.FieldsText).Where(t => t != null).Distinct().ToList();
            if (fieldTexts.Count > 0)
                lines.Add("Поля замечания: " + string.Join(" | ", fieldTexts.Take(2)) + (fieldTexts.Count > 2 ? " …" : ""));
            if (repeats > 0)
                lines.Add("Уже есть, не добавляются повторно: " + repeats);
            if (fresh.Count > 0 && _remarkWindowSeen)
                lines.Add(RemarkWindowNote(fresh.Count));
            return new WritePlan
            {
                Title = Loc.F("Draw remarks: {0}", fresh.Count),
                Lines = lines.ToArray(),
                State = plan,
                NothingToDo = fresh.Count == 0 ? "Такие замечания уже есть у документа (" + repeats + "): ничего не добавлено." : null,
            };
        }

        /// <summary>
        /// Клиент уже показывал окно «Создание замечания» при записи замечаний в этом процессе. Модули клиента (в tn_2 это
        /// Transneft.BlockGraphicsRemarksWithoutComments) перехватывают запись нового замечания и открывают окно по одному на замечание;
        /// «Отмена» в любом из них отклоняет всю запись. Чат окна не создаёт и не закрывает; без такого модуля (проверено в tn_2 после
        /// его удаления) окна нет, поэтому предупреждение в карточке появляется, только когда окно уже было.
        /// </summary>
        private volatile bool _remarkWindowSeen;

        private static string RemarkWindowNote(int count) =>
            "Клиент уже показывал окно «Создание замечания» (модуль вашей организации): оно придёт на каждое из " +
            Math.Min(count, RemarkChunk) + " замечаний подряд, «Сохранить» принимает замечание, «Отмена» отклоняет их все";

        /// <summary>Сколько замечаний уходит в одну запись; окно клиента, если оно есть, открывается на каждое замечание записи.</summary>
        private const int RemarkChunk = 20;

        /// <summary>Дольше этого запись «висела» в клиенте: человек работал с окном, а не клиент просто записал.</summary>
        private static readonly TimeSpan WindowSeen = TimeSpan.FromSeconds(2);

        private async Task<WriteOutcome> ApplyAddRemarksAsync(RemarkPlan plan)
        {
            var timer = Stopwatch.StartNew();
            var results = new Dictionary<Guid, ChunkResult>();
            var stopped = false;
            var stopReason = "остановлено после отклонения сервером";
            var windowSeconds = 0;
            foreach (var repeat in plan.Items.Where(i => i.Duplicate))
                results[repeat.RemarkId] = new ChunkResult { Result = "exists", Message = "такое замечание уже есть: не добавлено" };
            foreach (var chunk in Chunks(plan.Items.Where(i => !i.Duplicate).ToList(), RemarkChunk))
            {
                if (stopped)
                {
                    foreach (var item in chunk)
                        results[item.RemarkId] = new ChunkResult { Result = "skipped", Message = "не выполнено: " + stopReason };
                    continue;
                }

                var held = Stopwatch.StartNew();
                try
                {
                    await OnUi(() =>
                    {
                        Modify(m =>
                        {
                            var folderType = _repository.GetType(plan.FolderTypeId);
                            foreach (var item in chunk)
                            {
                                if (item.NewFolder)
                                {
                                    var folder = m.CreateById(item.FolderId, item.DocumentId, folderType);
                                    folder.MakeSecret();
                                    folder.SetAttribute("annotation_version", item.FolderVersion.ToLocalTime());
                                }
                                var remark = m.CreateById(item.RemarkId, item.FolderId, _repository.GetType(item.TypeId));
                                remark.SetAttributeAsObject("markups", item.Markups);
                                remark.SetAttribute("markups_version", new[] { item.Ticks.ToString(CultureInfo.InvariantCulture) });
                                if (!string.IsNullOrWhiteSpace(item.Comment))
                                    remark.SetAttribute("text", item.Comment);
                                foreach (var field in item.Fields)
                                    SetValue(remark, field.Key.Name, field.Value);
                            }
                        });
                        return 0;
                    }).ConfigureAwait(false);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    foreach (var item in chunk)
                        results[item.RemarkId] = new ChunkResult { Result = "failed", Message = "не записано: " + ex.Message };
                    continue;
                }

                held.Stop();
                // Если клиент держал запись дольше нескольких секунд, это работал человек в окне модуля организации (одно такое окно на замечание).
                var wasHeld = held.Elapsed > WindowSeen;
                if (wasHeld)
                {
                    windowSeconds += (int)held.Elapsed.TotalSeconds;
                    _remarkWindowSeen = true;
                }

                var settled = await WaitSettledAsync(chunk.Select(i => i.RemarkId).ToArray(), o => o.Attributes.ContainsKey("markups")).ConfigureAwait(false);
                foreach (var pair in settled)
                {
                    // «В очереди отправки клиента» модель пересказывала как «подтвердите карточку»; на деле замечание может вовсе не создаться.
                    if (pair.Value.Result == "unconfirmed")
                        pair.Value.Message = wasHeld
                            ? "замечание не появилось: клиент держал запись " + (int)held.Elapsed.TotalSeconds + " с (окно «Создание замечания»), потом сервер ничего не подтвердил за " + (int)(30 + chunk.Count * 0.5) + " с. Если окно закрыли кнопкой «Отмена», модуль организации отклонил все замечания записи"
                            : "сервер не подтвердил замечание за " + (int)(30 + chunk.Count * 0.5) + " с: оно могло не создаться (окно «Создание замечания» ещё открыто, нет связи с сервером или запись отклонена модулем клиента)";
                    results[pair.Key] = pair.Value;
                }
                if (settled.Values.Any(r => r.Result == "rejected"))
                    stopped = true;
                else if (settled.Values.Any(r => r.Result == "unconfirmed"))
                {
                    _remarkWindowSeen = true;
                    // Следующая запись открыла бы окна клиента заново, а человек их, судя по всему, не принял.
                    stopped = true;
                    stopReason = "прошлая запись не подтверждена, повтор открыл бы окна клиента заново";
                }
            }
            var outcome = BulkOutcome(ReportItems(plan.Items, i => i.RemarkId, i => i.Label), results, timer);
            if (results.Values.Any(r => r.Result == "unconfirmed"))
                outcome.Message = (outcome.Message == null ? "" : outcome.Message + ". ") +
                                  "Не говори пользователю, что замечания нарисованы: их, скорее всего, нет. " +
                                  (windowSeconds > 0
                                      ? "Клиент показывал окно «Создание замечания» (модуль организации): спроси, нажал ли пользователь в нём «Сохранить» или «Отмена» (отмена отклоняет все замечания записи). "
                                      : "Если на экране окно «Создание замечания», пользователь должен нажать в нём «Сохранить» или «Отмена». ") +
                                  "Проверь get_remarks по документу и не повторяй add_remarks, пока не выяснишь: повтор откроет окна заново";
            return outcome;
        }
    }
}
