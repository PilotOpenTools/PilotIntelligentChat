// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.Text.RegularExpressions;

namespace PilotIntelligentChat.Update
{
    /// <summary>Всё, что известно к моменту решения. Решение - чистая функция: сеть, сервер и диск читает вызывающий.</summary>
    internal sealed class PlanInput
    {
        public Version Running { get; set; }
        public InstallInfo Install { get; set; }
        public ReleaseCheck Release { get; set; }
        public Version Skipped { get; set; }

        /// <summary>Только для <see cref="InstallKind.Server"/>.</summary>
        public ServerLookup Server { get; set; }

        /// <summary>Только для <see cref="InstallKind.Standalone"/>: версия файла в папке сейчас и причина, если писать в папку нельзя.</summary>
        public Version DiskVersion { get; set; }

        public string FolderProblem { get; set; }
    }

    internal static class UpdatePlanner
    {
        /// <summary>Метка, по которой видно, что версию выложили из релизов PilotOpenTools (админка и это обновление пишут её в причину).</summary>
        public const string ReasonMarker = "PilotOpenTools";

        private static readonly Regex CommitInReason = new Regex(@"@\s*[0-9a-fA-F]{7,40}\b", RegexOptions.CultureInvariant);

        /// <summary>
        /// Версию выложил конвейер CI (причина вида «1.4.0.0 · release/1.4.0 @ 1a2b3c4d»), а не релиз PilotOpenTools:
        /// возможно, это собственная сборка (форк) - заменять её файлом из релиза нельзя.
        /// </summary>
        public static bool IsDeployedByCi(string reason) =>
            !string.IsNullOrEmpty(reason) && CommitInReason.IsMatch(reason) &&
            reason.IndexOf(ReasonMarker, StringComparison.OrdinalIgnoreCase) < 0;

        /// <summary>Причина нового снимка в формате админки: «2.9.0 · PilotOpenTools PilotOpenTools/PilotIntelligentChat 2.9.0.0 · из PilotIntelligentChat, Иванов И.».</summary>
        public static string BuildReason(Version version, string tag, string repo, string person)
        {
            var text = $"{ModuleVersion.Display(version)} · {ReasonMarker} {repo} {tag} · из PilotIntelligentChat";
            return string.IsNullOrWhiteSpace(person) ? text : $"{text}, {person.Trim()}";
        }

        public static UpdateStatus Plan(PlanInput input)
        {
            var running = input.Running;
            var install = input.Install;
            UpdateStatus Result(UpdateState state, string message, ServerModule module = null)
            {
                var status = UpdateStatus.Of(state, message, running, install);
                status.Latest = input.Release?.Release;
                status.Module = module;
                status.CheckedUtc = input.Release != null && input.Release.FetchedUtc != default(DateTime) ? input.Release.FetchedUtc : (DateTime?)null;
                return status;
            }

            switch (install.Kind)
            {
                case InstallKind.DebugBuild:
                    return Result(UpdateState.Managed, "Отладочная сборка не обновляется: её копирует в папку Pilot сборка проекта.");
                case InstallKind.Unknown:
                    return Result(UpdateState.Managed, "Не удалось понять, откуда клиент загрузил модуль, поэтому обновление недоступно: " +
                        (install.Directory ?? "путь не определён") + ".");
            }

            var release = input.Release?.Release;
            if (release == null)
            {
                var why = input.Release?.Error ?? "нет данных";
                return Result(UpdateState.CheckFailed, "Не удалось узнать последнюю версию на GitHub: " + why + ".");
            }

            var runningText = ModuleVersion.Display(running);
            var latestText = ModuleVersion.Display(release.Version);
            if (ModuleVersion.Compare(release.Version, running) <= 0)
            {
                var message = ModuleVersion.Compare(release.Version, running) == 0
                    ? $"Установлена последняя версия {runningText}."
                    : $"Установлена версия {runningText}, она новее последнего релиза на GitHub ({latestText}).";
                return Result(UpdateState.UpToDate, message);
            }

            if (install.Kind == InstallKind.Link)
                return Result(UpdateState.Managed, $"Вышла версия {latestText}, установлена {runningText}. Папка модуля - ссылка (так ставит PilotLauncher, одна копия на все версии Pilot): " +
                    "обновите модуль в лаунчере. Из PilotIntelligentChat ссылку не заменяем.");

            UpdateStatus plan = install.Kind == InstallKind.Server ? PlanServer(input, Result, runningText, latestText, release)
                                                                    : PlanStandalone(input, Result, runningText, latestText, release);

            if (plan.State == UpdateState.Available && input.Skipped != null && ModuleVersion.Compare(input.Skipped, release.Version) == 0)
            {
                plan.State = UpdateState.Skipped;
                plan.Message = $"Версия {latestText} пропущена по вашему выбору. " + plan.Message;
            }

            return plan;
        }

