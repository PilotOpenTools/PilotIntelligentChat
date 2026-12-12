using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>
    /// Начало вопроса для пункта «Спросить у ИИ» в контекстном меню объектов: называет выбранное и заканчивается двоеточием с пробелом,
    /// чтобы человек сразу дописал сам вопрос. Отправляет сообщение уже он; что именно выбрано, агент перечитывает инструментом
    /// get_client_context (слова «выбранное» и «это» в системном промпте значат выбранное в обозревателе).
    /// </summary>
    public static class AskPrompt
    {
        /// <summary>Сколько имён вписывается в текст; остальные считаются числом.</summary>
        public const int MaxNames = 3;

        /// <summary>Длиннее имя обрезается с многоточием.</summary>
        public const int MaxNameLength = 60;

        /// <param name="items">Выбранные объекты (имена).</param>
        /// <param name="total">Сколько выбрано всего (может быть больше, чем в <paramref name="items"/>).</param>
        public static string Build(IReadOnlyList<SelectedObject> items, int total)
        {
            var names = (items ?? new SelectedObject[0]).Select(i => Clip(i?.Name)).Where(n => n.Length > 0).ToList();
            var count = total > names.Count ? total : names.Count;
            if (count == 0)
                return string.Empty;
            if (count == 1)
                return names.Count == 1 ? "Про выбранный объект «" + names[0] + "»: " : "Про выбранный объект: ";
            var shown = names.Take(MaxNames).ToList();
            var text = new StringBuilder("Про выбранные объекты");
            if (shown.Count == 0)
                return text.Append(" (").Append(count).Append("): ").ToString();
            var rest = count - shown.Count;
            text.Append(rest > 0 ? " (" : " ");
            text.Append(string.Join(", ", shown.Select(n => "«" + n + "»")));
            if (rest > 0)
                text.Append(" и ещё ").Append(rest).Append(")");
            return text.Append(": ").ToString();
        }

        private static string Clip(string name)
        {
            var value = (name ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
            return value.Length <= MaxNameLength ? value : value.Substring(0, MaxNameLength - 1).TrimEnd() + "…";
        }
    }
}
