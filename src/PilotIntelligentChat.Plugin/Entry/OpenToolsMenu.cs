// Меню PilotOpenTools: одна выпадающая кнопка «PilotOpenTools» в главном меню клиента Pilot для всех расширений организации.
// Протокол версии 1, описание: https://github.com/PilotOpenTools/.github/tree/main/open-tools-menu
//
// ЭТОТ ФАЙЛ КОПИРУЕТСЯ В МОДУЛИ БЕЗ ИЗМЕНЕНИЙ. Править его только в репозитории .github, а затем обновить копии.
// Модули независимы: ни один не ссылается на другой, общий у них только протокол (имена пунктов), поэтому меню
// собирается одинаково при любом порядке загрузки и когда установлен один модуль.
// Код рассчитан на C# 7.3 и .NET Framework 4.8.
#pragma warning disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
#if !OPEN_TOOLS_NO_WPF
using System.Windows.Media;
using System.Windows.Media.Imaging;
#endif
using Ascon.Pilot.SDK.Menu;

namespace PilotOpenTools.Menu
{
    /// <summary>Выпадающая кнопка «PilotOpenTools» в главном меню клиента: найти или создать и положить в неё свой инструмент.</summary>
    internal static class OpenToolsMenu
    {
        /// <summary>Версия протокола. Меняется только при несовместимых изменениях имён пунктов.</summary>
        public const int ProtocolVersion = 1;

        /// <summary>Внутреннее имя корневого пункта в главном меню (одинаково у всех модулей).</summary>
        public const string RootName = "PilotOpenTools";

        /// <summary>Заголовок корневого пункта.</summary>
        public const string RootHeader = "PilotOpenTools";

        // Общая ячейка домена приложений: любой модуль кладёт сюда подпись, которую остальные при создании корневого пункта
        // дописывают к заголовку («PilotOpenTools · сервер»). Ссылок между модулями нет, обмен только строкой.
        private const string RootSuffixSlot = "PilotOpenTools.Menu.RootSuffix.v1";
        private const int RootSuffixMax = 60;

