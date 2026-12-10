using System.Windows;
using System.Windows.Controls;

namespace PilotIntelligentChat.Plugin.Ui
{
    /// <summary>Маленькое окно с одной строкой ввода: переименование чата.</summary>
    internal sealed class TextPrompt : Window
    {
        private readonly TextBox _box = new TextBox { Margin = new Thickness(0, 8, 0, 12), MinWidth = 320 };

        private TextPrompt(string title, string label, string initial)
        {
            Title = title;
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            _box.Text = initial ?? "";
            var ok = new Button { Content = "Сохранить", IsDefault = true, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 8, 0) };
            ok.Click += (s, e) => DialogResult = true;
            var cancel = new Button { Content = "Отмена", IsCancel = true, Padding = new Thickness(14, 4, 14, 4) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);

            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(new TextBlock { Text = label });
            root.Children.Add(_box);
            root.Children.Add(buttons);
            Content = root;
            Loaded += (s, e) =>
            {
                _box.Focus();
                _box.SelectAll();
            };
        }

        /// <summary>Возвращает введённый текст или null, если пользователь отказался.</summary>
        public static string Ask(Window owner, string title, string label, string initial)
        {
            var window = new TextPrompt(title, label, initial) { Owner = owner };
            if (owner == null)
                window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return window.ShowDialog() == true && !string.IsNullOrWhiteSpace(window._box.Text) ? window._box.Text.Trim() : null;
        }
    }
}
