using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Tools;
using Newtonsoft.Json.Linq;

namespace PilotIntelligentChat.Core.Pilot
{
    /// <summary>Для ACP и внешнего MCP сохраняем прямые вызовы. Наборы скрипта живут один execute.</summary>
    public sealed class PilotExternalTools : IMcpToolProvider, IToolCatalog, IToolDescriber
    {
        internal PilotTools Tools { get; }
        private readonly IMcpToolProvider _modules;

        public PilotExternalTools(PilotTools tools) : this(tools, null) { }

        private PilotExternalTools(PilotTools tools, IMcpToolProvider modules)
        {
            Tools = tools ?? throw new ArgumentNullException(nameof(tools));
            _modules = modules;
        }

        /// <summary>
        /// Тот же каталог вместе с инструментами подключённых модулей Pilot: для внешних агентов чата, напрямую и внутри execute.
        /// Внешний MCP их не получает.
        /// </summary>
        public PilotExternalTools With(IMcpToolProvider modules) => new PilotExternalTools(Tools, modules);

        public event EventHandler ToolsChanged
        {
            add
            {
                Tools.ToolsChanged += value;
                if (_modules != null)
                    _modules.ToolsChanged += value;
            }
            remove
            {
                Tools.ToolsChanged -= value;
                if (_modules != null)
                    _modules.ToolsChanged -= value;
            }
        }

        private CodeModeToolProvider Open()
        {
            var store = new DataSetStore();
            var providers = new List<IMcpToolProvider> { Tools, Tools.CreateScriptSetTools(store) };
            if (_modules != null)
                providers.Add(_modules);
            new PilotCodeModeModule().ContributeTools(new ToolModuleContext { Providers = providers, DataSets = store });
            return new CompositeToolProvider(providers, dataSets: store).UseCodeMode(PilotCodeModeModule.Options());
        }

        public IReadOnlyList<McpToolDefinition> AllTools => Catalog(Direct(Tools.AllTools, AllOfModules));

        public IReadOnlyList<McpToolDefinition> ListTools() => Catalog(Direct(Tools.ListTools(), _modules?.ListTools()));

        /// <summary>При совпадении имён остаётся инструмент Pilot, как и во встроенном агенте.</summary>
        private IReadOnlyList<McpToolDefinition> Direct(IReadOnlyList<McpToolDefinition> pilot, IReadOnlyList<McpToolDefinition> modules)
        {
            if (modules == null || modules.Count == 0)
                return pilot;
            var taken = new HashSet<string>(Tools.AllTools.Select(t => t.Name).Concat(new[] { "search", "execute" }), StringComparer.Ordinal);
            return pilot.Concat(modules.Where(t => !taken.Contains(t.Name))).ToArray();
        }

        private IReadOnlyList<McpToolDefinition> AllOfModules => (_modules as IToolCatalog)?.AllTools ?? _modules?.ListTools();

        // По полному каталогу: скрытый в режиме чтения инструмент модуля должен ответить отказом, а не «неизвестный инструмент».
        private bool FromModule(string name) => _modules != null && Tools.AllTools.All(t => t.Name != name) && AllOfModules.Any(t => t.Name == name);

        private IReadOnlyList<McpToolDefinition> Catalog(IReadOnlyList<McpToolDefinition> direct)
        {
            using var session = Open();
            return direct.Concat(session.ListTools().Select(t => t.Name == "execute"
                ? new McpToolDefinition(t.Name, t.Description +
                    " Use set_view and set_transform within this execute. Sets expire when it returns.",
                    t.InputSchema, direct.All(d => d.ReadOnly))
                : t)).ToArray();
        }

        public async Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation)
        {
            if (name != "search" && name != "execute")
                return await (FromModule(name) ? _modules : Tools).CallAsync(name, arguments, cancellation).ConfigureAwait(false);

            using var session = Open();
            return await session.CallAsync(name, arguments, cancellation).ConfigureAwait(false);
        }

        /// <summary>Подпись шага в ленте: какие инструменты вызывает скрипт, что ищет агент, какой модуль работает.</summary>
        public string Describe(string toolName, JObject arguments)
        {
            if (toolName != "search" && toolName != "execute")
                return FromModule(toolName) ? (_modules as IToolDescriber)?.Describe(toolName, arguments) : null;

            using var session = Open();
            return session.Describe(toolName, arguments);
        }
    }
}
