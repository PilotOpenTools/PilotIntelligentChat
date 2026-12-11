using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace PilotIntelligentChat.Plugin.Pilot
{
    /// <summary>
    /// Небольшое уведомление в правом нижнем углу экрана. Своё окно, а не значок в трее клиента: на проверке
    /// IPilotDialogService.ShowBalloon отвечал без ошибки, но Windows уведомления не показывал (клиент не зарегистрирован как отправитель).
    /// Окно не отбирает фокус, пропускает щелчки мыши сквозь себя (иначе на 6 секунд закрывало бы кнопку отправки чата, если клиент развёрнут
    /// на весь экран) и закрывается само.
    /// </summary>
    internal static class ToastWindow
    {
        private const int Seconds = 6;
        private const int GwlExStyle = -20;
        private const int WsExTransparent = 0x20;
        private const int WsExToolWindow = 0x80;
        private const int WsExNoActivate = 0x08000000;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

        /// <summary>Вызывать на UI-потоке клиента.</summary>
        public static void Show(string title, string message, string icon)
        {
            var accent = icon == "error" ? Color.FromRgb(0xD3, 0x2F, 0x2F) : icon == "warning" ? Color.FromRgb(0xF5, 0x9E, 0x0B) : Color.FromRgb(0x2F, 0x80, 0xED);

            var body = new StackPanel { Margin = new Thickness(14, 10, 14, 12) };
            body.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis });
            body.Children.Add(new TextBlock { Text = message, Margin = new Thickness(0, 4, 0, 0), FontSize = 13, Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0xE0, 0xE0)), TextWrapping = TextWrapping.Wrap, MaxHeight = 120 });

            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x2D, 0x31)),
                BorderBrush = new SolidColorBrush(accent),
                BorderThickness = new Thickness(4, 0, 0, 0),
                CornerRadius = new CornerRadius(4),
                Child = body,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.4 },
                Margin = new Thickness(10),
            };

            var window = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowInTaskbar = false,
                ShowActivated = false,
                Topmost = true,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight,
                MaxWidth = 380,
                Content = card,
            };
            window.SourceInitialized += (s, e) =>
            {
                window.UpdateLayout();
                var area = SystemParameters.WorkArea;
                window.Left = area.Right - window.ActualWidth - 8;
                window.Top = area.Bottom - window.ActualHeight - 8;

                // Щелчки идут к окну под уведомлением, фокус не берётся, в Alt+Tab окна нет.
                var handle = new WindowInteropHelper(window).Handle;
                SetWindowLong(handle, GwlExStyle, GetWindowLong(handle, GwlExStyle) | WsExTransparent | WsExToolWindow | WsExNoActivate);
            };

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Seconds) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                if (window.IsLoaded)
                    window.Close();
            };
            window.Closed += (s, e) => timer.Stop();
            window.Show();
            timer.Start();
        }
    }
}
