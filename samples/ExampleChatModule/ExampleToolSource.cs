using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using Ascon.Pilot.SDK;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;

namespace ExampleChatModule
{
    /// <summary>
    /// Образец источника инструментов: «кто я» (чтение, через SDK Pilot на потоке клиента) и «запомнить заметку» (запись с карточкой).
    /// В чате инструменты называются example_whoami, example_remember, пользователь включает модуль «Образец модуля» в настройках чата.
    /// </summary>
    public sealed class ExampleToolSource : IChatToolSource
    {
        private readonly IObjectsRepository _repository;
        private readonly List<string> _notes = new List<string>();

        public ExampleToolSource(IObjectsRepository repository)
        {
            _repository = repository;
        }

        public string Id => "example";

        public string Title => "Образец модуля";

        public string Description => "Учебный модуль: говорит, кто вошёл в Pilot, и запоминает заметки до закрытия клиента.";

        public void DescribeTools(IChatToolBuilder tools)
        {
            tools
                .Read("whoami", "Кто сейчас вошёл в Pilot (имя и логин).", ToolArgs.Schema(new JObject()), async (args, ct) =>
                {
                    // Объекты SDK Pilot привязаны к потоку клиента: вызываем их через его Dispatcher.
                    var person = await Application.Current.Dispatcher.InvokeAsync(() => _repository.GetCurrentPerson());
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
