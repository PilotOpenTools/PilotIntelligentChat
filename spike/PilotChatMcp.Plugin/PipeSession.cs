using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PilotChatMcp
{
    // Один мост = одна сессия чата. Протокол канала: первая строка {"secret": "..."}, ответ {"ok":true},
    // дальше строки JSON-RPC MCP в обе стороны (одна строка = одно сообщение).
    internal sealed class PipeSession
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private readonly Host _host;
        private readonly NamedPipeServerStream _pipe;
        private readonly string _id;
        private readonly byte[] _secret;
        private readonly CancellationToken _stop;
        private readonly object _writeGate = new object();
        private StreamWriter _writer;

        public PipeSession(Host host, NamedPipeServerStream pipe, string id, byte[] secret, CancellationToken stop)
        {
            _host = host;
            _pipe = pipe;
            _id = id;
            _secret = secret;
            _stop = stop;
        }

        public async Task RunAsync()
        {
            using (_pipe)
            using (_stop.Register(() => { try { _pipe.Dispose(); } catch (ObjectDisposedException) { } }))
            {
                try
                {
                    var reader = new StreamReader(_pipe, Utf8);
                    _writer = new StreamWriter(_pipe, Utf8) { AutoFlush = true, NewLine = "\n" };

                    var hello = await reader.ReadLineAsync().ConfigureAwait(false);
                    var presented = hello == null ? null : (string)JObject.Parse(hello)["secret"];
                    if (!Host.SecretMatches(_secret, presented))
                    {
                        _host.Log.Write("session-rejected", new { session = _id });
                        Send(new JObject { ["ok"] = false });
                        return;
                    }
                    Send(new JObject { ["ok"] = true });
                    _host.Log.Write("session-open", new { session = _id });

                    string line;
                    while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
                    {
                        JObject msg;
                        try
                        {
                            msg = JObject.Parse(line);
                        }
                        catch (JsonException)
                        {
                            Send(Error(null, -32700, "Parse error"));
                            continue;
                        }
                        // Запросы обрабатываются параллельно: ожидание подтверждения записи не должно блокировать чтение.
                        _ = Task.Run(() => HandleAsync(msg));
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                {
                    // Мост закрыл канал или клиент выгружается.
                }
                catch (Exception ex)
                {
                    _host.Log.Write("session-error", new { session = _id, error = ex.GetType().Name + ": " + ex.Message });
                }
                finally
                {
                    _host.Log.Write("session-closed", new { session = _id });
                }
            }
        }

        private async Task HandleAsync(JObject msg)
        {
            var id = msg["id"];
            var method = (string)msg["method"];
            if (method == null)
                return;
            if (id == null)
            {
                if (method != "notifications/initialized")
                    _host.Log.Write("notification", new { session = _id, method });
                return;
            }

            try
            {
                JToken result;
                switch (method)
                {
                    case "initialize":
                        result = new JObject
                        {
                            ["protocolVersion"] = (string)msg["params"]?["protocolVersion"] ?? "2025-06-18",
                            ["capabilities"] = new JObject { ["tools"] = new JObject { ["listChanged"] = false } },
                            ["serverInfo"] = new JObject { ["name"] = "pilot-client", ["version"] = "0.1.0-spike" },
                            ["instructions"] = "Инструменты работают внутри клиента Pilot-ICE от имени вошедшего пользователя. " +
                                               "set_attribute выполняется только после подтверждения пользователем в окне клиента.",
                        };
                        _host.Log.Write("initialize", new { session = _id, client = msg["params"]?["clientInfo"] });
                        break;
                    case "ping":
                        result = new JObject();
                        break;
                    case "tools/list":
                        result = new JObject { ["tools"] = McpTools.Definitions };
                        break;
                    case "tools/call":
                        result = await CallToolAsync(msg["params"] as JObject).ConfigureAwait(false);
                        break;
                    case "spike/thread_probe":
                        result = await ThreadProbe.RunAsync(_host).ConfigureAwait(false);
                        break;
                    case "spike/delete_test_object":
                        result = JToken.FromObject(await _host.Tools.DeleteTestObjectAsync(msg["params"] as JObject ?? new JObject()).ConfigureAwait(false));
                        _host.Log.Write("spike-delete", new { session = _id, result });
                        break;
                    case "spike/create_test_object":
                        result = JToken.FromObject(await _host.Tools.CreateTestObjectAsync(msg["params"] as JObject ?? new JObject()).ConfigureAwait(false));
                        _host.Log.Write("spike-create", new { session = _id, result });
                        break;
                    default:
                        Send(Error(id, -32601, "Method not found: " + method));
                        return;
                }
                Send(new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result });
            }
            catch (Exception ex)
            {
                Send(Error(id, -32603, ex.GetType().Name + ": " + ex.Message));
            }
        }

        private async Task<JToken> CallToolAsync(JObject p)
        {
            var name = (string)p?["name"];
            var args = p?["arguments"] as JObject ?? new JObject();
            var sw = Stopwatch.StartNew();
            string text;
            var isError = false;
            McpTools.CallStats stats = null;
            try
            {
                var outcome = await _host.Tools.CallAsync(name, args).ConfigureAwait(false);
                text = JsonConvert.SerializeObject(outcome.Payload, Formatting.None);
                stats = outcome.Stats;
            }
            catch (ToolException ex)
            {
                text = ex.Message;
                isError = true;
            }
            catch (Exception ex)
            {
                text = "Ошибка клиента Pilot: " + ex.GetType().Name + ": " + ex.Message;
                isError = true;
            }
            sw.Stop();
            _host.Log.Write("tool", new
            {
                session = _id,
                name,
                args,
                ms = sw.ElapsedMilliseconds,
                uiMs = stats?.UiMs,
                waitMs = stats?.WaitMs,
                bytes = Utf8.GetByteCount(text),
                isError,
                error = isError ? text : null,
            });
            var result = new JObject { ["content"] = new JArray(new JObject { ["type"] = "text", ["text"] = text }) };
            if (isError)
                result["isError"] = true;
            return result;
        }

        private static JObject Error(JToken id, int code, string message) =>
            new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JObject { ["code"] = code, ["message"] = message } };

        private void Send(JObject message)
        {
            var line = message.ToString(Formatting.None);
            lock (_writeGate)
            {
                try
                {
                    _writer.WriteLine(line);
                }
                catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                {
                    // Канал закрыт: ответ уже некому отдать.
                }
            }
        }
    }

    internal sealed class ToolException : Exception
    {
        public ToolException(string message) : base(message)
        {
        }
    }
}
