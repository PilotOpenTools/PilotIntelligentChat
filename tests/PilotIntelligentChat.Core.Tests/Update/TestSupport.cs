// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Reflection.Metadata.Ecma335;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PilotIntelligentChat.Update.Tests
{
    internal sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "plu-tests-" + Guid.NewGuid().ToString("N"));

        public TempDir() => Directory.CreateDirectory(Path);

        public string Combine(params string[] parts) => System.IO.Path.Combine(new[] { Path }.Concat(parts).ToArray());

        public void Dispose()
        {
            try { Directory.Delete(Path, true); } catch (IOException ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
        }
    }

    internal sealed class NullLog : IUpdateLog
    {
        public List<string> Lines { get; } = new List<string>();
        public void Info(string message) => Lines.Add(message);
        public void Warn(string message, Exception exception = null) => Lines.Add("WARN " + message + (exception != null ? " | " + exception.Message : ""));
    }

    internal sealed class MemoryStore : IUpdateStore
    {
        public bool AutoCheck { get; set; } = true;
        public Version SkippedVersion { get; set; }
        public Version NotifiedVersion { get; set; }
        public DateTime? NextAutoCheckUtc { get; set; }
        public int Failures { get; set; }
    }

    internal sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public List<HttpRequestMessage> Requests { get; } = new List<HttpRequestMessage>();

        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            var response = _respond(request);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }

    internal static class Http
    {
        public static HttpResponseMessage Json(string json, HttpStatusCode code = HttpStatusCode.OK, string etag = null)
        {
            var response = new HttpResponseMessage(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            if (etag != null)
                response.Headers.TryAddWithoutValidation("ETag", etag);
            return response;
        }

        public static HttpResponseMessage Bytes(byte[] data) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };

        public static HttpResponseMessage Redirect(string to, HttpStatusCode code = HttpStatusCode.Found)
        {
            var response = new HttpResponseMessage(code);
            response.Headers.Location = new Uri(to, UriKind.RelativeOrAbsolute);
            return response;
        }
    }

    internal static class TestData
    {
        public const string Repo = "PilotOpenTools/PilotIntelligentChat";

        /// <summary>Ответ GitHub как у настоящего релиза PilotIntelligentChat.</summary>
        public static string ReleaseJson(string tag, byte[] zip = null, string asset = "PilotIntelligentChat.zip", bool prerelease = false,
            bool withDigest = true, string downloadUrl = null, long? size = null, string state = "uploaded", string body = "- что изменилось")
        {
            zip = zip ?? new byte[] { 1, 2, 3 };
            var digest = withDigest ? "\"sha256:" + FileUtil.Sha256Hex(zip) + "\"" : "null";
            downloadUrl = downloadUrl ?? $"https://github.com/{Repo}/releases/download/{tag}/{asset}";
            return "{\"tag_name\":\"" + tag + "\",\"html_url\":\"https://github.com/" + Repo + "/releases/tag/" + tag + "\"," +
                   "\"draft\":false,\"prerelease\":" + (prerelease ? "true" : "false") + ",\"published_at\":\"2026-12-01T10:00:00Z\"," +
                   "\"body\":" + Quote(body) + ",\"assets\":[{\"name\":\"" + asset + "\",\"state\":\"" + state + "\",\"size\":" + (size ?? zip.Length) +
                   ",\"digest\":" + digest + ",\"browser_download_url\":\"" + downloadUrl + "\"}]}";
        }

        private static string Quote(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"";

        public static ReleaseInfo Release(string tag = "2.9.0.0", byte[] zip = null) =>
            ReleaseParser.Parse(ReleaseJson(tag, zip), Repo, "PilotIntelligentChat.zip");

        /// <summary>Настоящий управляемый PilotIntelligentChat.ext2.dll нужной версии (собирается на лету), чтобы архив проходил ту же проверку, что и релиз.</summary>
        public static byte[] ModuleDll(Version version, string product = "PilotIntelligentChat", string assemblyName = "PilotIntelligentChat.ext2")
        {
            // net8.0: создаём минимальную PE-сборку без загрузки кода и без зависимости от компилятора.
            var md = new MetadataBuilder();
            var name = md.GetOrAddString(assemblyName);
            md.AddModule(0, name, md.GetOrAddGuid(Guid.NewGuid()), default, default);
            var assembly = md.AddAssembly(name, version, default, default, 0, AssemblyHashAlgorithm.None);
            md.AddTypeDefinition(TypeAttributes.NotPublic, default, md.GetOrAddString("<Module>"), default,
                MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
            if (product != null)
            {
                var runtime = md.AddAssemblyReference(md.GetOrAddString("System.Runtime"), new Version(8, 0, 0, 0),
                    default, default, 0, default);
                var type = md.AddTypeReference(runtime, md.GetOrAddString("System.Reflection"), md.GetOrAddString("AssemblyProductAttribute"));
                var ctor = md.AddMemberReference(type, md.GetOrAddString(".ctor"),
                    md.GetOrAddBlob(new byte[] { 0x20, 1, 1, 0x0e }));
                var data = new BlobBuilder();
                data.WriteUInt16(1);
                data.WriteSerializedString(product);
                data.WriteUInt16(0);
                md.AddCustomAttribute(assembly, ctor, md.GetOrAddBlob(data));
            }
            var image = new BlobBuilder();
            new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(md), new BlobBuilder()).Serialize(image);
            return image.ToArray();
        }

        public static byte[] Zip(IDictionary<string, byte[]> entries)
        {
            using (var stream = new MemoryStream())
            {
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
                    foreach (var pair in entries)
                        using (var entry = archive.CreateEntry(pair.Key).Open())
                            entry.Write(pair.Value, 0, pair.Value.Length);
                return stream.ToArray();
            }
        }

        /// <summary>Архив релиза: главная сборка нужной версии и пара зависимостей.</summary>
        public static byte[] ModuleZip(Version version, string product = "PilotIntelligentChat", IDictionary<string, byte[]> extra = null)
        {
            var entries = new Dictionary<string, byte[]>
            {
                ["PilotIntelligentChat.ext2.dll"] = ModuleDll(version, product),
                ["Ascon.Pilot.SDK.dll"] = Encoding.UTF8.GetBytes("sdk-" + version),
                ["PilotIntelligentChat.Jint.dll"] = new byte[] { 1 },
                ["PilotIntelligentChat.Acornima.dll"] = new byte[] { 1 },
                ["bridge/nic-bridge.exe"] = new byte[] { 1 },
                ["bridge/nic-bridge.exe.config"] = new byte[] { 1 },
                ["bridge/Newtonsoft.Json.dll"] = new byte[] { 1 },
                ["x64\\SQLite.Interop.dll"] = Encoding.UTF8.GetBytes("native"),
            };
            if (extra != null)
                foreach (var pair in extra)
                    entries[pair.Key] = pair.Value;
            return Zip(entries);
        }
    }

    internal sealed class FakeServer : IServerModules
    {
        public Queue<ServerLookup> Lookups { get; } = new Queue<ServerLookup>();
        public ServerLookup Last { get; private set; }
        public int FindCalls { get; private set; }
        public List<(PackageInfo Package, string Reason)> Uploads { get; } = new List<(PackageInfo, string)>();
        public Action OnUpload { get; set; }
        public string CurrentPersonName { get; set; } = "Иванов И.";

        public Task<ServerLookup> FindAsync(Guid runningFileId, CancellationToken ct)
        {
            FindCalls++;
            if (Lookups.Count > 0)
                Last = Lookups.Dequeue();
            return Task.FromResult(Last);
        }

        public Task<ServerModule> UploadAsync(ServerModule current, PackageInfo package, string reason, CancellationToken ct)
        {
            OnUpload?.Invoke();
            Uploads.Add((package, reason));
            return Task.FromResult(current);
        }
    }

    internal static class Modules
    {
        public static readonly Guid FileId = Guid.Parse("11111111-2222-3333-4444-555555555555");

        public static ServerLookup Found(string version = "2.8.1", bool canEdit = true, string reason = null, bool frozen = false,
            bool removed = false, Guid? fileId = null, string additional = null) =>
            new ServerLookup
            {
                Module = new ServerModule
                {
                    ObjectId = Guid.Parse("427c98e1-c383-49be-8de2-902c7ee9438a"),
                    Name = "PilotIntelligentChat",
                    Additional = additional ?? (version != null ? $"Версия {version} - Размер 3,3 МБ" : ""),
                    DbVersion = version != null && ModuleVersion.TryParse(version, out var v) ? v : null,
                    CurrentFileId = fileId ?? FileId,
                    CurrentFileName = "PilotIntelligentChat.zip",
                    LastReason = reason,
                    CanEdit = canEdit,
                    CannotEditWhy = canEdit ? null : "нет права на изменение",
                    IsFrozen = frozen,
                    IsRemoved = removed,
                    SnapshotCreatedUtc = new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc),
                },
            };
    }
}
