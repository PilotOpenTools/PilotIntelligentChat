using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Ascon.Pilot.SDK;
using PilotIntelligentChat.Core.Pilot;
using PilotIntelligentChat.Core.Reports;
using NetIntelligentChat.Core.Localization;

namespace PilotIntelligentChat.Plugin.Pilot
{
    /// <summary>
    /// Сохранение отчётов (.frx FastReport и .repx DevExpress). Новый отчёт: объект типа Report в папке отчётов с атрибутом имени и файлом. Обновление: новая версия файла
    /// у существующего объекта (прежнюю версию клиент оставляет в истории файлов). Файл подаётся потоком из памяти, на диск ничего не пишется.
    /// </summary>
    internal sealed partial class PilotGateway
    {
        private const string ReportFolderTypeName = "Report_Folder_F2CC6F1D-70E1-4E9B-B32F-BEB3E991318F";
        private const string ReportNameAttribute = "Report_name_D745D627-E7CD-4E3A-B30E-F9EDC1A09D77";

        private sealed class ReportPlan
        {
            public SaveReportRequest Request;
            public bool Update;
            public Guid ObjectId;
            public Guid ParentId;
            public string TypeName;
            public string FileName;
            public string Extension = ".repx";
            public long PreviousSize;
            public HashSet<Guid> PreviousFiles = new HashSet<Guid>();
            public string Label;
            public string SourceTypes;
        }

        public async Task<WritePlan> PlanSaveReportAsync(SaveReportRequest request, CancellationToken cancellation)
        {
            RequireModifier();
            if (request.Content == null || request.Content.Length == 0)
                throw new PilotToolException("Пустой отчёт.");

            var plan = new ReportPlan { Request = request, Update = request.ObjectId != null, Label = request.Name, Extension = (ReportFormats.ByFileName(request.FileName) ?? ReportFormats.Repx).Extension };
            var lines = new List<string>();
            if (plan.Update)
            {
                plan.ObjectId = request.ObjectId.Value;
                var obj = await LoadOneAsync(plan.ObjectId).ConfigureAwait(false);
                var extension = (ReportFormats.ByFileName(request.FileName) ?? ReportFormats.Repx).Extension;
                var reportFiles = await OnUi(() => obj.Files.Where(f => ReportFormats.ByFileName(f.Name) != null).OrderByDescending(f => f.Modified).ToList()).ConfigureAwait(false);
                if (reportFiles.Count == 0)
                    throw new PilotToolException("У объекта " + plan.ObjectId + " нет файла отчёта (.frx или .repx): это не отчёт. Новый отчёт сохраняй без id.");
                // клиент выбирает построитель по расширению файла, поэтому формат существующего отчёта не меняется: иначе рядом лягут два файла
                var repx = reportFiles.Where(f => f.Name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)).ToList();
                if (repx.Count == 0)
                    throw new PilotToolException("У отчёта файл " + reportFiles[0].Name + ", а копия в формате " + extension + ": формат существующего отчёта не меняется (клиент строит по расширению файла). Сохрани копию новым отчётом (name без id) или правь копию самого отчёта.");
                var current = repx[0];
                if (request.ExpectedFileId != null && repx.All(f => f.Id != request.ExpectedFileId.Value))
                    throw new PilotToolException("Отчёт изменили после того, как копия была открыта (сейчас в нём другая версия файла). Открой его заново через open_report и повтори правки: иначе чужие изменения будут затёрты.");
                plan.FileName = current.Name;
                plan.PreviousSize = current.Size;
                foreach (var file in repx)
                    plan.PreviousFiles.Add(file.Id);
                plan.Label = await OnUi(() => obj.DisplayName).ConfigureAwait(false);
                plan.TypeName = await OnUi(() => obj.Type.Name).ConfigureAwait(false);
                lines.Add("Отчёт: " + plan.Label + " (обновить файл " + plan.FileName + ", было " + current.Size.ToString("N0", CultureInfo.GetCultureInfo("ru-RU")) + " байт)");
            }
            else
            {
                var type = await OnUi(() => FindType(PilotTools.ReportTypeName)).ConfigureAwait(false);
                plan.TypeName = type.Name;
                plan.ObjectId = request.NewObjectId;
                plan.FileName = request.FileName;
                if (request.ParentId != null)
                {
                    plan.ParentId = request.ParentId.Value;
                    var parent = await LoadOneAsync(plan.ParentId).ConfigureAwait(false);
                    lines.Add("Папка: " + await OnUi(() => parent.DisplayName).ConfigureAwait(false));
                }
                else
                {
                    plan.ParentId = SystemObjectIds.ReportRootObjectId;
                    var root = await LoadOneAsync(plan.ParentId).ConfigureAwait(false);
                    lines.Add("Папка: корень отчётов «" + await OnUi(() => root.DisplayName).ConfigureAwait(false) + "»");
                }
                lines.Insert(0, "Новый отчёт: " + request.Name + " (файл " + plan.FileName + ")");
            }

