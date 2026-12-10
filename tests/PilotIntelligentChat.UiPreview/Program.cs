using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;
using PilotIntelligentChat.Core.History;
using PilotIntelligentChat.Core.Pilot;
using PilotIntelligentChat.Core.Settings;
using PilotIntelligentChat.Plugin.Hosting;
using PilotIntelligentChat.Plugin.Ui;

namespace PilotIntelligentChat.UiPreview
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            var output = args.Length > 0 ? args[0] : "ui-preview";
            Directory.CreateDirectory(output);
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var failures = 0;
            var work = Path.Combine(Path.GetTempPath(), "pic-preview-" + Guid.NewGuid().ToString("N"));

            foreach (var theme in new[] { ThemeModes.Light, ThemeModes.Dark })
            {
                failures += Run(theme + "-welcome", () => Scenarios.Welcome(work, theme, output));
                failures += Run(theme + "-chat", () => Scenarios.Conversation(work, theme, output));
                failures += Run(theme + "-picker", () => Scenarios.Picker(work, theme, output));
                failures += Run(theme + "-settings-model", () => Scenarios.Settings(work, theme, output, "model"));
            }
            failures += Run("light-narrow", () => Scenarios.Narrow(work, ThemeModes.Light, output));
            failures += Run("dark-settings-access", () => Scenarios.Settings(work, ThemeModes.Dark, output, "access"));
            failures += Run("light-settings-general", () => Scenarios.Settings(work, ThemeModes.Light, output, "general"));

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
    }

    internal static class Scenarios
    {
        public static void Welcome(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true);
            var view = new ChatView(host);
            Capture(view, 1280, 820, Path.Combine(output, theme + "-welcome.png"));
        }

        public static void Narrow(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true);
            var view = new ChatView(host);
            FillConversation(view);
            Capture(view, 860, 760, Path.Combine(output, theme + "-narrow.png"));
        }

        public static void Conversation(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true);
            var view = new ChatView(host);
            FillConversation(view);
            Capture(view, 1280, 900, Path.Combine(output, theme + "-chat.png"));
        }

        public static void Picker(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true);
            var view = new ChatView(host);
            var panel = view.PreviewModelPicker();
            var holder = new Border { Padding = new Thickness(30), Width = 520 };
            holder.SetResourceReference(Border.BackgroundProperty, "Bg");
            ChatTheme.Attach(holder);
            holder.Child = panel;
            Capture(holder, 520, 600, Path.Combine(output, theme + "-picker.png"));
        }

        public static void Settings(string work, string theme, string output, string tab)
        {
            var host = CreateHost(work, theme, configured: true);
            var window = new SettingsWindow(host) { Width = 780, Height = 760, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0 };
            window.ShowTab(tab);
            window.Show();
            Pump();
            var content = (FrameworkElement)window.Content;
            Capture(content, window.ActualWidth, window.ActualHeight, Path.Combine(output, theme + "-settings-" + tab + ".png"), existingWindow: window);
            window.Close();
        }

        // ---- данные ----

        private static ChatHost CreateHost(string work, string theme, bool configured)
        {
            var folder = Path.Combine(work, Guid.NewGuid().ToString("N"));
            var paths = ChatPaths.ForLocalAppData(folder);
            paths.EnsureCreated();
            var settings = new ChatSettings { Theme = theme };
            settings.Providers.Clear();
            if (configured)
            {
                settings.Providers.Add(new BuiltInAgentSettings
                {
                    Id = "go", Name = "OpenCode Go", BaseUrl = "https://opencode.ai/zen/go/v1", LastModel = "glm-4.6",
                    Models = new List<string> { "glm-4.6", "kimi-k2", "qwen3-coder", "deepseek-v3.2" },
                });
                settings.Providers.Add(new BuiltInAgentSettings
                {
                    Id = "router", Name = "OpenRouter", BaseUrl = "https://openrouter.ai/api/v1",
                    Models = new List<string> { "anthropic/claude-sonnet-4.5", "openai/gpt-5", "google/gemini-2.5-pro" },
                });
                settings.Providers.Add(new BuiltInAgentSettings { Id = "local", Name = "Локальная модель", BaseUrl = "http://127.0.0.1:11434/v1" });
                settings.ActiveProviderId = "go";
                settings.ModelId = "glm-4.6";
                settings.Web.Enabled = true;
                settings.Files.Enabled = true;
                settings.Files.Folders.Add(new FolderGrant { Path = @"C:\Work\Docs", Write = false });
            }
            new ChatSettingsStore(paths.SettingsFile, new PlainSecretProtector()).Save(settings);

            var host = ChatHost.CreateForPreview(folder, "pilot-ice_ru", "localhost");
            host.UsePreviewHistory(new SampleHistory());
            return host;
        }

        private static void FillConversation(ChatView view)
        {
            view.OpenChat("sample-open");
            view.PreviewAdd(new ToolRow("get_attributes · Проект «Склад Б»", "in_progress"));
            view.PreviewAdd(MessageFactory.Notice("Режим «Только чтение»: инструменты записи недоступны агенту."));
            var request = new ConfirmationRequest
            {
                Title = "создать папку «Проекты 2025»",
                Lines = new[] { "Тип: Папка проектов", "Родитель: Корень базы", "Атрибут «Название»: Проекты 2025" },
            };
            _ = view.RequestConfirmationAsync(request, TimeSpan.FromMinutes(5), CancellationToken.None);
            view.PreviewBusy();
            view.PreviewSetInput("");
        }

        // ---- снимок ----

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
            Window window = existingWindow;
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
                // Содержимое окна прозрачно: фон задан самому окну, без него тёмная тема на снимке выглядела бы на белом.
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

    /// <summary>История из памяти для снимков: чаты с заданным временем изменения (настоящее хранилище ставит время сохранения).</summary>
    internal sealed class SampleHistory : IChatHistory
    {
        private readonly List<ChatSummary> _items;
        private readonly Dictionary<string, ChatRecord> _records = new Dictionary<string, ChatRecord>();

        public SampleHistory()
        {
            var now = DateTime.UtcNow;
            _items = new List<ChatSummary>
            {
                Summary("sample-open", "Найди все проекты 2024 года и ответственных", now.AddMinutes(-4), "glm-4.6"),
                Summary("c2", "Кто я в Pilot?", now.AddHours(-2), "glm-4.6"),
                Summary("c3", "Сравни структуру типов «Документ» и «Задание»", now.AddDays(-1).AddHours(-1), "kimi-k2"),
                Summary("c4", "Подготовь список файлов проекта «Склад Б» с датами изменения", now.AddDays(-3), "glm-4.6"),
                Summary("c5", "Какие атрибуты обязательны у типа «Договор»", now.AddDays(-12), "qwen3-coder"),
                Summary("c6", "Очень длинное название чата, которое не помещается в левую колонку и должно обрезаться многоточием", now.AddDays(-30), "deepseek-v3.2"),
            };
            _records["sample-open"] = OpenChat();
        }

        private static ChatSummary Summary(string id, string title, DateTime updated, string model) =>
            new ChatSummary { Id = id, Title = title, UpdatedUtc = updated, Model = model, Messages = 2 };

        private static ChatRecord OpenChat()
        {
            var record = new ChatRecord { Id = "sample-open", Title = "Найди все проекты 2024 года и ответственных", EngineId = EngineIds.BuiltIn, Model = "glm-4.6" };
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.User, Text = "Найди все проекты, созданные в 2024 году, и покажи, кто за них отвечает." });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Thought, Text = "Сначала нужно найти тип «Проект» среди типов базы, затем искать объекты этого типа и читать атрибуты «Ответственный» и дату создания." });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Tool, Text = "list_types · фильтр «проект»", ToolId = "t1", Status = "completed" });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Tool, Text = "search_objects · тип «Проект»", ToolId = "t2", Status = "completed" });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Tool, Text = "get_object · Проект «Реконструкция цеха №4»", ToolId = "t3", Status = "failed" });
            record.Items.Add(new TranscriptItem
            {
                Kind = TranscriptKind.Assistant,
                Text = "Нашёл **12 проектов**, созданных в 2024 году. Вот основные:\n\n## Ответственные\n- «Мост через реку» — Иванов И. И.\n- «Реконструкция цеха №4» — Петрова А. С.\n- «Склад Б» — Сидоров П. П.\n\nЧтобы повторить поиск, выполните запрос:\n```\nsearch_objects type=\"Проект\" created>=2024-01-01\n```\nИдентификатор `ObjectId` у каждого проекта уникален. Дальше можно:\n\n1. Открыть карточку проекта и проверить права доступа.\n2. Выгрузить список вместе с датами изменения.\n\nОдин объект прочитать не удалось: у вас нет права просмотра.",
            });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.User, Text = "Покажи только те, где ответственный Петрова." });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Error, Text = "Модель не ответила за 120 с. Проверьте подключение и попробуйте ещё раз." });
            return record;
        }

        public IReadOnlyList<ChatSummary> List() => _items;
        public ChatRecord Load(string id) => _records.TryGetValue(id, out var record) ? record : null;
        public void Save(ChatRecord record) { }
        public void Delete(string id) { }
        public void Rename(string id, string title) { }
        public void Clear() { }
    }
}
