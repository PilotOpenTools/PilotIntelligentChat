using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Ascon.Pilot.SDK;
using NetIntelligentChat.Core.Host;

namespace PilotIntelligentChat.Update
{
    internal sealed class PilotUpdates
    {
        private static readonly Lazy<HttpClient> Client = new Lazy<HttpClient>(() =>
        {
            var http = new HttpClient(new RedirectGuardHandler(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }))
                { Timeout = TimeSpan.FromMinutes(5), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("PilotIntelligentChat-Updater");
            return http;
        });

        private readonly Lazy<UpdateService> _service;

        public PilotUpdates(IObjectsRepository repository, IObjectModifier modifier, IPilotServiceProvider services)
        {
            _service = new Lazy<UpdateService>(() =>
            {
                var assembly = typeof(PilotUpdates).Assembly;
                var debug = assembly.GetCustomAttribute<DebuggableAttribute>()?.IsJITOptimizerDisabled == true;
                var install = InstallLocator.Classify(FileUtil.WithDiskCase(assembly.Location), debug,
                    path => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0);
                var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PilotIntelligentChat", "Updates");
                var log = new FileUpdateLog(Path.Combine(data, "update.log"));
                var env = new UpdateEnvironment
                {
                    Running = ModuleVersion.Normalize(assembly.GetName().Version),
                    Install = install,
                    WorkRoot = Path.Combine(data, "staging")
                };
                if (install.Kind == InstallKind.Standalone && StandaloneInstaller.InstalledVersion(install.Directory) == env.Running)
                    StandaloneInstaller.CleanUp(install.Directory);
                var http = Client.Value;
                var releases = new GitHubReleaseClient(http, Path.Combine(data, "latest.xml"), UpdateEnvironment.Repo, UpdateEnvironment.AssetName);
                var server = install.Kind == InstallKind.Server && modifier != null
                    ? new PilotServerModules(repository, modifier, Connection(services), log) : null;
                var folder = install.Kind == InstallKind.Standalone ? new StandaloneInstaller(install.Directory, env.WorkRoot) : null;
                return new UpdateService(env, releases, new PackageDownloader(http), server, folder,
                    new FileUpdateStore(Path.Combine(data, "state.xml"), log), log);
            });
        }

        private static Func<bool?> Connection(IPilotServiceProvider services)
        {
            var state = services?.GetServices<IConnectionStateProvider>().FirstOrDefault();
            return () => state?.IsOnline();
        }

        private static bool Disabled => string.Equals(Environment.GetEnvironmentVariable("PILOTINTELLIGENTCHAT_UPDATE"), "off", StringComparison.OrdinalIgnoreCase);

        public async Task<ChatUpdate> CheckAsync(bool manual, CancellationToken ct)
        {
            if (Disabled) return new ChatUpdate("Обновления отключены политикой PILOTINTELLIGENTCHAT_UPDATE.");
            var service = _service.Value;
            var status = await Task.Run(() => service.CheckAsync(manual, ct), ct);
            if (!status.CanInstall) return new ChatUpdate(status.Message);
            var target = status.Kind == InstallKind.Server
                ? $"Изменится модуль {status.Module.Name} ({status.Module.ObjectId}) на сервере для всех пользователей базы."
                : $"Файлы модуля будут заменены в папке {service.Install.Directory}.";
            return new ChatUpdate(status.Message, $"Установить PilotIntelligentChat {status.Latest.Tag} из GitHub? {target} Для применения перезапустите Pilot.",
                async token =>
                {
                    if (Disabled || !ReferenceEquals(status, service.Status))
                        throw new InvalidOperationException("Нужна новая проверка обновлений.");
                    var result = await Task.Run(() => service.InstallAsync(null, null, token), token);
                    return result.Message;
                });
        }
    }
}
