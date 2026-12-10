using System;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Ascon.Pilot.SDK;
using Newtonsoft.Json;

namespace PilotChatMcp
{
    internal sealed class Host
    {
        // shortcut: путь папки спайка зашит, в продукте плагин сам запускает агента и передаёт имя канала и секрет через env.
        public const string RunDir = @"C:\Users\user\pilot-spike\inclient\run";
        private const int MaxSessions = 4;

        private static readonly object StartGate = new object();
        public static Host Current { get; private set; }

        public readonly IObjectsRepository Repository;
        public readonly ITabServiceProvider Tabs;
        public readonly ISearchService Search;
        public readonly IObjectModifier Modifier;
        public readonly Dispatcher Ui;
        public readonly SelectionState Selection = new SelectionState();
        public readonly CallLog Log;
        public readonly Confirmations Confirmations;
        public readonly McpTools Tools;

        private readonly string _pipeName;
        private readonly byte[] _secret;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private int _sessionCounter;

        // Ограничение спайка: модуль лежит в Development и грузится в любой базе, а проверять его разрешено только на демо-базе.
        public const string AllowedDatabase = "pilot-ice_ru";

        public static void EnsureStarted(IObjectsRepository repository, ITabServiceProvider tabs, ISearchService search, IObjectModifier modifier, IClientInfo clientInfo)
        {
            lock (StartGate)
            {
                if (Current != null)
                    return;
                var host = new Host(repository, tabs, search, modifier);
                Current = host;
                var database = clientInfo?.ConnectionString?.AbsolutePath.Trim('/');
                if (!string.Equals(database, AllowedDatabase, StringComparison.OrdinalIgnoreCase))
                {
                    // Канал не открывается и файл подключения не пишется: агент к этой базе подключиться не может.
                    host.Log.Write("host-disabled", new { database = database ?? "<IClientInfo недоступен>", allowed = AllowedDatabase });
                    return;
                }
                host.Start();
            }
        }

        private Host(IObjectsRepository repository, ITabServiceProvider tabs, ISearchService search, IObjectModifier modifier)
        {
            Repository = repository;
            Tabs = tabs;
            Search = search;
            Modifier = modifier;
            Ui = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
            Directory.CreateDirectory(RunDir);
            Log = new CallLog(Path.Combine(RunDir, "calls.jsonl"), Ui);
            Confirmations = new Confirmations(this);
            Tools = new McpTools(this);
            _pipeName = "pilotchat-mcp-" + Guid.NewGuid().ToString("N");
            _secret = new byte[32];
            using (var rng = RandomNumberGenerator.Create())
                rng.GetBytes(_secret);
        }

        private void Start()
        {
            // Файл подключения нужен только тестовому стенду спайка. В нём нет паролей Pilot: имя канала и одноразовый секрет этого запуска.
            File.WriteAllText(Path.Combine(RunDir, "connection.json"), JsonConvert.SerializeObject(new
            {
                pipe = _pipeName,
                secret = ToHex(_secret),
                pid = System.Diagnostics.Process.GetCurrentProcess().Id,
                started = DateTime.Now.ToString("s"),
            }));
            Ui.ShutdownStarted += (s, e) => Shutdown("Dispatcher.ShutdownStarted");
            new Thread(AcceptLoop) { IsBackground = true, Name = "PilotChatMcp.Accept" }.Start();
            Log.Write("host-started", new { pipe = _pipeName, threadIsUi = Ui.CheckAccess() });
        }

        private void Shutdown(string reason)
        {
            Log.Write("host-stopping", new { reason });
            _stop.Cancel();
            Confirmations.CancelAll("клиент Pilot закрывается");
            try { File.Delete(Path.Combine(RunDir, "connection.json")); } catch (IOException) { /* файл уже удалён */ }
        }

        private void AcceptLoop()
        {
            var security = new PipeSecurity();
            using (var identity = WindowsIdentity.GetCurrent())
                security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));

            while (!_stop.IsCancellationRequested)
            {
                NamedPipeServerStream server = null;
                try
                {
                    server = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, MaxSessions, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous, 65536, 65536, security);
                    server.WaitForConnectionAsync(_stop.Token).GetAwaiter().GetResult();
                    var id = "S" + Interlocked.Increment(ref _sessionCounter);
                    var session = new PipeSession(this, server, id, _secret, _stop.Token);
                    server = null;
                    Task.Run(session.RunAsync);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Log.Write("accept-error", new { error = ex.GetType().Name + ": " + ex.Message });
                    Thread.Sleep(500);
                }
                finally
                {
                    server?.Dispose();
                }
            }
        }

        public void OpenTab()
        {
            Ui.Invoke(() => Tabs.OpenTabPage("PilotChat MCP", new HostView(this), true));
        }

        public static string ToHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes)
                sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        public static bool SecretMatches(byte[] expected, string presentedHex)
        {
            if (presentedHex == null || presentedHex.Length != expected.Length * 2)
                return false;
            var diff = 0;
            for (var i = 0; i < expected.Length; i++)
            {
                if (!byte.TryParse(presentedHex.Substring(i * 2, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
                    return false;
                diff |= b ^ expected[i];
            }
            return diff == 0;
        }
    }

    internal sealed class CallLog
    {
        private readonly string _path;
        private readonly Dispatcher _ui;
        private readonly object _gate = new object();
        public readonly ObservableCollection<string> Lines = new ObservableCollection<string>();

        public CallLog(string path, Dispatcher ui)
        {
            _path = path;
            _ui = ui;
        }

        public void Write(string kind, object data)
        {
            var json = JsonConvert.SerializeObject(new { t = DateTime.Now.ToString("HH:mm:ss.fff"), kind, data });
            lock (_gate)
                File.AppendAllText(_path, json + Environment.NewLine);
            var line = DateTime.Now.ToString("HH:mm:ss") + "  " + kind + "  " + JsonConvert.SerializeObject(data);
            _ui.BeginInvoke(new Action(() =>
            {
                Lines.Insert(0, line.Length > 400 ? line.Substring(0, 400) + "…" : line);
                while (Lines.Count > 300)
                    Lines.RemoveAt(Lines.Count - 1);
            }));
        }
    }
}
