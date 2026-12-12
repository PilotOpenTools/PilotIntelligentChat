using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using NetIntelligentChat.Wpf;
using NetIntelligentChat.Wpf.Hosting;
using NetIntelligentChat.Wpf.Modules;
using PilotIntelligentChat.Plugin.Hosting;

namespace PilotIntelligentChat.UiPreview
{
    /// <summary>
    /// Рисует окно чата с профилем Pilot (тексты, подсказки, подписи настроек) без клиента Pilot. Общий вид окна проверяет стенд
    /// подмодуля (external\NetIntelligentChat\tests\NetIntelligentChat.UiPreview); здесь только то, что задаёт Pilot.
    /// Запускается на Windows в CI: сбой при разборе стилей или построении окна даёт ненулевой код возврата.
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            var output = args.Length > 0 ? args[0] : "ui-preview";
            Directory.CreateDirectory(output);
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var work = Path.Combine(Path.GetTempPath(), "pic-preview-" + Guid.NewGuid().ToString("N"));
            var failures = 0;

            foreach (var theme in new[] { ThemeModes.Light, ThemeModes.Dark })
            {
                failures += Run(theme + "-pilot-welcome", () => Welcome(work, theme, output));
                failures += Run(theme + "-pilot-settings-access", () => Settings(work, theme, output, "access"));
            }
            // Английский интерфейс с профилем Pilot: тексты окна приходят из PilotEnglish.
            failures += Run("en-light-pilot-welcome", () => Welcome(work, ThemeModes.Light, output, "en"));
            failures += Run("en-dark-pilot-settings-general", () => Settings(work, ThemeModes.Dark, output, "general", "en"));
            failures += Run("en-light-pilot-settings-access", () => Settings(work, ThemeModes.Light, output, "access", "en"));

            app.Shutdown();
            Console.WriteLine(failures == 0 ? "UI-PREVIEW OK" : "UI-PREVIEW FAILED: " + failures);
            return failures == 0 ? 0 : 1;
        }

        private static int Run(string name, Action scenario)
        {
            try
            {
                scenario();
                Console.WriteLine("ok " + name);
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL " + name + ": " + ex);
                return 1;
            }
        }

        private static ChatHost CreateHost(string work, string theme, string language = "ru")
        {
            var root = Path.Combine(work, Guid.NewGuid().ToString("N"));
            var profile = PilotProfile.Create();
            var paths = ChatPaths.ForLocalAppData(root, profile.ProductId);
            paths.EnsureCreated();
            var settings = new ChatSettings { Theme = theme, Language = language, AllowUnattendedWrites = true };
            settings.Providers.Clear();
            settings.Providers.Add(new BuiltInAgentSettings
            {
                Id = "go", Name = "OpenCode Go", BaseUrl = "https://opencode.ai/zen/go/v1", LastModel = "glm-4.6",
                Models = new List<string> { "glm-4.6", "kimi-k2", "qwen3-coder" },
            });
            settings.ActiveProviderId = "go";
            settings.ModelId = "glm-4.6";
            settings.Web.Enabled = true;
            settings.Files.Enabled = true;
            settings.Files.Folders.Add(new FolderGrant { Path = @"C:\Work\Docs", Write = false });
            var protector = new PlainSecretProtector();
            new ChatSettingsStore(paths.SettingsFile, protector).Save(settings);

            return new ChatHostBuilder(profile, Dispatcher.CurrentDispatcher)
                .Context(new ChatContext("pilot-ice_ru", "localhost"))
                .Surface(new PreviewSurface())
                .Tools(services => new ToolSet(services.Mode, services.Confirmations, services.Log))
                .StandardModules()
                .Module(new ExternalEnginesModule())
                .DataRoot(root)
                .Protector(protector)
                .Build();
        }

        private static void Welcome(string work, string theme, string output, string language = "ru")
        {
            var host = CreateHost(work, theme, language);
            var view = new ChatView(host);
            Capture(view, 1280, 820, Path.Combine(output, (language == "en" ? "en-" : "") + theme + "-pilot-welcome.png"));
            if (language == "en")
                AssertNoRussian("welcome", view);
        }

        /// <summary>В английском интерфейсе не должно остаться русского текста (название вкладки и название языка пишутся как есть).</summary>
        private static void AssertNoRussian(string name, DependencyObject root)
        {
            var found = NetIntelligentChat.UiPreview.Untranslated.Find(root, new HashSet<string> { "Чат с ИИ", "Русский" });
            if (found.Count > 0)
                throw new InvalidOperationException("Русский текст в английском интерфейсе Pilot (" + name + "):\n" + string.Join("\n", found));
        }

        private static void Settings(string work, string theme, string output, string tab, string language = "ru")
        {
            var host = CreateHost(work, theme, language);
            var window = new SettingsWindow(host) { Width = 780, Height = 760, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0 };
            window.ShowTab(tab);
            window.Show();
            Pump();
            Capture((FrameworkElement)window.Content, window.ActualWidth, window.ActualHeight, Path.Combine(output, (language == "en" ? "en-" : "") + theme + "-pilot-settings-" + tab + ".png"), window);
            if (language == "en")
                AssertNoRussian("settings " + tab, (FrameworkElement)window.Content);
            window.Close();
        }

        private static void Pump()
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            for (var i = 0; i < 4; i++)
            {
                dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            }
        }

        private static void Capture(FrameworkElement content, double width, double height, string file, Window existingWindow = null)
        {
            var window = existingWindow;
            if (window == null)
            {
                window = new Window
                {
                    Width = width, Height = height, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, Content = content,
                };
                window.Show();
            }
            Pump();
            content.UpdateLayout();
            Pump();

            var w = (int)Math.Ceiling(content.ActualWidth);
            var h = (int)Math.Ceiling(content.ActualHeight);
            if (w == 0 || h == 0)
                throw new InvalidOperationException("Пустой размер окна: " + file);
            var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            if (existingWindow != null && existingWindow.Background != null)
            {
                var backdrop = new DrawingVisual();
                using (var context = backdrop.RenderOpen())
                    context.DrawRectangle(existingWindow.Background, null, new Rect(0, 0, w, h));
                bitmap.Render(backdrop);
            }
            bitmap.Render(content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(file))
                encoder.Save(stream);

            // Тот же снимок в журнал шага: артефакты из облака недоступны, а журнал читается программно.
            var bytes = File.ReadAllBytes(file);
            var text = Convert.ToBase64String(bytes);
            Console.WriteLine("##PNG-BEGIN " + Path.GetFileName(file) + " " + bytes.Length);
            for (var i = 0; i < text.Length; i += 3000)
                Console.WriteLine("##PNG " + text.Substring(i, Math.Min(3000, text.Length - i)));
            Console.WriteLine("##PNG-END");

            if (existingWindow == null)
            {
                window.Content = null;
                window.Close();
            }
        }
    }

    /// <summary>Место показа для снимков: окно создаёт сам сценарий, хозяину открывать нечего.</summary>
    internal sealed class PreviewSurface : IChatSurface
    {
        public bool IsOpen(string title) => false;
        public void Activate(string title) { }
        public void Open(string title, FrameworkElement view) { }
    }
}
