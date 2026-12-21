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
    public sealed class PilotExternalTools : IMcpToolProvider, IToolCatalog
    {
        internal PilotTools Tools { get; }

        public PilotExternalTools(PilotTools tools) => Tools = tools ?? throw new ArgumentNullException(nameof(tools));

        public event EventHandler ToolsChanged
        {
            add => Tools.ToolsChanged += value;
            remove => Tools.ToolsChanged -= value;
        }

        private CodeModeToolProvider Open()
        {
            var store = new DataSetStore();
            var providers = new List<IMcpToolProvider> { Tools, Tools.CreateScriptSetTools(store) };
            new PilotCodeModeModule().ContributeTools(new ToolModuleContext { Providers = providers, DataSets = store });
            return new CompositeToolProvider(providers, dataSets: store).UseCodeMode(PilotCodeModeModule.Options());
        }

        public IReadOnlyList<McpToolDefinition> AllTools => Catalog(Tools.AllTools);

        public IReadOnlyList<McpToolDefinition> ListTools() => Catalog(Tools.ListTools());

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
                return await Tools.CallAsync(name, arguments, cancellation).ConfigureAwait(false);

            using var session = Open();
            return await session.CallAsync(name, arguments, cancellation).ConfigureAwait(false);
        }
    }
}
