using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Ascon.Pilot.SDK;
using Newtonsoft.Json.Linq;

namespace PilotChatMcp
{
    // Диагностика спайка (не инструмент MCP): какие вызовы SDK только на чтение работают вне UI-потока.
    // Подписки и запись вне UI-потока намеренно не пробуем.
    internal static class ThreadProbe
    {
        public static async Task<JToken> RunAsync(Host host)
        {
            var background = await Task.Run(() => Probe(host)).ConfigureAwait(false);
            var ui = await host.Ui.InvokeAsync(() => Probe(host)).Task.ConfigureAwait(false);
            return JObject.FromObject(new { background, ui });
        }

        private static List<object> Probe(Host host)
        {
            var results = new List<object>();
            Try(results, "Dispatcher.CheckAccess", () => host.Ui.CheckAccess());
            Try(results, "GetCurrentPerson", () => host.Repository.GetCurrentPerson()?.Login);
            Try(results, "GetTypes", () => host.Repository.GetTypes().Count());
            Try(results, "GetRootObject", () => host.Repository.GetRootObject()?.DisplayName);
            Try(results, "GetCachedObject(root)", () => host.Repository.GetCachedObject(new Guid("00000001-0001-0001-0001-000000000001"))?.State.ToString());
            Try(results, "SearchQueryBuilder", () => host.Search?.GetObjectQueryBuilder().Must(ObjectFields.AllText.Be("x")).Build().Item1);
            Try(results, "Tabs.GetActiveTabPageTitle", () => host.Tabs.GetActiveTabPageTitle());
            return results;
        }

        private static void Try(List<object> results, string name, Func<object> call)
        {
            try
            {
                results.Add(new { call = name, ok = true, value = call() });
            }
            catch (Exception ex)
            {
                results.Add(new { call = name, ok = false, error = ex.GetType().Name + ": " + ex.Message });
            }
        }
    }
}
