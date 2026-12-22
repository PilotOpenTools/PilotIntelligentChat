// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace PilotIntelligentChat.Update
{
    /// <summary>
    /// Редиректы GET-запросов к GitHub вручную: файл релиза github.com отдаёт через перенаправление на хранилище,
    /// но не дальше github.com и *.githubusercontent.com по https и не больше трёх переходов. Внутренний обработчик
    /// должен быть создан с <c>AllowAutoRedirect = false</c>.
    /// </summary>
    internal sealed class RedirectGuardHandler : DelegatingHandler
    {
        public const int MaxHops = 3;

        public RedirectGuardHandler(HttpMessageHandler inner) : base(inner)
        {
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (request.Method != HttpMethod.Get)
                return response;

            for (var hop = 0; IsRedirect(response.StatusCode); hop++)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (location == null)
                    throw new HttpRequestException("GitHub ответил перенаправлением без адреса.");
                if (hop >= MaxHops)
                    throw new HttpRequestException("GitHub перенаправляет слишком много раз.");

                var target = location.IsAbsoluteUri ? location : new Uri(request.RequestUri, location);
                if (!ReleaseParser.IsAllowedRedirect(target))
                    throw new HttpRequestException($"GitHub перенаправил на неразрешённый адрес {target.Host}.");

                var next = new HttpRequestMessage(HttpMethod.Get, target);
                foreach (var accept in request.Headers.Accept)
                    next.Headers.Accept.Add(accept);
                foreach (var agent in request.Headers.UserAgent)
                    next.Headers.UserAgent.Add(agent);
                request = next;
                response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }

            return response;
        }

        private static bool IsRedirect(HttpStatusCode code) =>
            code == HttpStatusCode.MovedPermanently || code == HttpStatusCode.Found || code == HttpStatusCode.SeeOther ||
            code == HttpStatusCode.TemporaryRedirect || (int)code == 308;
    }
}
