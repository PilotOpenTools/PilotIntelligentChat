using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using Ascon.Pilot.SDK;
using PilotIntelligentChat.Core.Pilot;
using PilotIntelligentChat.Plugin.Hosting;

namespace PilotIntelligentChat.Plugin.Pilot
{
    /// <summary>Контекст клиента: выбранное и открытое, окна выбора, переходы, штатные окна, уведомления. Всё на UI-потоке клиента.</summary>
    internal sealed partial class PilotGateway
    {
        public Task<SelectionInfo> GetSelectionAsync(CancellationToken cancellation) => OnUi(() =>
        {
            var activeTab = Safe(() => _tabs?.GetActiveTabPageTitle());
            var tabs = Safe(() => _tabs?.GetTabPageTitles()?.ToArray());
            var url = Safe(() => _clientInfo?.ConnectionString);
            var client = new ClientBrief
            {
                Kind = Safe(() => _clientInfo?.GetClientType().ToString()),
                Theme = Safe(() => _dialogs?.Theme.ToString()),
                Database = url?.AbsolutePath.Trim('/'),
                Server = url?.Host,
                UtcOffset = PilotTime.Offset(TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow)),
                TimeZone = TimeZoneInfo.Local.Id,
            };
            return _selection.Snapshot(activeTab, tabs, client);
        });

        public Task<Guid[]> PickObjectsAsync(PickObjectsRequest request, CancellationToken cancellation) => OnUi(() =>
        {
            var dialogs = RequireDialogs();
            // Клиент без подписи подставляет «Вложить»: для выбора объектов это сбивает.
            var options = Options(dialogs.NewOptions(), request.Caption, string.IsNullOrWhiteSpace(request.OkButton) ? "Выбрать" : request.OkButton, request.Info, request.Multi);

            IEnumerable<IDataObject> picked;
            if (request.Types.Length > 0)
            {
                var typeIds = request.Types.Select(name => FindType(name).Id).Distinct().ToArray();
                picked = dialogs.ShowDocumentsSelectorByObjectTypeDialog(typeIds, options);
            }
            else
            {
                picked = dialogs.ShowDocumentsSelectorDialog(options);
            }

            var ids = (picked ?? Enumerable.Empty<IDataObject>()).Select(o => o.Id).ToArray();
            _log?.Invoke("pick-objects", new { picked = ids.Length, types = request.Types.Length });
            return ids;
        });

        public Task<PilotTable> PickOrgUnitsAsync(PickOrgUnitsRequest request, CancellationToken cancellation) => OnUi(() =>
        {
            var dialogs = RequireDialogs();
            var options = dialogs.NewPositionOptions().WithAllowMultiSelect(request.Multi).WithAllowChecking(request.Multi);
            if (!string.IsNullOrWhiteSpace(request.Caption))
                options = options.WithCaption(request.Caption);
            if (!string.IsNullOrWhiteSpace(request.OkButton))
                options = options.WithOkButtonCaption(request.OkButton);
            if (request.Kind == "position")
                options = options.WithAllowPositionChecking(true).WithAllowDepartmentChecking(false);
            else if (request.Kind == "unit")
                options = options.WithAllowDepartmentChecking(true).WithAllowPositionChecking(false);
            var parent = MainWindowHandle();
            if (parent != IntPtr.Zero)
                options = options.WithParentWindow(parent);

            var picked = (dialogs.ShowPositionSelectorDialogWithOptions(options) ?? Enumerable.Empty<IOrganisationUnit>()).Select(u => u.Id).ToArray();
            _log?.Invoke("pick-org-units", new { picked = picked.Length, kind = request.Kind });
            if (picked.Length == 0)
                return new PilotTable { Columns = new[] { "id" } };
            var wanted = new HashSet<int>(picked);
            return OrgUnitTable(u => wanted.Contains(u.Id), picked.Length);
        });

