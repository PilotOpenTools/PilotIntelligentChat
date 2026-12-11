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

namespace PilotIntelligentChat.Plugin.Pilot
{
    /// <summary>
    /// Сохранение отчётов (.repx). Новый отчёт: объект типа Report в папке отчётов с атрибутом имени и файлом. Обновление: новая версия файла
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
            public long PreviousSize;
            public HashSet<Guid> PreviousFiles = new HashSet<Guid>();
            public string Label;
        }

        public async Task<WritePlan> PlanSaveReportAsync(SaveReportRequest request, CancellationToken cancellation)
        {
            RequireModifier();
            if (request.Content == null || request.Content.Length == 0)
                throw new PilotToolException("Пустой отчёт.");

            var plan = new ReportPlan { Request = request, Update = request.ObjectId != null, Label = request.Name };
            var lines = new List<string>();
            if (plan.Update)
            {
                plan.ObjectId = request.ObjectId.Value;
                var obj = await LoadOneAsync(plan.ObjectId).ConfigureAwait(false);
                var repx = await OnUi(() => obj.Files.Where(f => f.Name.EndsWith(".repx", StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.Modified).ToList()).ConfigureAwait(false);
                if (repx.Count == 0)
                    throw new PilotToolException("У объекта " + plan.ObjectId + " нет файла .repx: это не отчёт. Новый отчёт сохраняй без id.");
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
                    var found = await FindReportFoldersAsync(cancellation).ConfigureAwait(false);
                    if (found.Count == 0)
                        throw new PilotToolException("Папка отчётов (тип " + ReportFolderTypeName + ") не найдена ни поиском, ни среди объектов корня. Укажи parentId.");
                    plan.ParentId = found[0].Id;
                    lines.Add("Папка отчётов: " + found[0].Name + (found.Count > 1 ? " (из " + found.Count + " найденных; другую укажи parentId)" : ""));
                }
                lines.Insert(0, "Новый отчёт: " + request.Name + " (файл " + plan.FileName + ")");
            }

            lines.Add("Размер файла: " + request.Content.Length.ToString("N0", CultureInfo.GetCultureInfo("ru-RU")) + " байт");
            lines.AddRange(request.Summary ?? new string[0]);
            return new WritePlan { Title = plan.Update ? "Сохранить отчёт новой версией" : "Создать отчёт", Lines = lines.ToArray(), State = plan };
        }

        /// <summary>
        /// Папки отчётов: сначала поиск по типу, затем прямые потомки корня базы. Поиск служебные папки не видит
        /// (на демо-базе папка отчётов лежит под корнем и поиском не находится). Ближайшие к корню первыми.
        /// </summary>
        private async Task<List<FoundFolder>> FindReportFoldersAsync(CancellationToken cancellation)
        {
            var result = new List<FoundFolder>();
            var folders = await SearchTableAsync(new ObjectQuery { TypeName = ReportFolderTypeName, Max = 50 },
                new Projection { Fields = new[] { "id", "name", "path" } }, cancellation).ConfigureAwait(false);
            var idColumn = Array.IndexOf(folders.Columns, "id");
            var nameColumn = Array.IndexOf(folders.Columns, "name");
            var pathColumn = Array.IndexOf(folders.Columns, "path");
            foreach (var row in folders.Rows.OrderBy(r => pathColumn >= 0 ? Convert.ToString(r[pathColumn], CultureInfo.InvariantCulture).Length : 0))
                result.Add(new FoundFolder { Id = Guid.Parse(Convert.ToString(row[idColumn], CultureInfo.InvariantCulture)), Name = Convert.ToString(row[nameColumn], CultureInfo.InvariantCulture) });
            if (result.Count > 0)
                return result;

            var root = await LoadOneAsync(SystemObjectIds.RootObjectId).ConfigureAwait(false);
            var children = await LoadAsync(await OnUi(() => root.Children.Take(500).ToArray()).ConfigureAwait(false)).ConfigureAwait(false);
            return await OnUi(() => children.Values
                .Where(c => c.State != DataState.NonExistent && c.Type?.Name == ReportFolderTypeName)
                .OrderBy(c => c.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .Select(c => new FoundFolder { Id = c.Id, Name = c.DisplayName }).ToList()).ConfigureAwait(false);
        }

        private sealed class FoundFolder
        {
            public Guid Id;
            public string Name;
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
                            }
                            else
                            {
                                var type = FindType(plan.TypeName);
                                var builder = m.CreateById(plan.ObjectId, plan.ParentId, type);
                                builder.SetAttribute(ReportNameAttribute, plan.Request.Name);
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
                    o.Files.Any(f => f.Name.EndsWith(".repx", StringComparison.OrdinalIgnoreCase) && !plan.PreviousFiles.Contains(f.Id) && f.Size > 0)).ConfigureAwait(false);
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
