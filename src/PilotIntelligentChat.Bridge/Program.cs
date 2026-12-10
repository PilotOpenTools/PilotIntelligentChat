using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading.Tasks;
using PilotIntelligentChat.Core.Mcp;

namespace PilotIntelligentChat.Bridge
{
    /// <summary>
    /// MCP по stdio для агента-движка; к клиенту Pilot ходит по именованному каналу модуля.
    /// Имя канала и секрет берёт только из переменных окружения PILOT_CHAT_PIPE и PILOT_CHAT_SECRET: логина и пароля Pilot здесь нет.
    /// Если клиент закрыт, мост не падает: агент получает ошибку -32001 с понятным текстом.
    /// </summary>
    internal static class Program
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private static int Main()
        {
            Console.OutputEncoding = Utf8; // stderr попадает в журнал агента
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
                Console.Error.WriteLine("pilot-chat-bridge: канал не найден, клиент Pilot не запущен или модуль PilotIntelligentChat не загружен");
                return 3;
            }

            var pilotReader = new StreamReader(pipe, Utf8);
            var pilotWriter = new StreamWriter(pipe, Utf8) { AutoFlush = true, NewLine = "\n" };
            if (!PipeHandshake.ClientAsync(pilotReader, pilotWriter, secret).GetAwaiter().GetResult())
            {
                Console.Error.WriteLine("pilot-chat-bridge: модуль отклонил секрет сессии");
                return 4;
            }

            var agentOutput = new StreamWriter(Console.OpenStandardOutput(), Utf8) { AutoFlush = true, NewLine = "\n" };
            var agentInput = new StreamReader(Console.OpenStandardInput(), Utf8);
            var relay = new BridgeRelay(agentInput, agentOutput, pilotReader, pilotWriter, line => Console.Error.WriteLine("pilot-chat-bridge: " + line));
            relay.RunAsync().GetAwaiter().GetResult();
            return 0;
        }
    }
}
