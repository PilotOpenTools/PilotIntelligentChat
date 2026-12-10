using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PilotChatMcp.Bridge
{
    // MCP по stdio для агента; к клиенту Pilot ходит по именованному каналу модуля.
    // Имя канала и секрет - только из переменных окружения PILOT_CHAT_PIPE и PILOT_CHAT_SECRET.
    internal static class Program
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private const string ClosedMessage = "Клиент Pilot закрыт или модуль PilotChat MCP выгружен: данные Pilot недоступны. Откройте клиент и начните новый чат.";

        private static readonly object StdoutGate = new object();
        private static readonly ConcurrentDictionary<string, JToken> Pending = new ConcurrentDictionary<string, JToken>();
        private static StreamWriter _stdout;
        private static volatile bool _connected;

        private static int Main()
        {
            Console.OutputEncoding = Utf8; // сообщения в stderr для журнала агента
            var pipeName = Environment.GetEnvironmentVariable("PILOT_CHAT_PIPE");
            var secret = Environment.GetEnvironmentVariable("PILOT_CHAT_SECRET");
            if (string.IsNullOrEmpty(pipeName) || string.IsNullOrEmpty(secret))
            {
                Console.Error.WriteLine("pilot-chat-bridge: не заданы PILOT_CHAT_PIPE и PILOT_CHAT_SECRET");
                return 2;
            }

            var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                pipe.Connect(3000);
            }
            catch (TimeoutException)
            {
                Console.Error.WriteLine("pilot-chat-bridge: канал не найден, клиент Pilot не запущен или модуль не загружен");
                return 3;
            }

            var pipeReader = new StreamReader(pipe, Utf8);
            var pipeWriter = new StreamWriter(pipe, Utf8) { AutoFlush = true, NewLine = "\n" };
            pipeWriter.WriteLine(JsonConvert.SerializeObject(new { secret }));
            var ack = pipeReader.ReadLine();
            if (ack == null || (bool?)JObject.Parse(ack)["ok"] != true)
            {
                Console.Error.WriteLine("pilot-chat-bridge: модуль отклонил секрет");
                return 4;
            }
            _connected = true;

            _stdout = new StreamWriter(Console.OpenStandardOutput(), Utf8) { AutoFlush = true, NewLine = "\n" };
            var stdin = new StreamReader(Console.OpenStandardInput(), Utf8);

            new Thread(() => PumpFromPipe(pipeReader)) { IsBackground = true, Name = "pipe->stdout" }.Start();

            string line;
            while ((line = stdin.ReadLine()) != null)
            {
                if (line.Length == 0)
                    continue;
                JObject msg;
                try
                {
                    msg = JObject.Parse(line);
                }
                catch (JsonException)
                {
                    continue;
                }

                var id = msg["id"];
                var isRequest = id != null && msg["method"] != null;
                if (_connected)
                {
                    if (isRequest)
                        Pending[Key(id)] = id;
                    try
                    {
                        pipeWriter.WriteLine(line);
                        continue;
                    }
                    catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                    {
                        OnPipeLost();
                        continue; // ответ на этот запрос уже отправил OnPipeLost
                    }
                }
                if (isRequest)
                    WriteError(id);
            }
            return 0;
        }

        private static void PumpFromPipe(StreamReader reader)
        {
            try
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    try
                    {
                        var id = JObject.Parse(line)["id"];
                        if (id != null)
                            Pending.TryRemove(Key(id), out _);
                    }
                    catch (JsonException)
                    {
                        // Не JSON - всё равно отдаём агенту как есть.
                    }
                    lock (StdoutGate)
                        _stdout.WriteLine(line);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
            {
            }
            OnPipeLost();
        }

        // Канал закрыт: на висящие запросы отвечаем ошибкой, дальше на каждый запрос - та же ошибка. Процесс не завершаем,
        // чтобы агент получил понятное сообщение, а не «MCP-сервер упал».
        private static void OnPipeLost()
        {
            if (!_connected)
                return;
            _connected = false;
            Console.Error.WriteLine("pilot-chat-bridge: канал к клиенту Pilot закрыт");
            foreach (var key in Pending.Keys)
            {
                if (Pending.TryRemove(key, out var id))
                    WriteError(id);
            }
        }

        private static void WriteError(JToken id)
        {
            var error = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["error"] = new JObject { ["code"] = -32001, ["message"] = ClosedMessage },
            };
            lock (StdoutGate)
                _stdout.WriteLine(error.ToString(Formatting.None));
        }

        private static string Key(JToken id) => id.Type + ":" + id;
    }
}
