using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PilotIntelligentChat.Core.Rpc;

namespace PilotIntelligentChat.Core.Mcp
{
    /// <summary>
    /// Ретранслятор моста: MCP по stdio от агента переправляется в канал к клиенту Pilot и обратно.
    /// Если канал закрылся (клиент закрыт, модуль выгружен), висящие и все следующие запросы получают понятную ошибку
    /// <see cref="RpcCodes.PilotClosed"/>. Процесс моста при этом не падает: агент должен показать пользователю причину,
    /// а не «MCP-сервер упал».
    /// </summary>
    public sealed class BridgeRelay
    {
        public const string ClosedMessage =
            "Клиент Pilot закрыт или модуль PilotIntelligentChat выгружен: данные Pilot недоступны. Откройте клиент и начните новый чат.";

        private readonly TextReader _agentInput;
        private readonly TextWriter _agentOutput;
        private readonly TextReader _pilotInput;
        private readonly TextWriter _pilotOutput;
        private readonly Action<string> _log;
        private readonly object _agentGate = new object();
        private readonly object _pilotGate = new object();
        private readonly ConcurrentDictionary<string, JToken> _pending = new ConcurrentDictionary<string, JToken>();
        private volatile bool _pilotLost;

        public BridgeRelay(TextReader agentInput, TextWriter agentOutput, TextReader pilotInput, TextWriter pilotOutput, Action<string> log = null)
        {
            _agentInput = agentInput;
            _agentOutput = agentOutput;
            _pilotInput = pilotInput;
            _pilotOutput = pilotOutput;
            _log = log;
        }

        public bool PilotLost => _pilotLost;

        /// <summary>Работает, пока агент не закроет свой stdout (то есть наш stdin).</summary>
        public async Task RunAsync()
        {
            var pump = Task.Run(PumpFromPilotAsync);

            string line;
            while ((line = await _agentInput.ReadLineAsync().ConfigureAwait(false)) != null)
            {
                if (line.Length == 0)
                    continue;
                JObject message;
                try
                {
                    message = JObject.Parse(line);
                }
                catch (JsonException)
                {
                    continue;
                }

                var id = message["id"];
                var isRequest = id != null && id.Type != JTokenType.Null && message["method"] != null;
                if (!_pilotLost)
                {
                    if (isRequest)
                        _pending[JsonRpc.Key(id)] = id;
                    try
                    {
                        WriteToPilot(line);
                        continue;
                    }
                    catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                    {
                        OnPilotLost();
                        continue; // ответ на этот запрос уже отправил OnPilotLost
                    }
                }
                if (isRequest)
                    WriteClosedError(id);
            }

            // Агент закончил: дальше ждать клиента незачем.
            _ = pump;
        }

        private void WriteToPilot(string line)
        {
            lock (_pilotGate)
            {
                _pilotOutput.Write(line);
                _pilotOutput.Write('\n');
                _pilotOutput.Flush();
            }
        }

        private async Task PumpFromPilotAsync()
        {
            try
            {
                string line;
                while ((line = await _pilotInput.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    try
                    {
                        var id = JObject.Parse(line)["id"];
                        if (id != null && id.Type != JTokenType.Null)
                            _pending.TryRemove(JsonRpc.Key(id), out _);
                    }
                    catch (JsonException)
                    {
                        // Не JSON: всё равно отдаём агенту как есть.
                    }
                    WriteToAgent(line);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
            {
                // Канал оборван.
            }
            OnPilotLost();
        }

        private void OnPilotLost()
        {
            if (_pilotLost)
                return;
            _pilotLost = true;
            _log?.Invoke("канал к клиенту Pilot закрыт");
            foreach (var key in _pending.Keys)
            {
                if (_pending.TryRemove(key, out var id))
                    WriteClosedError(id);
            }
        }

        private void WriteClosedError(JToken id) =>
            WriteToAgent(JsonRpc.Error(id, RpcCodes.PilotClosed, ClosedMessage).ToString(Formatting.None));

        private void WriteToAgent(string line)
        {
            lock (_agentGate)
            {
                try
                {
                    _agentOutput.Write(line);
                    _agentOutput.Write('\n');
                    _agentOutput.Flush();
                }
                catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                {
                    // Агент закрыл stdout: отвечать некому.
                }
            }
        }
    }
}
