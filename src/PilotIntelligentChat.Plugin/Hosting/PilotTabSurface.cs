using System;
using System.Linq;
using System.Windows;
using Ascon.Pilot.SDK;
using NetIntelligentChat.Wpf.Hosting;

namespace PilotIntelligentChat.Plugin.Hosting
{
    /// <summary>Вкладка клиента Pilot как место показа чата (<see cref="ITabServiceProvider"/>).</summary>
    internal sealed class PilotTabSurface : IChatSurface
    {
        private readonly ITabServiceProvider _tabs;

        /// <summary>Представление чата, переданное клиенту при первом открытии (нужно, чтобы вписать текст в поле ввода).</summary>
        public FrameworkElement View { get; private set; }

        public PilotTabSurface(ITabServiceProvider tabs)
        {
            _tabs = tabs ?? throw new ArgumentNullException(nameof(tabs));
        }

        public bool IsOpen(string title)
        {
            var titles = _tabs.GetTabPageTitles();
            return titles != null && titles.Any(t => string.Equals(t, title, StringComparison.Ordinal));
        }

        public void Activate(string title) => _tabs.ActivateTabPage(title);

        /// <summary>Закрывает вкладку чата, если она открыта (при пересоздании чата после смены подключения клиента).</summary>
        public void TryClose(string title)
        {
            if (IsOpen(title))
                _tabs.CloseTabPage(title);
        }

        public void Open(string title, FrameworkElement view)
        {
            View = view;
            _tabs.OpenTabPage(title, view, true);
        }
    }
}