        private static UpdateStatus PlanServer(PlanInput input, Func<UpdateState, string, ServerModule, UpdateStatus> result,
            string runningText, string latestText, ReleaseInfo release)
        {
            var lookup = input.Server;
            if (lookup != null && lookup.NoAccess)
                return result(UpdateState.NoRights, $"Вышла версия {latestText}, у вас {runningText}. Обновить модуль на сервере может администратор или пользователь с правом на изменение его объекта: {lookup.Problem}.", null);
            if (lookup == null || lookup.Module == null)
            {
                var problem = lookup?.Problem ?? "модуль на сервере не найден";
                return lookup != null && lookup.Unreachable
                    ? result(UpdateState.CheckFailed, "Не удалось прочитать модуль на сервере: " + problem + ".", null)
                    : result(UpdateState.Managed, $"Вышла версия {latestText}, но модуль на сервере не определён: {problem}.", null);
            }

            var module = lookup.Module;
            if (module.IsRemoved)
                return result(UpdateState.Managed, "Модуль отключён на сервере (объект в корзине Pilot): обновлять нечего.", module);

            // кто-то уже выложил версию не старше релиза: клиент Pilot работает со старым модулем до перезапуска,
            // поэтому запущенная версия - не то, что лежит на сервере
            if (module.DbVersion != null && ModuleVersion.Compare(module.DbVersion, release.Version) >= 0)
            {
                var dbText = ModuleVersion.Display(module.DbVersion);
                return result(UpdateState.RestartRequired,
                    $"На сервере уже версия {dbText}{When(module)}, у вас запущена {runningText}. Загружать ничего не нужно: перезапустите Pilot, и клиент скачает модуль.", module);
            }

            if (module.DbVersion == null && module.CurrentFileId != input.Install.FileId)
                return result(UpdateState.RestartRequired,
                    $"Файл модуля на сервере уже заменили{When(module)} (версию в описании модуля прочитать не удалось). Перезапустите Pilot и проверьте обновление снова.", module);

            if (IsDeployedByCi(module.LastReason))
                return result(UpdateState.Managed,
                    $"Вышла версия {latestText}, но текущую версию на сервере выложил конвейер CI ({Short(module.LastReason)}). " +
                    "Возможно, это собственная сборка, поэтому из GitHub её не заменяем: обновляйте тем же способом.", module);

            var versions = module.DbVersion != null
                ? $"На сервере {ModuleVersion.Display(module.DbVersion)}, у вас запущена {runningText}."
                : $"У вас запущена {runningText}.";
            if (module.IsFrozen)
                return result(UpdateState.NoRights, $"Вышла версия {latestText}, но объект модуля на сервере заморожен: обновить его сейчас нельзя.", module);
            if (!module.CanEdit)
                return result(UpdateState.NoRights, $"Вышла версия {latestText}, у вас {runningText}. Обновить модуль на сервере может администратор или пользователь с правом на изменение его объекта" +
                    (string.IsNullOrEmpty(module.CannotEditWhy) ? "." : $" ({module.CannotEditWhy})."), module);
            if (!release.CanInstall)
                return result(UpdateState.InfoOnly, NoChecksum(latestText, release), module);

            return result(UpdateState.Available,
                $"Вышла версия {latestText}. {versions} Новую версию можно загрузить на сервер: пользователи получат её при следующем запуске Pilot.", module);
        }

        private static UpdateStatus PlanStandalone(PlanInput input, Func<UpdateState, string, ServerModule, UpdateStatus> result,
            string runningText, string latestText, ReleaseInfo release)
        {
            if (input.DiskVersion != null && ModuleVersion.Compare(input.DiskVersion, release.Version) >= 0)
                return result(UpdateState.RestartRequired,
                    $"В папке модуля уже лежит версия {ModuleVersion.Display(input.DiskVersion)}, у вас запущена {runningText}. Перезапустите Pilot.", null);
            if (input.FolderProblem != null)
                return result(UpdateState.NoRights,
                    $"Вышла версия {latestText}, но в папку модуля нельзя записывать ({input.FolderProblem.Trim()}): {input.Install.Directory}.", null);
            if (!release.CanInstall)
                return result(UpdateState.InfoOnly, NoChecksum(latestText, release), null);
            return result(UpdateState.Available,
                $"Вышла версия {latestText}, установлена {runningText}. Файлы в папке модуля будут заменены, новая версия включится после перезапуска Pilot.", null);
        }

        private static string NoChecksum(string latestText, ReleaseInfo release) =>
            $"Вышла версия {latestText}, но установить её сейчас нельзя: GitHub не сообщил контрольную сумму файла " +
            "(обычно это лимит запросов к API). Повторите проверку позже или скачайте файл вручную: " + release.PageUrl;

        private static string When(ServerModule module) =>
            module.SnapshotCreatedUtc.HasValue ? $" (загружена {module.SnapshotCreatedUtc.Value.ToLocalTime():dd.MM.yyyy HH:mm})" : "";

        private static string Short(string reason) =>
            reason.Length <= 80 ? reason : reason.Substring(0, 80) + "…";
    }
}
