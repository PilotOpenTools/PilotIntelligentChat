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
        private const long MaxXpsBytes = 120L * 1024 * 1024;
        private const double MaxImageSide = 2400;
        private const int GeometryDocuments = 30;

        // ---- XPS документа ----

        private sealed class XpsFile
        {
            public IFile File;
            public byte[] Bytes;
        }

        private static readonly string[] XpsExtensions = { ".xps", ".oxps" };

        /// <summary>Файл по имени (точному или части) среди файлов с нужными расширениями; без имени первый.</summary>
        private static IFile PickByName(IList<IFile> files, string fileName, params string[] extensions)
        {
            var candidates = files.Where(f => extensions.Any(e => f.Name.EndsWith(e, StringComparison.OrdinalIgnoreCase))).ToList();
            return string.IsNullOrWhiteSpace(fileName)
                ? candidates.FirstOrDefault()
                : candidates.FirstOrDefault(f => string.Equals(f.Name, fileName, StringComparison.OrdinalIgnoreCase)) ?? candidates.FirstOrDefault(f => f.Name.IndexOf(fileName, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private async Task<byte[]> DownloadFileAsync(IFile file, CancellationToken cancellation)
        {
            if (file.Size > MaxXpsBytes)
                throw new PilotToolException("Файл «" + file.Name + "» больше " + MaxXpsBytes / 1048576 + " МБ: страница не строится.");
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

        private async Task<XpsFile> LoadXpsAsync(IDataObject document, string fileName, CancellationToken cancellation)
        {
            RequireFiles();
            var files = await OnUi(() => document.Files.ToList()).ConfigureAwait(false);
            var picked = PickByName(files, fileName, XpsExtensions);
            if (picked == null)
                throw new PilotToolException("У документа нет XPS-файла" + (files.Count > 0 ? " (есть: " + string.Join(", ", files.Take(10).Select(f => f.Name)) + ")" : "") +
                                             ". Замечания рисуются только на XPS, а страницу PDF можно посмотреть через get_page_image.");
            return new XpsFile { File = picked, Bytes = await DownloadFileAsync(picked, cancellation).ConfigureAwait(false) };
        }

        private static List<XpsPageSize> PageSizes(XpsFile xps, string documentName)
        {
            try
            {
                return XpsGeometry.Pages(xps.Bytes);
            }
            catch (InvalidDataException ex)
            {
                throw new PilotToolException("«" + documentName + "» (" + xps.File.Name + "): " + ex.Message);
            }
        }

        // ---- картинка страницы ----

        public async Task<PageImage> GetPageImageAsync(Guid documentId, int page, double scale, string fileName, CancellationToken cancellation)
        {
            var document = await LoadOneAsync(documentId).ConfigureAwait(false);
            var name = await OnUi(() => document.DisplayName).ConfigureAwait(false);

            // XPS предпочтительнее: на нём можно рисовать замечания. PDF берётся, если XPS нет или файл назван явно.
            RequireFiles();
            var files = await OnUi(() => document.Files.ToList()).ConfigureAwait(false);
            var pdf = PickByName(files, fileName, ".pdf");
            if (pdf != null && (PickByName(files, fileName, XpsExtensions) == null))
                return await GetPdfPageImageAsync(pdf, name, page, scale, cancellation).ConfigureAwait(false);

            var xps = await LoadXpsAsync(document, fileName, cancellation).ConfigureAwait(false);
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
                        heights[id] = PageSizes(await LoadXpsAsync(document, null, cancellation).ConfigureAwait(false), id.ToString());
                    }
                    catch (PilotToolException)
                    {
                        // у документа нет XPS: границ не будет, остальное читается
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
                        remark.Creator?.DisplayName, remark.Created.ToString("s"), format,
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
        }

        private sealed class RemarkPlan
        {
            public readonly List<RemarkEntry> Items = new List<RemarkEntry>();
            public int FolderTypeId;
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
                XpsFile xps;
                List<XpsPage> pages;
                List<XpsPageSize> sizes;
                try
                {
                    xps = await LoadXpsAsync(document, null, cancellation).ConfigureAwait(false);
                    sizes = PageSizes(xps, name);
                    pages = XpsPackage.Pages(xps.Bytes);
                }
                catch (Exception ex) when (ex is PilotToolException || ex is InvalidDataException)
                {
                    problems.Add(Quote(Short(name, 40)) + ": " + ex.Message);
                    continue;
                }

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

                List<XpsTextBlock> blocks = null;
                var firstOfDocument = true;
                foreach (var item in group)
                {
                    var label = Quote(Short(name, 30));
                    try
                    {
                        var typeName = string.IsNullOrWhiteSpace(item.TypeName) ? DefaultRemarkType : item.TypeName.Trim();
                        var type = await OnUi(() => _repository.GetType(typeName)).ConfigureAwait(false);
                        if (type == null || string.IsNullOrEmpty(type.Name))
                            throw new PilotToolException("Тип замечания «" + typeName + "» не найден в базе. Типы замечаний ищи через list_types.");

                        var markups = new List<AsconMarkup>();
                        var parts = new List<string>();
                        if (!string.IsNullOrWhiteSpace(item.Find))
                        {
                            blocks = blocks ?? XpsText.Blocks(pages);
                            var hits = XpsText.Find(blocks, item.Find).Where(b => item.Page <= 0 || b.Page == item.Page).ToList();
                            if (hits.Count == 0)
                                throw new PilotToolException("текст «" + Short(item.Find, 40) + "» не найден" + (item.Page > 0 ? " на странице " + item.Page : "") + ": ищи точно как написано в документе (doc_text)");
                            if (item.Occurrence >= hits.Count)
                                throw new PilotToolException("вхождения №" + item.Occurrence + " нет: найдено " + hits.Count);
                            var hit = hits[item.Occurrence];
                            markups.Add(MarkupBuilder.TextDecoration(markups.Count + 1, hit.Page, hit.X, hit.Y, hit.Width, hit.FontSize * 1.2, item.Style, item.Color, sizes[hit.Page - 1].Height));
                            parts.Add(item.Style + " «" + Short(item.Find, 30) + "» стр. " + hit.Page);
                        }
                        foreach (var shape in item.Shapes)
                        {
                            if (shape.Page < 1 || shape.Page > sizes.Count)
                                throw new PilotToolException("страницы " + shape.Page + " нет: в документе " + sizes.Count);
                            markups.Add(MarkupBuilder.Build(markups.Count + 1, shape, request.Scale, sizes[shape.Page - 1].Height));
                            parts.Add(shape.Shape + " стр. " + shape.Page);
                        }

                        var ticks = versionUtc.Ticks;
                        plan.Items.Add(new RemarkEntry
                        {
                            RemarkId = Guid.NewGuid(),
                            DocumentId = document.Id,
                            FolderId = folderId,
                            NewFolder = isNewFolder && firstOfDocument,
                            FolderVersion = snapshot.Value,
                            TypeId = type.Id,
                            Markups = MarkupCodec.Pack(ticks, markups),
                            Ticks = ticks,
                            Comment = item.Comment,
                            Label = label + ": " + string.Join(", ", parts) + (string.IsNullOrWhiteSpace(item.Comment) ? "" : " — " + Short(item.Comment, 50)),
                        });
                        firstOfDocument = false;
                    }
                    catch (Exception ex) when (ex is PilotToolException || ex is ArgumentException)
                    {
                        problems.Add(label + ": " + ex.Message);
                    }
                }
            }
            RaiseProblems(problems, request.Items.Count);

            var lines = new List<string> { "Замечаний: " + plan.Items.Count + " в документах: " + plan.Items.Select(i => i.DocumentId).Distinct().Count() };
            lines.AddRange(plan.Items.Take(6).Select(i => i.Label));
            if (plan.Items.Count > 6)
                lines.Add("…и ещё " + (plan.Items.Count - 6));
            return new WritePlan { Title = Loc.F("Нарисовать замечания: {0}", plan.Items.Count), Lines = lines.ToArray(), State = plan };
        }

        private async Task<WriteOutcome> ApplyAddRemarksAsync(RemarkPlan plan)
        {
            var timer = Stopwatch.StartNew();
            var results = new Dictionary<Guid, ChunkResult>();
            var stopped = false;
            foreach (var chunk in Chunks(plan.Items, 20))
            {
                if (stopped)
                {
                    foreach (var item in chunk)
                        results[item.RemarkId] = new ChunkResult { Result = "skipped", Message = "не выполнено: остановлено после отклонения сервером" };
                    continue;
                }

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

                var settled = await WaitSettledAsync(chunk.Select(i => i.RemarkId).ToArray(), o => o.Attributes.ContainsKey("markups")).ConfigureAwait(false);
                foreach (var pair in settled)
                    results[pair.Key] = pair.Value;
                stopped = settled.Values.Any(r => r.Result == "rejected");
            }
            return BulkOutcome(ReportItems(plan.Items, i => i.RemarkId, i => i.Label), results, timer);
        }
    }
}
