using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using PilotIntelligentChat.Core.Documents;
using PilotIntelligentChat.Core.Pilot;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    [Collection("DocumentReader.PdfReader")] // статическое свойство PdfReader: тесты, которые его меняют, идут по очереди
    public sealed class PilotFileToolsTests : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "pic-files-" + Guid.NewGuid().ToString("N"));
        private readonly Guid _objectA = Guid.NewGuid();
        private readonly Guid _objectB = Guid.NewGuid();

        public PilotFileToolsTests() => Directory.CreateDirectory(_folder);

        public void Dispose()
        {
            if (Directory.Exists(_folder))
                Directory.Delete(_folder, true);
        }

        private (PilotTools tools, FakeGateway gateway, FakeConfirmations confirm) Create(bool files = true, WriteMode mode = WriteMode.ReadWrite, Func<string, bool> groupEnabled = null)
        {
            var gateway = new FakeGateway();
            var confirm = new FakeConfirmations();
            var policy = files ? new FolderPolicy(new[] { new FolderGrant { Path = _folder, Write = true } }) : null;
            return (new PilotTools(gateway, confirm, new WriteModeSwitch(mode), groupEnabled: groupEnabled, filePolicy: () => policy), gateway, confirm);
        }

        private static byte[] Utf8(string text) => new UTF8Encoding(false).GetBytes(text);

        private static byte[] Zip(params (string name, string content)[] entries)
        {
            var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
                foreach (var (name, content) in entries)
                    using (var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)))
                        writer.Write(content);
            return stream.ToArray();
        }

        private static byte[] Docx(params string[] paragraphs) =>
            Zip(("word/document.xml", "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>" +
                                      string.Concat(paragraphs.Select(p => "<w:p><w:r><w:t>" + p + "</w:t></w:r></w:p>")) + "</w:body></w:document>"));

        private static byte[] Pptx(params string[] slides) =>
            Zip(slides.Select((s, i) => ("ppt/slides/slide" + (i + 1) + ".xml",
                "<p:sld xmlns:p=\"p\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><a:p><a:r><a:t>" + s + "</a:t></a:r></a:p></p:sld>")).ToArray());

        private static byte[] Xps(params string[][] pages) =>
            Zip(pages.Select((lines, i) => ("Documents/1/Pages/" + (i + 1) + ".fpage",
                "<FixedPage xmlns=\"http://schemas.microsoft.com/xps/2005/06\">" +
                string.Concat(lines.Select((l, row) => "<Glyphs OriginX=\"" + (row == 0 ? "10" : "10") + "\" OriginY=\"" + (50 + row * 20) + "\" UnicodeString=\"" + l + "\"/>")) +
                "</FixedPage>")).ToArray());

        private static async Task<JObject> Call(PilotTools tools, string name, JObject args, DataSetStore store = null)
        {
            using (DataSetScope.Enter(store ?? new DataSetStore()))
            {
                var result = await tools.CallAsync(name, args, CancellationToken.None);
                Assert.False(result.IsError, result.Text);
                return JObject.Parse(result.Text);
            }
        }

        private static async Task<string> Fail(PilotTools tools, string name, JObject args)
        {
            using (DataSetScope.Enter(new DataSetStore()))
            {
                var result = await tools.CallAsync(name, args, CancellationToken.None);
                Assert.True(result.IsError);
                return result.Text;
            }
        }

        // ---- группа ----

        [Fact]
        public async Task Files_tools_belong_to_the_files_group_and_follow_its_switch()
        {
            var (tools, _, _) = Create(groupEnabled: id => id != PilotToolGroups.Files);

            foreach (var name in new[] { "get_files", "find_duplicates", "doc_text", "doc_search", "load_table", "download_files", "upload_files", "delete_files" })
                Assert.Equal(PilotToolGroups.Files, tools.GroupOf(name));
            Assert.DoesNotContain(tools.ListTools(), t => t.Name == "doc_text");
            var text = await Fail(tools, "doc_text", new JObject { ["id"] = _objectA.ToString() });
            Assert.Contains("выключена", text);
        }

        [Fact]
        public void Only_download_upload_and_delete_are_write_tools()
        {
            var (tools, _, _) = Create(mode: WriteMode.ReadOnly);

            var readable = tools.ListTools().Select(t => t.Name).ToList();
            Assert.Contains("get_files", readable);
            Assert.Contains("doc_search", readable);
            Assert.DoesNotContain("download_files", readable);
            Assert.DoesNotContain("upload_files", readable);
            Assert.DoesNotContain("delete_files", readable);
        }

        // ---- список и дубли ----

        [Fact]
        public async Task Get_files_filters_by_name_mask_and_publishes_a_set()
        {
            var (tools, gateway, _) = Create();
            gateway.AddFile(_objectA, "Раздел АР", "План.pdf", Utf8("a"));
            gateway.AddFile(_objectA, "Раздел АР", "Смета.xlsx", Utf8("b"));
            gateway.AddFile(_objectB, "Раздел КР", "План.PDF", Utf8("c"));
            var store = new DataSetStore();

            var json = await Call(tools, "get_files", new JObject { ["ids"] = new JArray(_objectA.ToString(), _objectB.ToString()), ["name"] = "*.pdf" }, store);

            Assert.Equal(2, store.Get((string)json["set"]).Rows.Count);
            Assert.All(store.Get((string)json["set"]).Rows, row => Assert.EndsWith(".pdf", Cells.Text(row[3]), StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public async Task Get_files_with_versions_shows_current_and_previous_versions_with_reason()
        {
            var (tools, gateway, _) = Create();
            gateway.AddFile(_objectA, "Раздел АР", "План.pdf", Utf8("a"));
            var store = new DataSetStore();

            var json = await Call(tools, "get_files", new JObject { ["id"] = _objectA.ToString(), ["versions"] = true }, store);

            var rows = store.Get((string)json["set"]).Rows;
            Assert.Contains("get_file_versions:1", gateway.Calls);
            Assert.DoesNotContain("get_files:1", gateway.Calls);
            Assert.Contains(rows, r => Cells.Text(r[2]) == "current" && Cells.Text(r[7]) == "План.pdf");
            Assert.Contains(rows, r => Cells.Text(r[2]) == "previous" && Cells.Text(r[5]) == "Обновлено ИИ-чатом" && Cells.Text(r[3]).EndsWith("Z"));
        }

        [Fact]
        public async Task Get_signatures_is_a_read_tool_that_publishes_requests_as_a_set()
        {
            var (tools, gateway, _) = Create(mode: WriteMode.ReadOnly);
            var store = new DataSetStore();

            var json = await Call(tools, "get_signatures", new JObject { ["id"] = _objectA.ToString() }, store);

            Assert.Contains("get_signatures:1", gateway.Calls);
            var row = Assert.Single(store.Get((string)json["set"]).Rows);
            Assert.Equal("Главный инженер", Cells.Text(row[5]));
            Assert.Equal("Утверждающий", Cells.Text(row[6]));
            Assert.Equal(PilotToolGroups.Files, tools.GroupOf("get_signatures"));
        }

        [Fact]
        public async Task Get_files_with_versions_applies_the_name_mask()
        {
            var (tools, gateway, _) = Create();
            gateway.AddFile(_objectA, "Раздел АР", "План.pdf", Utf8("a"));
            var store = new DataSetStore();

            var json = await Call(tools, "get_files", new JObject { ["id"] = _objectA.ToString(), ["versions"] = true, ["name"] = "старый*" }, store);

            var rows = store.Get((string)json["set"]).Rows;
            Assert.Single(rows, r => Cells.Text(r[7]) == "старый.pdf");
            Assert.Single(rows);
        }

        [Fact]
        public async Task Get_files_lists_source_files_of_a_document_with_their_own_object_id()
        {
            var (tools, gateway, _) = Create();
            gateway.AddFile(_objectA, "Раздел АР", "План.pdf", Utf8("a"));
            var child = Guid.NewGuid();
            gateway.AddFile(child, "Раздел АР (исходный файл)", "План.dwg", Utf8("source")).ParentId = _objectA;
            var store = new DataSetStore();

            var json = await Call(tools, "get_files", new JObject { ["id"] = _objectA.ToString() }, store);

            Assert.Equal(new[] { true }, gateway.IncludeSourceCalls.ToArray());
            var rows = store.Get((string)json["set"]).Rows;
            Assert.Equal(2, rows.Count);
            var own = Assert.Single(rows, r => Cells.Text(r[3]) == "План.pdf");
            Assert.Equal("file", Cells.Text(own[7]));
            var source = Assert.Single(rows, r => Cells.Text(r[3]) == "План.dwg");
            Assert.Equal("source", Cells.Text(source[7]));
            Assert.Equal(child.ToString(), Cells.Text(source[0]));
            Assert.Equal(_objectA.ToString(), Cells.Text(source[8]));
        }

        [Fact]
        public async Task Doc_text_reads_a_source_file_through_its_own_object()
        {
            var (tools, gateway, _) = Create();
            var child = Guid.NewGuid();
            gateway.AddFile(child, "Записка (исходный файл)", "записка.txt", Utf8("текст исходника")).ParentId = _objectA;

            var json = await Call(tools, "doc_text", new JObject { ["id"] = _objectA.ToString() });

            Assert.Contains("текст исходника", json.ToString());
            Assert.Equal(new[] { true }, gateway.IncludeSourceCalls.ToArray());
        }

        [Fact]
        public async Task Duplicates_and_delete_by_mask_leave_source_files_alone()
        {
            var (tools, gateway, _) = Create();
            gateway.AddFile(_objectA, "A", "один.txt", Utf8("same"));
            gateway.AddFile(Guid.NewGuid(), "A (исходный файл)", "копия.txt", Utf8("same")).ParentId = _objectA;

            var json = await Call(tools, "find_duplicates", new JObject { ["id"] = _objectA.ToString() });
            await Call(tools, "delete_files", new JObject { ["ids"] = new JArray(_objectA.ToString()), ["name"] = "*" });

            Assert.Contains("Групп дублей: 0", json.ToString());
            Assert.Equal(new[] { false, false }, gateway.IncludeSourceCalls.ToArray());
            Assert.Single(gateway.LastDeleteFiles.Items);
            Assert.Equal(_objectA, gateway.LastDeleteFiles.Items[0].ObjectId);
        }

        [Fact]
        public async Task Delete_by_mask_that_only_matches_a_source_file_says_to_remove_it_in_the_client()
        {
            var (tools, gateway, _) = Create();
            gateway.AddFile(_objectA, "A", "один.txt", Utf8("x"));
            gateway.AddFile(Guid.NewGuid(), "A (исходный файл)", "чертёж.dwg", Utf8("source")).ParentId = _objectA;

            var text = await Fail(tools, "delete_files", new JObject { ["ids"] = new JArray(_objectA.ToString()), ["name"] = "*.dwg" });

            Assert.Contains("исходные файлы", text);
            Assert.Contains("чертёж.dwg", text);
            Assert.Contains("«ФАЙЛЫ»", text);
        }

        [Fact]
        public async Task Find_duplicates_groups_equal_content_and_marks_extra_copies()
        {
            var (tools, gateway, _) = Create();
            gateway.AddFile(_objectA, "A", "один.txt", Utf8("same"));
            gateway.AddFile(_objectB, "B", "копия.txt", Utf8("same"));
            gateway.AddFile(_objectB, "B", "ещё копия.txt", Utf8("same"));
            gateway.AddFile(_objectB, "B", "другой.txt", Utf8("other"));
            var store = new DataSetStore();

            var json = await Call(tools, "find_duplicates", new JObject { ["ids"] = new JArray(_objectA.ToString(), _objectB.ToString()) }, store);

            var rows = store.Get((string)json["set"]).Rows;
            Assert.Equal(3, rows.Count);
            Assert.Equal(1, rows.Count(r => Equals(r[1], true)));
            Assert.Equal(2, rows.Count(r => Equals(r[1], false)));
            Assert.DoesNotContain(rows, r => Cells.Text(r[5]) == "другой.txt");
        }

        [Fact]
        public async Task Find_duplicates_by_name_ignores_case()
        {
            var (tools, gateway, _) = Create();
            gateway.AddFile(_objectA, "A", "Чертёж.dwg", Utf8("1"));
            gateway.AddFile(_objectB, "B", "ЧЕРТЁЖ.DWG", Utf8("2"));
            var store = new DataSetStore();

            var json = await Call(tools, "find_duplicates", new JObject { ["ids"] = new JArray(_objectA.ToString(), _objectB.ToString()), ["by"] = "name" }, store);

            Assert.Equal(2, store.Get((string)json["set"]).Rows.Count);
        }

        // ---- чтение документов ----

        [Fact]
        public async Task Doc_text_reads_plain_text_in_parts_with_a_continue_hint()
        {
            var (tools, gateway, _) = Create();
            gateway.AddFile(_objectA, "A", "заметка.txt", Utf8(new string('я', 1200)));

            var first = await Call(tools, "doc_text", new JObject { ["id"] = _objectA.ToString(), ["maxChars"] = 500 });
            var second = await Call(tools, "doc_text", new JObject { ["id"] = _objectA.ToString(), ["maxChars"] = 500, ["offset"] = 1000 });

            Assert.Equal(500, ((string)first["text"]).Length);
            Assert.Equal(1200, (int)first["chars"]);
            Assert.Equal("Дальше: offset=500", (string)first["next"]);
            Assert.Equal(500, (int)first["nextOffset"]);
            Assert.Equal(JTokenType.Null, second["nextOffset"].Type);
            Assert.Equal(200, ((string)second["text"]).Length);
            Assert.Null(second["next"]);
        }

        [Fact]
        public async Task Doc_text_honours_a_small_maxChars()
        {
            var (tools, gateway, _) = Create();
            gateway.AddFile(_objectA, "A", "заметка.txt", Utf8(new string('я', 1200)));

            var part = await Call(tools, "doc_text", new JObject { ["id"] = _objectA.ToString(), ["maxChars"] = 200 });

            Assert.Equal(200, ((string)part["text"]).Length);
            Assert.Equal("Дальше: offset=200", (string)part["next"]);
        }

        [Fact]
        public async Task Doc_text_reads_docx_and_pptx_slides_and_xps_lines()
        {
            var (tools, gateway, _) = Create();
            gateway.AddFile(_objectA, "A", "записка.docx", Docx("Первый абзац", "Второй абзац"));
            gateway.AddFile(_objectA, "A", "доклад.pptx", Pptx("Слайд один", "Слайд два"));
            gateway.AddFile(_objectA, "A", "лист.xps", Xps(new[] { "Страница", "один" }, new[] { "Страница", "два" }));

            var docx = await Call(tools, "doc_text", new JObject { ["id"] = _objectA.ToString(), ["file"] = "записка" });
            var slide = await Call(tools, "doc_text", new JObject { ["id"] = _objectA.ToString(), ["file"] = "доклад", ["page"] = 2 });
            var xps = await Call(tools, "doc_text", new JObject { ["id"] = _objectA.ToString(), ["file"] = "лист.xps" });

            Assert.Equal("Первый абзац\nВторой абзац", (string)docx["text"]);
            Assert.Equal("Слайд два", (string)slide["text"]);
            Assert.Equal(2, (int)slide["pages"]);
            Assert.Contains("--- страница 2 ---", (string)xps["text"]);
            Assert.Contains("Страница", (string)xps["text"]);
        }

        [Fact]
        public async Task Doc_text_decodes_windows_1251_text()
        {
            var (tools, gateway, _) = Create();
            var cp1251 = new byte[] { 0xCF, 0xF0, 0xE8, 0xE2, 0xE5, 0xF2 };
            gateway.AddFile(_objectA, "A", "старый.txt", cp1251);

            var json = await Call(tools, "doc_text", new JObject { ["id"] = _objectA.ToString() });

            Assert.Equal("Привет", (string)json["text"]);
        }

        [Fact]
        public async Task Doc_text_explains_that_pdf_text_is_not_available_without_a_reader()
        {
            var (tools, gateway, _) = Create();
            gateway.AddFile(_objectA, "A", "скан.pdf", Utf8("%PDF-1.4"));
            DocumentReader.PdfReader = null;

            var text = await Fail(tools, "doc_text", new JObject { ["id"] = _objectA.ToString() });

            Assert.Contains("PDF", text);
        }

        [Fact]
        public async Task Doc_text_refuses_a_file_over_the_limit_and_points_to_download()
        {
            var (tools, gateway, _) = Create();
            gateway.AddFile(_objectA, "A", "огромный.txt", new byte[41 * 1024 * 1024]);

            var text = await Fail(tools, "doc_text", new JObject { ["id"] = _objectA.ToString() });

            Assert.Contains("download_files", text);
        }

        [Fact]
        public async Task Doc_search_finds_text_in_several_documents_with_page_and_snippet()
        {
            var (tools, gateway, _) = Create();
            gateway.AddFile(_objectA, "A", "договор.docx", Docx("Срок действия договора: 12 месяцев", "Стоимость работ согласована"));
            gateway.AddFile(_objectB, "B", "доклад.pptx", Pptx("Введение", "Срок сдачи перенесён на март"));
            gateway.AddFile(_objectB, "B", "архив.zip", new byte[] { 1, 2, 3 });
            var store = new DataSetStore();

            var json = await Call(tools, "doc_search", new JObject { ["ids"] = new JArray(_objectA.ToString(), _objectB.ToString()), ["text"] = "срок" }, store);

            var set = store.Get((string)json["set"]);
            Assert.Equal(2, set.Rows.Count);
            Assert.Contains(set.Rows, r => Cells.Text(r[2]) == "доклад.pptx" && Cells.Text(r[3]) == "2" && Cells.Text(r[4]).Contains("Срок сдачи"));
            Assert.Contains("Пропущено файлов неподдержанных форматов: 1", (string)json["note"] ?? json.ToString());
        }

        [Fact]
        public async Task Load_table_puts_a_spreadsheet_into_a_result_set()
        {
            var (tools, gateway, _) = Create();
            var xlsx = DataFormats.Write(new[] { "Код", "Сумма" }, new System.Collections.Generic.List<object[]> { new object[] { "A-1", 10.5 }, new object[] { "A-2", 20L } }, "xlsx", null);
            gateway.AddFile(_objectA, "A", "смета.xlsx", xlsx);
            var store = new DataSetStore();

            var json = await Call(tools, "load_table", new JObject { ["id"] = _objectA.ToString() }, store);

            var set = store.Get((string)json["set"]);
            Assert.Equal(new[] { "Код", "Сумма" }, set.Columns);
            Assert.Equal(2, set.Rows.Count);
        }

        // ---- скачать ----

        [Fact]
        public async Task Download_is_refused_when_computer_files_are_off()
        {
            var (tools, gateway, confirm) = Create(files: false);
            gateway.AddFile(_objectA, "A", "x.txt", Utf8("x"));

            var text = await Fail(tools, "download_files", new JObject { ["ids"] = new JArray(_objectA.ToString()), ["folder"] = _folder });

            Assert.Contains("Доступ к файлам", text);
            Assert.Empty(confirm.Requests);
        }

        [Fact]
        public async Task Download_asks_once_writes_files_into_object_folders_and_reports_md5()
        {
            var (tools, gateway, confirm) = Create();
            gateway.AddFile(_objectA, "Раздел АР", "план.txt", Utf8("план"));
            gateway.AddFile(_objectB, "Раздел КР", "план.txt", Utf8("другой план"));

            var json = await Call(tools, "download_files", new JObject { ["ids"] = new JArray(_objectA.ToString(), _objectB.ToString()), ["folder"] = Path.Combine(_folder, "out") });

            Assert.Single(confirm.Requests);
            Assert.Equal(2, (int)json["done"]);
            var written = Directory.GetFiles(Path.Combine(_folder, "out"), "*.txt", SearchOption.AllDirectories);
            Assert.Equal(2, written.Length);
            Assert.Contains(written, p => File.ReadAllText(p) == "план" && p.Contains("Раздел АР"));
        }

        [Fact]
        public async Task Download_skips_existing_files_unless_overwrite_is_set()
        {
            var (tools, gateway, confirm) = Create();
            gateway.AddFile(_objectA, "A", "план.txt", Utf8("новый"));
            var args = new JObject { ["ids"] = new JArray(_objectA.ToString()), ["folder"] = _folder, ["layout"] = "flat" };
            File.WriteAllText(Path.Combine(_folder, "план.txt"), "старый");

            var skipped = await Fail(tools, "download_files", args);
            args["overwrite"] = true;
            await Call(tools, "download_files", args);

            Assert.Contains("уже есть", skipped);
            Assert.Equal("новый", File.ReadAllText(Path.Combine(_folder, "план.txt")));
            Assert.Single(confirm.Requests);
        }

        [Fact]
        public async Task Download_dry_run_writes_nothing_and_does_not_ask()
        {
            var (tools, gateway, confirm) = Create();
            gateway.AddFile(_objectA, "A", "план.txt", Utf8("x"));

            var json = await Call(tools, "download_files", new JObject { ["ids"] = new JArray(_objectA.ToString()), ["folder"] = _folder, ["layout"] = "flat", ["dryRun"] = true });

            Assert.True((bool)json["dryRun"]);
            Assert.Empty(confirm.Requests);
            Assert.Empty(Directory.GetFiles(_folder));
        }

        [Fact]
        public async Task Download_flags_a_checksum_mismatch()
        {
            var (tools, gateway, _) = Create();
            gateway.AddFile(_objectA, "A", "план.txt", Utf8("x"));
            gateway.CopiedMd5Override = new string('0', 32);
            var store = new DataSetStore();

            McpToolResult result;
            using (DataSetScope.Enter(store))
                result = await tools.CallAsync("download_files", new JObject { ["ids"] = new JArray(_objectA.ToString()), ["folder"] = _folder, ["layout"] = "flat" }, CancellationToken.None);

            var json = JObject.Parse(result.Text);
            Assert.True(result.IsError);
            Assert.Equal(1, (int)json["failed"]);
            Assert.Equal("md5-mismatch", Cells.Text(store.Get((string)json["report"]["set"]).Rows[0][5]));
        }

        [Fact]
        public async Task Download_outside_the_allowed_folders_is_an_error()
        {
            var (tools, gateway, confirm) = Create();
            gateway.AddFile(_objectA, "A", "x.txt", Utf8("x"));
            var outside = Path.Combine(Path.GetTempPath(), "pic-other-" + Guid.NewGuid().ToString("N"));

            var text = await Fail(tools, "download_files", new JObject { ["ids"] = new JArray(_objectA.ToString()), ["folder"] = outside });

            Assert.NotEmpty(text);
            Assert.Empty(confirm.Requests);
            Assert.False(Directory.Exists(outside));
        }

        [Fact]
        public async Task Download_names_with_forbidden_characters_are_made_safe()
        {
            var (tools, gateway, _) = Create();
            gateway.AddFile(_objectA, "A", "..\\..\\evil:name?.txt", Utf8("x"));
            gateway.AddFile(_objectA, "A", "../up.txt", Utf8("y"));

            await Call(tools, "download_files", new JObject { ["ids"] = new JArray(_objectA.ToString()), ["folder"] = _folder, ["layout"] = "flat" });

            Assert.All(Directory.GetFiles(_folder, "*", SearchOption.AllDirectories), p => Assert.StartsWith(_folder, p));
            Assert.Equal(2, Directory.GetFiles(_folder).Length);
        }

        // ---- загрузить ----

        [Fact]
        public async Task Upload_sends_one_plan_with_file_names_and_sizes()
        {
            var (tools, gateway, confirm) = Create();
            File.WriteAllText(Path.Combine(_folder, "а.txt"), "12345");
            File.WriteAllText(Path.Combine(_folder, "б.txt"), "123");

            await Call(tools, "upload_files", new JObject { ["id"] = _objectA.ToString(), ["files"] = new JArray(Path.Combine(_folder, "а.txt"), Path.Combine(_folder, "б.txt")) });

            Assert.Single(confirm.Requests);
            Assert.Equal(2, gateway.LastUpload.Items.Count);
            Assert.Equal(5, gateway.LastUpload.Items[0].Size);
            Assert.Equal("б.txt", gateway.LastUpload.Items[1].FileName);
            Assert.All(gateway.LastUpload.Items, i => Assert.Equal(_objectA, i.ObjectId));
        }

        [Fact]
        public async Task Upload_as_source_asks_for_source_files_and_defaults_to_the_object_itself()
        {
            var (tools, gateway, _) = Create();
            File.WriteAllText(Path.Combine(_folder, "ч.dwg"), "12");

            await Call(tools, "upload_files", new JObject { ["id"] = _objectA.ToString(), ["files"] = new JArray(Path.Combine(_folder, "ч.dwg")), ["as"] = "source" });
            Assert.True(gateway.LastUpload.AsSource);

            await Call(tools, "upload_files", new JObject { ["id"] = _objectA.ToString(), ["files"] = new JArray(Path.Combine(_folder, "ч.dwg")) });
            Assert.False(gateway.LastUpload.AsSource);

            var wrong = await Fail(tools, "upload_files", new JObject { ["id"] = _objectA.ToString(), ["files"] = new JArray(Path.Combine(_folder, "ч.dwg")), ["as"] = "main" });
            Assert.Contains("file или source", wrong);
        }

        [Fact]
        public async Task Upload_takes_object_and_path_from_set_columns()
        {
            var (tools, gateway, _) = Create();
            File.WriteAllText(Path.Combine(_folder, "один.txt"), "1");
            File.WriteAllText(Path.Combine(_folder, "два.txt"), "22");
            var store = new DataSetStore();
            var set = store.Add(new[] { "id", "path" }, new System.Collections.Generic.List<object[]>
            {
                new object[] { _objectA.ToString(), Path.Combine(_folder, "один.txt") },
                new object[] { _objectB.ToString(), Path.Combine(_folder, "два.txt") },
            }, "пути", out _);

            await Call(tools, "upload_files", new JObject { ["set"] = set.Id, ["addWhenExists"] = true }, store);

            Assert.Equal(new[] { _objectA, _objectB }, gateway.LastUpload.Items.Select(i => i.ObjectId).ToArray());
            Assert.True(gateway.LastUpload.AddWhenExists);
        }

        [Fact]
        public async Task Upload_rejects_missing_and_foreign_paths_before_asking()
        {
            var (tools, gateway, confirm) = Create();
            var foreign = Path.Combine(Path.GetTempPath(), "pic-foreign-" + Guid.NewGuid().ToString("N") + ".txt");

            var missing = await Fail(tools, "upload_files", new JObject { ["id"] = _objectA.ToString(), ["files"] = new JArray(Path.Combine(_folder, "нет.txt")) });
            var outside = await Fail(tools, "upload_files", new JObject { ["id"] = _objectA.ToString(), ["files"] = new JArray(foreign) });

            Assert.Contains("нет", missing);
            Assert.NotEmpty(outside);
            Assert.Empty(confirm.Requests);
            Assert.Null(gateway.LastUpload);
        }

        [Fact]
        public async Task Upload_dry_run_shows_the_card_text_without_asking()
        {
            var (tools, _, confirm) = Create();
            File.WriteAllText(Path.Combine(_folder, "а.txt"), "1");

            var json = await Call(tools, "upload_files", new JObject { ["id"] = _objectA.ToString(), ["files"] = new JArray(Path.Combine(_folder, "а.txt")), ["dryRun"] = true });

            Assert.True((bool)json["dryRun"]);
            Assert.Empty(confirm.Requests);
        }

        // ---- убрать файлы ----

        [Fact]
        public async Task Delete_files_by_file_ids_sends_one_plan_after_one_card()
        {
            var (tools, gateway, confirm) = Create();
            var fileA = Guid.NewGuid();
            var fileB = Guid.NewGuid();

            await Call(tools, "delete_files", new JObject { ["id"] = _objectA.ToString(), ["fileIds"] = new JArray(fileA.ToString(), fileB.ToString(), fileA.ToString()) });

            Assert.Single(confirm.Requests);
            Assert.Equal(new[] { fileA, fileB }, gateway.LastDeleteFiles.Items.Select(i => i.FileId).ToArray());
            Assert.All(gateway.LastDeleteFiles.Items, i => Assert.Equal(_objectA, i.ObjectId));
        }

        [Fact]
        public async Task Delete_files_by_name_mask_takes_matching_files_of_the_objects()
        {
            var (tools, gateway, _) = Create();
            gateway.AddFile(_objectA, "Раздел АР", "План.pdf", Utf8("a"));
            gateway.AddFile(_objectA, "Раздел АР", "Смета.xlsx", Utf8("b"));
            gateway.AddFile(_objectB, "Раздел КР", "План.PDF", Utf8("c"));

            await Call(tools, "delete_files", new JObject { ["ids"] = new JArray(_objectA.ToString(), _objectB.ToString()), ["name"] = "*.pdf" });

            Assert.Equal(2, gateway.LastDeleteFiles.Items.Count);
            Assert.Equal(new[] { _objectA, _objectB }, gateway.LastDeleteFiles.Items.Select(i => i.ObjectId).ToArray());
        }

        [Fact]
        public async Task Delete_files_takes_object_and_file_from_set_rows()
        {
            var (tools, gateway, _) = Create();
            var store = new DataSetStore();
            var fileA = Guid.NewGuid();
            var fileB = Guid.NewGuid();
            var set = store.Add(new[] { "objectId", "fileId", "keep" }, new System.Collections.Generic.List<object[]>
            {
                new object[] { _objectA.ToString(), fileA.ToString(), false },
                new object[] { _objectB.ToString(), fileB.ToString(), false },
                new object[] { _objectB.ToString(), fileB.ToString(), false },
            }, "лишние копии", out _);

            await Call(tools, "delete_files", new JObject { ["set"] = set.Id }, store);

            Assert.Equal(new[] { (_objectA, fileA), (_objectB, fileB) }, gateway.LastDeleteFiles.Items.Select(i => (i.ObjectId, i.FileId)).ToArray());
        }

        [Fact]
        public async Task Delete_files_refuses_unclear_requests_before_asking()
        {
            var (tools, gateway, confirm) = Create();
            gateway.AddFile(_objectA, "Раздел АР", "План.pdf", Utf8("a"));

            var nothing = await Fail(tools, "delete_files", new JObject { ["id"] = _objectA.ToString() });
            var notGuid = await Fail(tools, "delete_files", new JObject { ["id"] = _objectA.ToString(), ["fileIds"] = new JArray("не-guid") });
            var noMatch = await Fail(tools, "delete_files", new JObject { ["ids"] = new JArray(_objectA.ToString()), ["name"] = "*.dwg" });

            Assert.Contains("Не заданы файлы", nothing);
            Assert.Contains("не GUID", notGuid);
            Assert.Contains("*.dwg", noMatch);
            Assert.Empty(confirm.Requests);
            Assert.Null(gateway.LastDeleteFiles);
        }

        [Fact]
        public async Task Delete_files_limits_one_call_and_dry_run_does_not_ask()
        {
            var (tools, gateway, confirm) = Create();
            var many = new JArray(Enumerable.Range(0, 501).Select(_ => (object)Guid.NewGuid().ToString()).ToArray());

            var tooMany = await Fail(tools, "delete_files", new JObject { ["id"] = _objectA.ToString(), ["fileIds"] = many });
            var json = await Call(tools, "delete_files", new JObject { ["id"] = _objectA.ToString(), ["fileIds"] = new JArray(Guid.NewGuid().ToString()), ["dryRun"] = true });

            Assert.Contains("500", tooMany);
            Assert.True((bool)json["dryRun"]);
            Assert.Empty(confirm.Requests);
        }

        // ---- контрольная сумма ----

        [Theory]
        [InlineData("D41D8CD98F00B204E9800998ECF8427E", "d41d8cd98f00b204e9800998ecf8427e", true)]
        [InlineData("d41d8cd9-8f00-b204-e980-0998ecf8427e", "d41d8cd98f00b204e9800998ecf8427e", true)]
        [InlineData("1B2M2Y8AsgTpgAmY7PhCfg==", "d41d8cd98f00b204e9800998ecf8427e", true)]
        [InlineData("00000000000000000000000000000000", "d41d8cd98f00b204e9800998ecf8427e", false)]
        [InlineData("", "d41d8cd98f00b204e9800998ecf8427e", true)]
        [InlineData("непонятный формат", "d41d8cd98f00b204e9800998ecf8427e", true)]
        public void File_hash_comparison_accepts_known_spellings(string reported, string actual, bool same) =>
            Assert.Equal(same, FileHash.Same(reported, actual));
    }
}
