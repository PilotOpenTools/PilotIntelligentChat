// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.Threading;
using System.Threading.Tasks;

namespace PilotIntelligentChat.Update
{
    internal enum UpdateState
    {
        NotChecked,
        Checking,

        /// <summary>Выключено настройкой или политикой (переменная окружения).</summary>
        Disabled,

        UpToDate,

        /// <summary>Не удалось узнать версию на GitHub или прочитать модуль на сервере.</summary>
        CheckFailed,

        /// <summary>Есть версия новее, и этот пользователь может её поставить.</summary>
        Available,

        /// <summary>Новая версия есть, но пользователь отложил именно её («Пропустить версию»). Поставить можно вручную.</summary>
        Skipped,

        /// <summary>Новая версия есть, но у пользователя нет права записи (в модуль на сервере или в папку).</summary>
        NoRights,

        /// <summary>Новая версия есть, но её нельзя поставить без контрольной суммы (лимит API GitHub): повторить позже.</summary>
        InfoOnly,

        /// <summary>Обновлять отсюда не нужно или нельзя: ссылка PilotLauncher, отладочная сборка, модуль выкладывается через CI.</summary>
        Managed,

        /// <summary>Новая версия уже лежит на сервере или в папке (выложил кто-то или мы): остался перезапуск Pilot.</summary>
        RestartRequired,

        Installing,
        InstallFailed,
    }

    /// <summary>Результат проверки: что установлено, что вышло, что с этим можно сделать и почему.</summary>
    internal sealed class UpdateStatus
    {
        public UpdateState State { get; set; }
        public string Message { get; set; }
        public Version Running { get; set; }
        public ReleaseInfo Latest { get; set; }
        public InstallKind Kind { get; set; }
        public ServerModule Module { get; set; }
        public DateTime? CheckedUtc { get; set; }

        /// <summary>Сейчас можно нажать «Обновить».</summary>
        public bool CanInstall => State == UpdateState.Available || State == UpdateState.Skipped;

        public static UpdateStatus Of(UpdateState state, string message, Version running, InstallInfo install) =>
            new UpdateStatus { State = state, Message = message, Running = running, Kind = install?.Kind ?? InstallKind.Unknown };
    }

    /// <summary>Объект модуля на сервере Pilot (тип Extension в папке расширений) таким, каким его видит этот клиент.</summary>
    internal sealed class ServerModule
    {
        public Guid ObjectId { get; set; }
        public string Name { get; set; }

        /// <summary>Атрибут «Дополнительно»: «Версия 2.8.1 - Размер 3,3 МБ».</summary>
        public string Additional { get; set; }

        /// <summary>Полное имя атрибута «Дополнительно» в этой базе («Extension_additional {GUID}»); null - не нашли, пишем под известным именем.</summary>
        public string AdditionalAttribute { get; set; }

        /// <summary>Версия из <see cref="Additional"/>; null - в строке версии нет.</summary>
        public Version DbVersion { get; set; }

        /// <summary>Id файла в актуальном снимке: так называется папка модуля в Plugins у клиентов, скачавших эту версию.</summary>
        public Guid CurrentFileId { get; set; }

        public string CurrentFileName { get; set; }
        public DateTime? SnapshotCreatedUtc { get; set; }

        /// <summary>Причина актуального снимка: по ней видно, кто и откуда выложил версию.</summary>
        public string LastReason { get; set; }

        public bool IsRemoved { get; set; }
        public bool IsFrozen { get; set; }

        /// <summary>Пользователь вправе менять объект: администратор базы или есть право на изменение.</summary>
        public bool CanEdit { get; set; }

        public string CannotEditWhy { get; set; }
    }

    internal sealed class ServerLookup
    {
        public ServerModule Module { get; set; }

        /// <summary>Почему модуль не определён: не найден, найдено несколько, не удалось прочитать.</summary>
        public string Problem { get; set; }

        /// <summary>Сервер не ответил (а не «модуля нет»): это ошибка проверки, а не вывод о модуле.</summary>
        public bool Unreachable { get; set; }

        /// <summary>У пользователя нет доступа к папке расширений, поэтому и обновить модуль он не может.</summary>
        public bool NoAccess { get; set; }
    }

    /// <summary>Модули на сервере Pilot (реализация поверх SDK клиента).</summary>
    internal interface IServerModules
    {
        /// <summary>
        /// Объект запущенного модуля: сначала по Id файла (<paramref name="runningFileId"/> есть в одном из снимков
        /// объекта), иначе по имени. Читает объект заново, а не из кэша интерфейса.
        /// </summary>
        Task<ServerLookup> FindAsync(Guid runningFileId, CancellationToken ct);

        /// <summary>Новый снимок файлов объекта с этим zip и новым «Дополнительно». Возвращает объект, каким его подтвердил сервер.</summary>
        Task<ServerModule> UploadAsync(ServerModule current, PackageInfo package, string reason, CancellationToken ct);

        string CurrentPersonName { get; }
    }

    /// <summary>Настройки пользователя и то, что нужно помнить между запусками.</summary>
    internal interface IUpdateStore
    {
        bool AutoCheck { get; set; }
        Version SkippedVersion { get; set; }
        Version NotifiedVersion { get; set; }

        /// <summary>Автоматическую проверку не раньше этого времени: после неудачи (нет сети) не стучимся при каждом запуске.</summary>
        DateTime? NextAutoCheckUtc { get; set; }

        int Failures { get; set; }
    }

    internal interface IUpdateLog
    {
        void Info(string message);
        void Warn(string message, Exception exception = null);
    }
}
