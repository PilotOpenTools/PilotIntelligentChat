using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace PilotIntelligentChat.Plugin.Ui
{
    internal sealed class CardButton
    {
        public CardButton(string text, string automationId)
        {
            Text = text;
            AutomationId = automationId;
        }

        public string Text { get; }
        public string AutomationId { get; }
    }

    /// <summary>
    /// Карточка с вопросом пользователю внутри окна чата: заголовок, строки и кнопки. После выбора сворачивается в одну строку.
    /// Используется для подтверждения записи в Pilot и для вопросов внешних движков.
    /// </summary>
    internal sealed class DecisionCard : Border
    {
        private readonly TaskCompletionSource<int> _result = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly string _title;

        public DecisionCard(string title, IEnumerable<string> lines, IReadOnlyList<CardButton> buttons, Brush accent)
        {
            _title = title;
            BorderBrush = accent;
            BorderThickness = new Thickness(2);
            CornerRadius = new CornerRadius(4);
            Padding = new Thickness(10);
            Margin = new Thickness(0, 6, 0, 6);

            var body = new StackPanel();
            body.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            foreach (var line in lines ?? new string[0])
                body.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            for (var i = 0; i < buttons.Count; i++)
            {
                var index = i;
                var button = new Button { Content = buttons[i].Text, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 8, 0) };
                AutomationProperties.SetAutomationId(button, buttons[i].AutomationId);
                button.Click += (s, e) => Resolve(index, buttons[index].Text);
                row.Children.Add(button);
            }
            body.Children.Add(row);
            Child = body;
        }

        /// <summary>Индекс нажатой кнопки или -1, если вопрос закрыт без ответа (время вышло, чат закрыт).</summary>
        public Task<int> Result => _result.Task;

        public void Resolve(int index, string summary)
        {
            if (!_result.TrySetResult(index))
                return;
            Collapse(index < 0 ? summary : _title + ": " + summary);
        }

        private void Collapse(string text)
        {
            BorderThickness = new Thickness(0, 0, 0, 0);
            Padding = new Thickness(0);
            Margin = new Thickness(0, 4, 0, 4);
            Child = new TextBlock { Text = "▸ " + text, Foreground = SystemColors.GrayTextBrush, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        }
    }
}
