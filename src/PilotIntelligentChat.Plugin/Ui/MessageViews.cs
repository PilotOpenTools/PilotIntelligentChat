using System;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace PilotIntelligentChat.Plugin.Ui
{
    /// <summary>Ответ ассистента: текст с разметкой (выделяется и копируется) и сворачиваемые рассуждения модели.</summary>
    internal sealed class AssistantMessage : StackPanel
    {
        private readonly RichTextBox _body;
        private readonly StringBuilder _text = new StringBuilder();
        private readonly StringBuilder _thoughts = new StringBuilder();
        private readonly Expander _thoughtsExpander;
        private readonly TextBlock _thoughtsText;
        private readonly Button _copy;
        private bool _renderScheduled;

        public AssistantMessage()
        {
            Margin = new Thickness(0, 6, 0, 6);
            _body = new RichTextBox
            {
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Visibility = Visibility.Collapsed, // пока текста нет (идут только рассуждения или инструменты), пустое поле не занимает места
            };
            AutomationProperties.SetAutomationId(_body, UiIds.AssistantMessage);

            _thoughtsText = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = SystemColors.GrayTextBrush, FontStyle = FontStyles.Italic, FontSize = 12 };
            _thoughtsExpander = new Expander
            {
                Header = "Ход рассуждений модели",
                IsExpanded = false,
                Visibility = Visibility.Collapsed,
                Content = _thoughtsText,
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 4),
            };
            _body.IsDocumentEnabled = true; // нужно, чтобы работали кнопки «Копировать» в блоках кода

            _copy = new Button
            {
                Content = "Копировать ответ",
                FontSize = 11,
                Padding = new Thickness(8, 1, 8, 1),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 2, 0, 0),
                Visibility = Visibility.Collapsed,
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            AutomationProperties.SetAutomationId(_copy, UiIds.CopyAnswer);
            _copy.Click += (s, e) =>
            {
                if (Clipboard2.TrySetText(_text.ToString()))
                    _copy.Content = "Скопировано";
            };

            Children.Add(_thoughtsExpander);
            Children.Add(_body);
            Children.Add(_copy);
        }

        /// <summary>Ответ закончен: появляется кнопка копирования всего ответа.</summary>
        public void Complete()
        {
            if (_text.Length > 0)
                _copy.Visibility = Visibility.Visible;
        }

        public string Text => _text.ToString();

        public void AppendText(string chunk)
        {
            _text.Append(chunk);
            ScheduleRender();
        }

        public void AppendThought(string chunk)
        {
            _thoughts.Append(chunk);
            _thoughtsText.Text = _thoughts.ToString();
            _thoughtsExpander.Visibility = Visibility.Visible;
        }

        private void ScheduleRender()
        {
            if (_renderScheduled)
                return;
            _renderScheduled = true;
            // Фоновый приоритет склеивает поток мелких фрагментов в одну перерисовку.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _renderScheduled = false;
                if (_text.Length > 0)
                    _body.Visibility = Visibility.Visible;
                _body.Document = FlowRenderer.Render(_text.ToString());
            }), DispatcherPriority.Background);
        }
    }

    /// <summary>Буфер обмена Windows бывает занят другой программой: тогда копирование тихо не выполняется, а не роняет окно.</summary>
    internal static class Clipboard2
    {
        public static bool TrySetText(string text)
        {
            try
            {
                Clipboard.SetText(text ?? "");
                return true;
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                return false;
            }
        }
    }

    internal static class MessageFactory
    {
        public static UIElement User(string text)
        {
            var box = new TextBox
            {
                Text = text,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
            };
            AutomationProperties.SetAutomationId(box, UiIds.UserMessage);
            return new Border
            {
                Background = SystemColors.ControlLightBrush,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(40, 6, 0, 6),
                Child = box,
            };
        }

        public static UIElement Error(string text)
        {
            var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick };
            AutomationProperties.SetAutomationId(block, UiIds.ErrorMessage);
            return new Border
            {
                BorderBrush = Brushes.Firebrick,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 6, 0, 6),
                Child = block,
            };
        }

        public static TextBlock Notice(string text) => new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Foreground = SystemColors.GrayTextBrush,
            FontSize = 12,
            Margin = new Thickness(0, 3, 0, 3),
        };
    }
}