            if (request.SourceTypes != null)
            {
                plan.SourceTypes = await OnUi(() => string.Join("; ", request.SourceTypes.Select(name => FindType(name).Name).Distinct())).ConfigureAwait(false);
                // Карточка уже показывает типы, как их назвал агент; повторяем только если имена пришлось уточнить (заголовок → системное имя).
                if (plan.SourceTypes != string.Join("; ", request.SourceTypes))
                    lines.Add("Системные имена типов: " + plan.SourceTypes);
            }

            lines.Add("Размер файла: " + request.Content.Length.ToString("N0", CultureInfo.GetCultureInfo("ru-RU")) + " байт");
            lines.AddRange(request.Summary ?? new string[0]);
            return new WritePlan { Title = plan.Update ? Loc.T("Save the report as a new version") : Loc.T("Create a report"), Lines = lines.ToArray(), State = plan };
        }

        private async Task<WriteOutcome> ApplySaveReportAsync(ReportPlan plan)
        {
            var timer = Stopwatch.StartNew();
            var content = plan.Request.Content;
            using (var stream = new MemoryStream(content, false))
            {
                try
                {
                    await OnUi(() =>
                    {
                        Modify(m =>
                        {
                            var now = DateTime.Now;
                            if (plan.Update)
                            {
                                var builder = m.EditById(plan.ObjectId);
                                builder.CreateFileSnapshot("Обновлено ИИ-чатом");
                                builder.AddFile(plan.FileName, stream, now, now, now);
                                if (plan.SourceTypes != null)
                                    builder.SetAttribute(PilotTools.ReportSourceTypesAttribute, plan.SourceTypes);
                            }
                            else
                            {
                                var type = FindType(plan.TypeName);
                                var builder = m.CreateById(plan.ObjectId, plan.ParentId, type);
                                builder.SetAttribute(ReportNameAttribute, plan.Request.Name);
                                if (plan.SourceTypes != null)
                                    builder.SetAttribute(PilotTools.ReportSourceTypesAttribute, plan.SourceTypes);
                                builder.AddFile(plan.FileName, stream, now, now, now);
                            }
                        });
                        return 0;
                    }).ConfigureAwait(false);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    return new WriteOutcome { Status = WriteStatus.Rejected, ObjectId = plan.ObjectId, Message = "Отчёт не записан: " + ex.Message };
                }

                var size = content.LongLength;
                var settled = await WaitSettledAsync(new[] { plan.ObjectId }, o =>
                    o.Files.Any(f => f.Name.EndsWith(plan.Extension, StringComparison.OrdinalIgnoreCase) && !plan.PreviousFiles.Contains(f.Id) && f.Size > 0)).ConfigureAwait(false);
                var result = settled[plan.ObjectId];
                var status = result.Result == "ok" ? WriteStatus.Synchronized : result.Result == "rejected" ? WriteStatus.Rejected : WriteStatus.Unconfirmed;
                return new WriteOutcome
                {
                    Status = status,
                    ObjectId = plan.ObjectId,
                    SettleMs = timer.ElapsedMilliseconds,
                    Message = status == WriteStatus.Synchronized ? (plan.Update ? "Новая версия файла отчёта записана" : "Отчёт создан") + " (" + size + " байт)" : result.Message,
                };
            }
        }
    }
}
