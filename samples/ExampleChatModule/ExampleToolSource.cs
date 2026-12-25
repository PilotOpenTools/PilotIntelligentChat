using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;
using PilotIntelligentChat.Extensibility;

namespace ExampleChatModule
{
    /// <summary>
    /// Образец источника инструментов: «кто я» (чтение, через SDK Pilot на потоке клиента) и «запомнить заметку» (запись с карточкой).
    /// В чате инструменты называются example_whoami, example_remember, пользователь включает модуль «Образец модуля» в настройках чата.
    /// </summary>
    public sealed class ExampleToolSource : IChatToolSource
    {
        private readonly List<string> _notes = new List<string>();

        public string Id => "example";

        public string Title => "Образец модуля";

        public string Description => "Учебный модуль: говорит, кто вошёл в Pilot, и запоминает заметки до закрытия клиента.";

        public void DescribeTools(IChatToolBuilder tools)
        {
            tools
                // Объекты SDK Pilot привязаны к потоку клиента: ReadPilot выполняет код на нём.
                .ReadPilot("whoami", "Кто сейчас вошёл в Pilot (имя и логин).", ToolArgs.Schema(new JObject()), (pilot, args) =>
                {
                    var person = pilot.Repository.GetCurrentPerson();
                    return new { person.DisplayName, person.Login };
                })
                .Read("notes", "Заметки, которые модуль запомнил.", ToolArgs.Schema(new JObject()),
                    (args, ct) => { lock (_notes) return Task.FromResult<object>(_notes.ToArray()); })
                .Write("remember", "Запоминает заметку в модуле (до закрытия клиента).",
                    ToolArgs.Schema(new JObject { ["text"] = ToolArgs.Str("Текст заметки") }, "text"),
                    args => new ConfirmationRequest { Title = "запомнить заметку", Lines = new[] { ToolArgs.Required(args, "text") } },
                    (args, ct) =>
                    {
                        lock (_notes)
                        {
                            _notes.Add(ToolArgs.Required(args, "text"));
                            return Task.FromResult<object>(new { ok = true, total = _notes.Count });
                        }
                    });
        }
    }
}