        /// <summary>
        /// Подпись к заголовку корневого пункта, например имя сервера. Вызывать как можно раньше (в конструкторе модуля и в начале Build):
        /// корневой пункт создаёт тот модуль, чей Build пришёл первым, и берёт подпись отсюда. null или пустая строка убирают подпись.
        /// </summary>
        public static void SetRootSuffix(string text)
        {
            try
            {
                var value = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
                if (value != null && value.Length > RootSuffixMax)
                    value = value.Substring(0, RootSuffixMax);
                AppDomain.CurrentDomain.SetData(RootSuffixSlot, value);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Заголовок корневого пункта с подписью, если она задана.</summary>
        public static string RootHeaderNow()
        {
            try
            {
                var suffix = AppDomain.CurrentDomain.GetData(RootSuffixSlot) as string;
                return string.IsNullOrEmpty(suffix) ? RootHeader : RootHeader + " · " + suffix;
            }
            catch (Exception)
            {
                return RootHeader;
            }
        }

        // Ранги: место инструмента в выпадашке. Порядок не зависит от порядка загрузки модулей.
        public const int RankChat = 10;
        public const int RankLookUp = 20;
        public const int RankReports = 30;
        public const int RankDynamo = 40;
        public const int RankTestHost = 50;
        /// <summary>Инструменты, которых нет в таблице: от 90 и выше, по алфавиту внутри ранга.</summary>
        public const int RankOther = 90;

        private const string ItemPrefix = "OpenTools_";
        private const string ContextPrefix = "OpenToolsCtx_";

        /// <summary>Переменная среды с путём к файлу: если задана, сборка контекстных меню пишет в него, что видела и куда вставила пункт (для проверки в живом клиенте).</summary>
        public const string TraceVariable = "PILOTOPENTOOLS_MENU_TRACE";

        /// <summary>
        /// Внутреннее имя пункта инструмента: <c>OpenTools_&lt;ранг из двух цифр&gt;_&lt;Id&gt;</c>. Только латиница, цифры и «_»
        /// (клиент делает из имени WPF-имя элемента). Имя содержит ранг, поэтому порядок пунктов считается по именам.
        /// </summary>
        public static string ItemName(int rank, string id)
        {
            if (rank < 0 || rank > 99)
                throw new ArgumentOutOfRangeException(nameof(rank), "Ранг от 0 до 99.");
            if (string.IsNullOrEmpty(id) || id.Any(c => !(c < 128 && (char.IsLetterOrDigit(c) || c == '_'))))
                throw new ArgumentException("Id инструмента: латиница, цифры и «_».", nameof(id));
            return ItemPrefix + rank.ToString("00", CultureInfo.InvariantCulture) + "_" + id;
        }

        /// <summary>
        /// Инструмент с одной командой: пункт прямо в выпадашке. Щелчок придёт в <c>OnMenuItemClick</c> с именем
        /// <see cref="ItemName"/>. Возвращает false, если пункт уже есть (меню строится повторно).
        /// Если выпадашку создать не удалось, пункт добавляется в главное меню отдельной кнопкой (как раньше): инструмент не пропадает.
        /// </summary>
        public static bool AddItem(IMenuBuilder mainMenu, int rank, string id, string header, OpenToolsIcon icon)
        {
            var name = ItemName(rank, id);
            var dropdown = TryGetDropdown(mainMenu);
            if (dropdown == null)
            {
                if (mainMenu.ItemNames.Contains(name))
                    return false;
                Decorate(mainMenu.AddItem(name, mainMenu.Count).WithHeader(header), icon);
                return true;
            }
            if (dropdown.ItemNames.Contains(name))
                return false;
            Decorate(dropdown.AddItem(name, IndexFor(dropdown, name)).WithHeader(header), icon);
            return true;
        }

        /// <summary>
        /// Инструмент с несколькими командами: пункт-группа с подменю. Возвращает подменю, в него модуль добавляет свои команды,
        /// или null, если группа уже есть (меню строится повторно, ничего добавлять не нужно).
        /// Если выпадашку создать не удалось, группа добавляется в главное меню отдельной кнопкой (как раньше).
        /// </summary>
        public static IMenuBuilder AddGroup(IMenuBuilder mainMenu, int rank, string id, string header, OpenToolsIcon icon)
        {
            var name = ItemName(rank, id);
            var dropdown = TryGetDropdown(mainMenu);
            if (dropdown == null)
            {
                if (mainMenu.ItemNames.Contains(name))
                    return null;
                return Decorate(mainMenu.AddItem(name, mainMenu.Count).WithHeader(header), icon).WithSubmenu();
            }
            if (dropdown.ItemNames.Contains(name))
                return null;
            return Decorate(dropdown.AddItem(name, IndexFor(dropdown, name)).WithHeader(header), icon).WithSubmenu();
        }

        /// <summary>
        /// Внутреннее имя пункта в контекстном меню (правая кнопка): <c>OpenToolsCtx_&lt;ранг из двух цифр&gt;_&lt;Id&gt;</c>, те же правила, что у <see cref="ItemName"/>.
        /// Щелчок приходит в <c>OnMenuItemClick</c> с этим именем.
        /// </summary>
        public static string ContextItemName(int rank, string id)
        {
            return ContextPrefix + ItemName(rank, id).Substring(ItemPrefix.Length);
        }

        /// <summary>
        /// Пункт в общий блок PilotOpenTools контекстного меню: все пункты расширений организации лежат вместе, после разделителя, в порядке рангов
        /// (чат 10, PilotLookUp 20, ...), в любом порядке загрузки модулей. Блок начинается с разделителя, который ставит тот модуль, чей <c>Build</c> пришёл первым
        /// (в пустом меню разделитель не нужен). Следующий модуль вставляет пункт среди уже лежащих пунктов блока по имени, а не в конец меню, поэтому чужие пункты,
        /// добавленные между модулями, блок не разрывают. Возвращает false, если пункт уже есть.
        /// Если клиент не даёт опираться на позиции (число имён не равно числу пунктов), пункт добавляется в конец меню, а разделитель ставит только первый.
        /// </summary>
        public static bool AddContextItem(IMenuBuilder menu, int rank, string id, string header, OpenToolsIcon icon)
        {
            var name = ContextItemName(rank, id);
            int count;
            var names = SnapshotNames(menu, out count);
            if (names.Contains(name))
                return false;
            var aligned = names.Count == count;
            var index = count;
            var addSeparator = false;
            var blockItems = 0;
            for (var i = 0; i < names.Count; i++)
                if (names[i] != null && names[i].StartsWith(ContextPrefix, StringComparison.Ordinal))
                    blockItems++;
            if (blockItems == 0)
                addSeparator = count > 0;
            else if (aligned)
            {
                var last = -1;
                var greater = -1;
                for (var i = 0; i < names.Count; i++)
                {
                    if (names[i] == null || !names[i].StartsWith(ContextPrefix, StringComparison.Ordinal))
                        continue;
                    last = i;
                    if (greater < 0 && string.CompareOrdinal(names[i], name) > 0)
                        greater = i;
                }
                index = greater >= 0 ? greater : last + 1;
            }
            Trace(name, names, count, aligned, index, addSeparator);
            if (addSeparator)
            {
                try
                {
                    menu.AddSeparator(index);
                    index++;
                }
                catch (Exception)
                {
                }
            }
            Decorate(menu.AddItem(name, index).WithHeader(header), icon);
            return true;
        }

        private static List<string> SnapshotNames(IMenuBuilder menu, out int count)
        {
            List<string> names;
            try
            {
                names = (menu.ItemNames ?? Enumerable.Empty<string>()).ToList();
            }
            catch (Exception)
            {
                names = new List<string>();
            }
            try
            {
                count = menu.Count;
            }
            catch (Exception)
            {
                count = names.Count;
            }
            return names;
        }

        private static void Trace(string name, List<string> names, int count, bool aligned, int index, bool separator)
        {
            try
            {
                var path = Environment.GetEnvironmentVariable(TraceVariable);
                if (string.IsNullOrEmpty(path))
                    return;
                var line = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " context " + name + " count=" + count + " names=" + names.Count
                    + " aligned=" + aligned + " index=" + index + " separator=" + separator + " [" + string.Join("|", names.Select(n => n ?? "<null>")) + "]" + Environment.NewLine;
                File.AppendAllText(path, line);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Значок на пункт меню. Ошибка со значком не должна ломать меню: пункт остаётся без значка.</summary>
        public static IMenuItemBuilder Decorate(IMenuItemBuilder item, OpenToolsIcon icon)
        {
            if (icon == null)
                return item;
            try
            {
                return icon.ApplyTo(item);
            }
            catch (Exception)
            {
                return item;
            }
        }

        /// <summary>Подменю корневого пункта: создаёт пункт «PilotOpenTools» в главном меню, если его ещё нет. null, если не вышло.</summary>
        private static IMenuBuilder TryGetDropdown(IMenuBuilder mainMenu)
        {
            try
            {
                if (!mainMenu.ItemNames.Contains(RootName))
                    Decorate(mainMenu.AddItem(RootName, mainMenu.Count).WithHeader(RootHeaderNow()), OpenToolsIcons.Root).WithSubmenu();
                return mainMenu.GetItem(RootName);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Индекс вставки: перед первым пунктом инструмента с большим именем (ранг, затем Id), иначе в конец.</summary>
        private static int IndexFor(IMenuBuilder dropdown, string name)
        {
            var index = 0;
            foreach (var existing in dropdown.ItemNames)
            {
                if (existing.StartsWith(ItemPrefix, StringComparison.Ordinal) && string.CompareOrdinal(existing, name) > 0)
                    return index;
                index++;
            }
            return dropdown.Count;
        }
    }

    /// <summary>
    /// Значок пункта меню: либо логотип (цветная картинка PNG 48 на 48, та же, что значок репозитория на GitHub; клиент её не перекрашивает),
    /// либо контур 24 на 24 одним цветом, цвет которого берётся у текущей темы клиента (светлая Jedi или тёмная Sith).
    /// </summary>
    internal sealed class OpenToolsIcon
    {
        /// <summary>Цвет, если тему определить не удалось: читается на светлом и на тёмном фоне меню (контраст не ниже 3:1).</summary>
        public const string FallbackGlyph = "#8C8C8C";

        /// <summary>Цвет значка на синей полосе главного меню (верхний уровень): светлый в обеих темах клиента.</summary>
        public const string OnBarColor = "#F0F0F0";

        private readonly string _path;
        private readonly string _color;
        private readonly string _logo;
#if !OPEN_TOOLS_NO_WPF
        private ImageSource _logoImage;
#endif

        private OpenToolsIcon(string pathData, string color, string pngBase64)
        {
            _path = pathData;
            _color = color;
            _logo = pngBase64;
        }

        /// <summary>Логотип проекта: картинка PNG в base64 (см. <see cref="OpenToolsLogos"/>).</summary>
        public static OpenToolsIcon Logo(string pngBase64)
        {
            return new OpenToolsIcon(null, null, pngBase64);
        }

        /// <summary>true для логотипа (цветная картинка), false для контура цвета темы.</summary>
        public bool IsLogo => _logo != null;

        /// <summary>Байты PNG логотипа.</summary>
        public byte[] ToPng()
        {
            return Convert.FromBase64String(_logo);
        }

        /// <param name="pathData">Данные контура в синтаксисе пути SVG (M, L, H, V, C, A, Z; координаты 0..24; числа и флаги через пробел).</param>
        /// <param name="color">Постоянный цвет (#RRGGBB). Без него цвет берётся у темы клиента при каждой сборке меню.</param>
        public OpenToolsIcon(string pathData, string color = null) : this(pathData, color, null)
        {
        }

        private string Hex => _color ?? GlyphColor();

        /// <summary>Цвет значков темы клиента (<c>ColorScheme.GlyphColor</c> из Ascon.Pilot.Theme), например «#606161»; без темы - <see cref="FallbackGlyph"/>.</summary>
        public static string GlyphColor()
        {
            try
            {
                return ReadThemeColor() ?? FallbackGlyph;
            }
            catch (Exception)
            {
                return FallbackGlyph;
            }
        }

        // Отдельным методом: если сборки WPF нет (тесты без Windows), сбой загрузки типов случится при вызове и будет пойман выше.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static string ReadThemeColor()
        {
#if OPEN_TOOLS_NO_WPF
            return null;
#else
            var theme = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Ascon.Pilot.Theme");
            var type = theme?.GetType("Ascon.Pilot.Theme.ColorScheme.ColorScheme");
            var value = type?.GetProperty("GlyphColor", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            if (value is System.Windows.Media.Color color)
                return "#" + color.R.ToString("X2") + color.G.ToString("X2") + color.B.ToString("X2");
            return null;
#endif
        }

        /// <summary>SVG значка с цветом темы (для <c>WithIcon(byte[])</c>).</summary>
        public byte[] ToSvg()
        {
            var svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"24\" height=\"24\" viewBox=\"0 0 24 24\"><path d=\"" + _path
                + "\" fill=\"none\" stroke=\"" + Hex + "\" stroke-width=\"1.8\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/></svg>";
            return Encoding.UTF8.GetBytes(svg);
        }

#if !OPEN_TOOLS_NO_WPF
        /// <summary>Логотип как картинка WPF (для <c>WithIcon(ImageSource)</c>): разбирается один раз, дальше берётся готовая замороженная.</summary>
        public ImageSource ToLogoImage()
        {
            lock (this)
            {
                if (_logoImage != null)
                    return _logoImage;
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = new MemoryStream(ToPng());
                image.EndInit();
                image.Freeze();
                _logoImage = image;
                return image;
            }
        }

        /// <summary>Контурный значок как картинка WPF (для <c>WithIcon(ImageSource)</c>): тот же контур и цвет, без разбора SVG.</summary>
        public ImageSource ToImage()
        {
            var brush = new SolidColorBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString(Hex));
            brush.Freeze();
            var pen = new Pen(brush, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            pen.Freeze();
            var group = new DrawingGroup();
            // Невидимый прямоугольник 24 на 24 задаёт размер картинки, иначе он считался бы по контуру.
            group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new System.Windows.Rect(0, 0, 24, 24))));
            group.Children.Add(new GeometryDrawing(null, pen, Geometry.Parse(_path)));
            group.Freeze();
            var image = new DrawingImage(group);
            image.Freeze();
            return image;
        }
#endif

        /// <summary>Способ передачи значка клиенту (выбран по живой проверке: см. README протокола): контур уходит как SVG, логотип как картинка WPF.</summary>
        public IMenuItemBuilder ApplyTo(IMenuItemBuilder item)
        {
            if (_logo == null)
                return item.WithIcon(ToSvg());
#if OPEN_TOOLS_NO_WPF
            return item.WithIcon(ToPng());
#else
            return item.WithIcon(ToLogoImage());
#endif
        }
    }

    /// <summary>
    /// Общий набор значков PilotOpenTools. Верхний уровень (корень выпадашки и пункты модулей, в том числе в контекстных меню) - логотипы
    /// проектов, те же, что значки репозиториев и знак организации. Команды внутри модуля - контуры одного стиля (1,8 пикселя на сетке 24,
    /// скруглённые концы) цвета темы клиента.
    /// </summary>
    internal static class OpenToolsIcons
    {
        public static readonly OpenToolsIcon Root = OpenToolsIcon.Logo(OpenToolsLogos.Org);
        public static readonly OpenToolsIcon Chat = OpenToolsIcon.Logo(OpenToolsLogos.Chat);
        public static readonly OpenToolsIcon LookUp = OpenToolsIcon.Logo(OpenToolsLogos.LookUp);
        public static readonly OpenToolsIcon Reports = OpenToolsIcon.Logo(OpenToolsLogos.Reports);
        public static readonly OpenToolsIcon TestHost = OpenToolsIcon.Logo(OpenToolsLogos.TestHost);
        public static readonly OpenToolsIcon Dynamo = OpenToolsIcon.Logo(OpenToolsLogos.Dynamo);

        public static readonly OpenToolsIcon LookSelected = new OpenToolsIcon("M18 12 A6 6 0 1 1 6 12 A6 6 0 1 1 18 12 Z M12 3 V6 M12 18 V21 M3 12 H6 M18 12 H21 M12 11 V13");
        public static readonly OpenToolsIcon LookDb = new OpenToolsIcon("M5 6 C5 4.5 8 3.5 12 3.5 C16 3.5 19 4.5 19 6 C19 7.5 16 8.5 12 8.5 C8 8.5 5 7.5 5 6 Z M5 6 V18 C5 19.5 8 20.5 12 20.5 C16 20.5 19 19.5 19 18 V6 M5 12 C5 13.5 8 14.5 12 14.5 C16 14.5 19 13.5 19 12");
        public static readonly OpenToolsIcon Search = new OpenToolsIcon("M17 10.5 A6.5 6.5 0 1 1 4 10.5 A6.5 6.5 0 1 1 17 10.5 Z M15.5 15.5 L21 21");
        public static readonly OpenToolsIcon Events = new OpenToolsIcon("M3 12 H7 L9.5 6 L13.5 18 L16 12 H21");
        public static readonly OpenToolsIcon Settings = new OpenToolsIcon("M4 7 H6 M10 7 H20 M10 7 A2 2 0 1 1 6 7 A2 2 0 1 1 10 7 Z M4 17 H14 M18 17 H20 M18 17 A2 2 0 1 1 14 17 A2 2 0 1 1 18 17 Z");
        /// <summary>Облачко: «Спросить у ИИ» в контекстном меню.</summary>
        public static readonly OpenToolsIcon Ask = new OpenToolsIcon("M5 5 H19 A2 2 0 0 1 21 7 V14 A2 2 0 0 1 19 16 H11 L7 20 V16 H5 A2 2 0 0 1 3 14 V7 A2 2 0 0 1 5 5 Z M8 9.5 H16 M8 12.5 H13");
        /// <summary>Ключ: права пользователя на объект.</summary>
        public static readonly OpenToolsIcon Access = new OpenToolsIcon("M15.5 8.5 A4.5 4.5 0 1 1 6.5 8.5 A4.5 4.5 0 1 1 15.5 8.5 Z M10 13 L10 21 M10 17 H13 M10 20 H12.5");
    }

    /// <summary>Логотипы проектов для верхнего уровня меню: PNG 48 на 48 в base64.</summary>
    internal static class OpenToolsLogos
    {
        // <logos> создано tools/make_logos.py из logos/*.svg, руками не править
        public const string Org = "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";
        public const string Chat = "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";
        public const string LookUp = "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";
        public const string Reports = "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";
        public const string TestHost = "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";
        public const string Dynamo = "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";
        // </logos>
    }
}