        public async Task<string> ShowInClientAsync(ShowInClientRequest request, CancellationToken cancellation)
        {
            if (request.ObjectId.HasValue)
            {
                var id = request.ObjectId.Value;
                var obj = await LoadOneAsync(id).ConfigureAwait(false);
                return await OnUi(() =>
                {
                    RequireTabs();
                    if (request.Version.HasValue)
                        _tabs.ShowElement(id, request.Version.Value);
                    else
                        _tabs.ShowElement(id, request.NewTab);
                    return "в обозревателе показан объект «" + obj.DisplayName + "»";
                }).ConfigureAwait(false);
            }

            return await OnUi(() =>
            {
                RequireTabs();
                if (!string.IsNullOrEmpty(request.Tab))
                {
                    var standard = StandardTab(request.Tab);
                    var openTitles = _tabs.GetTabPageTitles()?.ToArray() ?? new string[0];
                    var already = FindOpenStandardTab(request.Tab, openTitles);
                    if (already != null)
                    {
                        // OpenStandardTab при каждом вызове открывает новую вкладку: открытую просто делаем активной.
                        _tabs.ActivateTabPage(already);
                        return "вкладка " + request.Tab + " уже открыта, она активна";
                    }
                    _tabs.OpenStandardTab(standard);
                    var title = _tabs.GetActiveTabPageTitle();
                    if (!string.IsNullOrEmpty(title) && !openTitles.Contains(title))
                        _openedStandardTabs[request.Tab] = title;
                    return "открыта вкладка " + request.Tab;
                }

                var titles = _tabs.GetTabPageTitles()?.ToArray() ?? new string[0];
                var wanted = (request.ActivateTab ?? "").Trim();
                var exact = titles.Where(t => string.Equals(t, wanted, StringComparison.OrdinalIgnoreCase)).ToArray();
                var matches = exact.Length > 0 ? exact : titles.Where(t => t.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
                if (matches.Length == 0)
                    throw new PilotToolException("Вкладки «" + wanted + "» нет. Открыты: " + string.Join("; ", titles) + ".");
                if (matches.Length > 1)
                    throw new PilotToolException("Под «" + wanted + "» подходит несколько вкладок: " + string.Join("; ", matches) + ". Назови точнее.");
                _tabs.ActivateTabPage(matches[0]);
                return "активна вкладка «" + matches[0] + "»";
            }).ConfigureAwait(false);
        }

        public async Task<string> OpenDialogAsync(OpenDialogRequest request, CancellationToken cancellation)
        {
            // Объекты проверяем до окна: в SDK окно с несуществующим id падает внутри клиента.
            if (request.Kind == "edit")
                await LoadOneAsync(request.Ids[0]).ConfigureAwait(false);
            else if (request.Kind == "sharing")
            {
                var loaded = await LoadAsync(request.Ids).ConfigureAwait(false);
                var missing = request.Ids.Where(id => !loaded.TryGetValue(id, out var o) || o.State == DataState.NonExistent).ToArray();
                if (missing.Length > 0)
                    throw new PilotToolException("Нет объектов или нет доступа: " + string.Join(", ", missing.Take(5)) + (missing.Length > 5 ? " и ещё " + (missing.Length - 5) : "") + ".");
            }
            else if (request.Kind == "create")
                await LoadOneAsync(request.ParentId.Value).ConfigureAwait(false);

            return await OnUi(() =>
            {
                var dialogs = RequireDialogs();
                switch (request.Kind)
                {
                    case "edit":
                        dialogs.ShowEditObjectDialog(request.Ids[0], request.Preview);
                        return "открыта карточка объекта";
                    case "sharing":
                        dialogs.ShowSharingSettingsDialog(request.Ids, Options(dialogs.NewOptions(), null, null, null, true));
                        return "открыты права доступа (" + RuPlural.Count(request.Ids.Length, "объект", "объекта", "объектов") + ")";
                    case "create":
                    {
                        RequireModifier();
                        var type = FindType(request.TypeName);
                        dialogs.ShowObjectDialog(request.ParentId.Value, type.Id, _modifier, request.Preview);
                        return "открыта карточка нового объекта типа «" + type.Title + "»";
                    }
                    case "task":
                        dialogs.ShowEditTaskDialog(request.Ids[0], request.ReadOnly, Options(dialogs.NewOptions(), null, null, null, true));
                        return "открыта карточка задания";
                    default:
                        throw new PilotToolException("Неизвестное окно: " + request.Kind);
                }
            }).ConfigureAwait(false);
        }

        public Task NotifyAsync(string title, string message, string icon, CancellationToken cancellation) => OnUi(() =>
        {
            // ShowBalloon клиента на проверке Windows не показал (не зарегистрирован как отправитель уведомлений): рисуем своё окно.
            ToastWindow.Show(string.IsNullOrWhiteSpace(title) ? PilotProfile.Title : title, message, icon);
            return 0;
        });

        // ---- помощники ----

        private IPilotDialogService RequireDialogs() =>
            _dialogs ?? throw new PilotToolException("Окна клиента недоступны: клиент не передал службу диалогов.");

        private void RequireTabs()
        {
            if (_tabs == null)
                throw new PilotToolException("Вкладки клиента недоступны.");
        }

        private static IPilotDialogOptions Options(IPilotDialogOptions options, string caption, string okButton, string info, bool multi)
        {
            options = options.WithAllowMultiSelect(multi);
            if (!string.IsNullOrWhiteSpace(caption))
                options = options.WithCaption(caption);
            if (!string.IsNullOrWhiteSpace(okButton))
                options = options.WithOkButtonCaption(okButton);
            if (!string.IsNullOrWhiteSpace(info))
                options = options.WithInfoMessage(info);
            var parent = MainWindowHandle();
            return parent == IntPtr.Zero ? options : options.WithParentWindow(parent);
        }

        private static IntPtr MainWindowHandle()
        {
            var window = System.Windows.Application.Current?.MainWindow;
            return window == null ? IntPtr.Zero : new WindowInteropHelper(window).Handle;
        }

        /// <summary>Заголовки стандартных вкладок клиента по языкам: так находим уже открытую вкладку, которую открыл не чат.</summary>
        private static readonly Dictionary<string, string[]> StandardTabTitles = new Dictionary<string, string[]>
        {
            ["tasks"] = new[] { "Задания", "Tasks" },
            ["chats"] = new[] { "Чаты", "Chats" },
            ["reports"] = new[] { "Отчёты", "Reports" },
            ["docs"] = new[] { "Документы", "Documents" },
        };

        /// <summary>Заголовки вкладок, которые открыл сам чат (имя вкладки → заголовок): у других языков клиента заголовки другие.</summary>
        private readonly Dictionary<string, string> _openedStandardTabs = new Dictionary<string, string>();

        private string FindOpenStandardTab(string name, string[] titles)
        {
            bool Is(string title, string candidate) =>
                string.Equals(title, candidate, StringComparison.OrdinalIgnoreCase) || title.StartsWith(candidate + " (", StringComparison.OrdinalIgnoreCase);
            if (_openedStandardTabs.TryGetValue(name, out var remembered) && titles.Contains(remembered))
                return remembered;
            if (StandardTabTitles.TryGetValue(name, out var known))
                return titles.FirstOrDefault(t => known.Any(k => Is(t, k)));
            return null;
        }

        private static StandardTabType StandardTab(string name)
        {
            switch (name)
            {
                case "docs": return StandardTabType.Docs;
                case "reports": return StandardTabType.Reports;
                case "chats": return StandardTabType.Chats;
                case "tasks": return StandardTabType.Tasks;
                case "calendar": return StandardTabType.WorkingDaysCalendar;
                case "xps_merger": return StandardTabType.XpsMerger;
                default: throw new PilotToolException("Неизвестная вкладка: " + name);
            }
        }

        /// <summary>Сведения для справки модели собираем по возможности: сбой одной службы не должен ломать весь ответ.</summary>
        private static T Safe<T>(Func<T> read)
        {
            try
            {
                return read();
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is NullReferenceException || ex is TypeLoadException || ex is NotSupportedException)
            {
                return default(T);
            }
        }
    }
}
