using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;
using PilotIntelligentChat.Extensibility;

namespace PackageConsumer
{
    /// <summary>Минимум, который делает чужой модуль: источник с чтением и записью и регистрация без ссылки на сборку чата.</summary>
    public sealed class Consumer : IChatToolSource
    {
        public string Id => "consumer";
        public string Title => "Проверка пакета";
        public string Description => "Источник из проверки пакета контракта.";

        public void DescribeTools(IChatToolBuilder tools) => tools
            .Read("ping", "Ответ без побочных эффектов", ToolArgs.Schema(new JObject()), (args, ct) => Task.FromResult<object>("pong"))
            .ReadPilot("whoami", "Вызов на потоке клиента", ToolArgs.Schema(new JObject()), (pilot, args) => pilot.Repository.GetCurrentPerson().Login)
            .Write("set", "Запись с карточкой", ToolArgs.Schema(new JObject { ["v"] = ToolArgs.Str("Значение") }, "v"),
                args => new ConfirmationRequest { Title = "записать", Lines = new[] { ToolArgs.Required(args, "v") } },
                (args, ct) => Task.FromResult<object>(new { ok = true }));

        public static void Start() => ChatToolSources.Register(new Consumer());
    }
}
