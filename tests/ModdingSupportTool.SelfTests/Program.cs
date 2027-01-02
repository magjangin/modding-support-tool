using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ModdingSupportTool.Agent;
using ModdingSupportTool.Agent.Mcp;
using ModdingSupportTool.Cli;
using ModdingSupportTool.Core;
using ModdingSupportTool.Core.Detection;
using ModdingSupportTool.Core.Isil;
using ModdingSupportTool.Core.Reference;
using ModdingSupportTool.Models;
using ModdingSupportTool.Services;

namespace ModdingSupportTool.SelfTests;

/// <summary>
/// 게임 없이 확인 가능한 회귀 점검 모음. 각 Check는 한 가지 동작만 확인하고, 실패하면 이유를 출력한다.
/// </summary>
internal static class Program
{
    private static int _passed;
    private static readonly List<string> Failures = new();

    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        string scratch = Path.Combine(Path.GetTempPath(), "mst-selftest-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(scratch);
        try
        {
            TextCutTests();
            CliArgsTests();
            EngineParsingTests();
            IsilTextMatcherTests();
            IsilLocatorTests(Path.Combine(scratch, "isil"));
            IsilNestedTypeTests(Path.Combine(scratch, "isil-nested"));
            ReferenceIndexTests(Path.Combine(scratch, "ref"));
            await AgentInstallerTests(Path.Combine(scratch, "agent"));
            await AgentInstallerSecurityTests();
            await McpServerTests();
            McpArgumentsTests();
            await McpBatchTests();
            ReferenceManifestTests(Path.Combine(scratch, "manifest"));
            await DumpServiceTests(Path.Combine(scratch, "dump"));
            EventSignatureTests(Path.Combine(scratch, "events"));
            ClosurePatchAndConcurrencyTests(Path.Combine(scratch, "closure-ctor"));
        }
        finally
        {
            try { Directory.Delete(scratch, recursive: true); } catch (Exception) { /* 임시 폴더 정리 실패는 무시 */ }
        }

        Console.WriteLine();
        Console.WriteLine($"통과 {_passed}개, 실패 {Failures.Count}개");
        foreach (var f in Failures) Console.WriteLine("  [실패] " + f);
        return Failures.Count == 0 ? 0 : 1;
    }

    private static void Check(string name, bool condition, string? detail = null)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine("  ok  " + name);
        }
        else
        {
            Failures.Add(detail == null ? name : $"{name}: {detail}");
            Console.WriteLine("  FAIL " + name + (detail == null ? "" : " — " + detail));
        }
    }

#pragma warning disable CS0067 // 이벤트는 선언 모양만 본다
    private sealed class EventSample
    {
        public static event Action? Shared;
        private event Action? Hidden;
        public event Action? Open;
    }
#pragma warning restore CS0067

    private static void EventSignatureTests(string output)
    {
        new BuiltinSignatureDumper(new SignatureDumperOptions { TargetAssemblyPath = typeof(EventSample).Assembly.Location, OutputDirectory = output }).Dump();
        string text = string.Concat(Directory.GetFiles(output, "*EventSample*.cs", SearchOption.AllDirectories).Select(File.ReadAllText));
        Check("정적 이벤트는 static으로 적음", text.Contains("public static event Action Shared;"), text);
        Check("비공개 이벤트는 private으로 적음", text.Contains("private event Action Hidden;"), text);
        Check("공개 이벤트는 그대로", text.Contains("public event Action Open;"), text);
    }

    private static void TextCutTests()
    {
        Console.WriteLine("[TextCut]");
        Check("짧으면 그대로", TextCut.Head("abc", 10) == "abc");
        Check("한도에서 자름", TextCut.Head("abcdef", 3) == "abc");
        string emoji = "ab\U0001F600cd"; // a b [high][low] c d
        string cut = TextCut.Head(emoji, 3);
        Check("서로게이트 쌍을 반으로 가르지 않음", cut == "ab", $"'{cut}' ({cut.Length})");
        Check("한도 0이면 자르지 않음", TextCut.Head("abc", 0) == "abc");
    }

    private static void CliArgsTests()
    {
        Console.WriteLine("[CliArgs]");
        var a = CliArgs.Parse(new[] { "MoveNext", "--include-generated", "--ref", @".\Decompiled\MuseDash" });
        Check("--include-generated는 값을 먹지 않음", a.Has("include-generated") && a.Get("ref") == @".\Decompiled\MuseDash",
            $"ref={a.Get("ref")}");
        Check("검색어는 위치 인자 하나", a.Positionals.Count == 1 && a.Positionals[0] == "MoveNext", string.Join("|", a.Positionals));

        var b = CliArgs.Parse(new[] { "Foo", "--ref", "--kind", "method" });
        Check("값 없는 --ref가 다음 옵션을 먹지 않음", b.Get("ref") == null && b.Get("kind") == "method", $"ref={b.Get("ref")}, kind={b.Get("kind")}");

        var c = CliArgs.Parse(new[] { "install", "--project", "--dry-run" });
        Check("--project 뒤의 --dry-run이 폴더로 들어가지 않음", c.Has("project") && c.Get("project") == null && c.Has("dry-run"));

        var d = CliArgs.Parse(new[] { "--limit=5", "-k", "type" });
        Check("--name=value 형식과 짧은 별칭", d.GetInt("limit", 0) == 5 && d.Get("kind") == "type");
    }

    private static void EngineParsingTests()
    {
        Console.WriteLine("[DumpService.TryParseEngine]");
        Check("auto는 null(자동)", DumpService.TryParseEngine("auto", out var e1) && e1 == null);
        Check("빈 값도 자동", DumpService.TryParseEngine("", out var e2) && e2 == null);
        Check("sig 별칭", DumpService.TryParseEngine("SIG", out var e3) && e3 == DumpEngineType.SignatureDumper);
        Check("ilspycmd 별칭", DumpService.TryParseEngine("ilspycmd", out var e4) && e4 == DumpEngineType.IlSpyCmd);
        Check("오타는 거부", !DumpService.TryParseEngine("ilspyy", out _));
    }

    private static void IsilTextMatcherTests()
    {
        Console.WriteLine("[IsilTextMatcher]");
        byte[] hay = Encoding.ASCII.GetBytes("Call Il2CppSystem.Object::ToString ; mov rax");
        Check("대소문자 무시 검색", IsilTextMatcher.ContainsAsciiIgnoreCase(hay, Encoding.ASCII.GetBytes("tostring")));
        Check("없는 단어", !IsilTextMatcher.ContainsAsciiIgnoreCase(hay, Encoding.ASCII.GetBytes("movnext")));
        Check("끝에 걸친 부분 일치는 아님", !IsilTextMatcher.ContainsAsciiIgnoreCase(hay, Encoding.ASCII.GetBytes("raxx")));
    }

    private static void IsilNestedTypeTests(string root)
    {
        Console.WriteLine("[IsilInspector 중첩 타입]");
        // Cpp2IL이 만드는 자리와 이름: <어셈블리>/<네임스페이스 폴더>/<바깥>_NestedType_<안쪽>.txt, < >는 _로 바뀐다.
        WriteType(Path.Combine("Game", "Play"), "Guide_NestedType___c", "<Move>b__0", "Target.Play");
        WriteType(Path.Combine("Game", "Play"), "Guide_NestedType_Bar", "Draw", "Target.Draw");
        WriteType(Path.Combine("Other", "Play"), "Guide_NestedType_Bar", "Draw", "Target.Wrong");
        WriteType("UI", "Scrollbar", "Draw", "Target.Scroll");

        Check("네임스페이스가 있는 람다 타입의 본문 요약",
            IsilInspector.TrySummarizeMethod(root, "Game.Play.Guide.<>c", "<Move>b__0")?.Calls.SequenceEqual(new[] { "Target.Play" }) == true);
        Check("이름이 비슷한 다른 타입으로 새지 않음",
            IsilInspector.TrySummarizeMethod(root, "Game.Play.Guide.Bar", "Draw")?.Calls.SequenceEqual(new[] { "Target.Draw" }) == true);
        var filtered = IsilInspector.Search(root, "Target.Draw", "Game.Play.Guide.Bar");
        Check("네임스페이스 포함 type 필터 검색", !filtered.IsError && filtered.Text.Contains("Target.Draw") && !filtered.Text.Contains("Target.Wrong"), filtered.Text);
        var filteredOwner = IsilInspector.Search(root, "Target.Play", "Game.Play.Guide");
        Check("네임스페이스 포함 소유 타입 필터가 중첩 람다까지 검색", !filteredOwner.IsError && filteredOwner.Text.Contains("Target.Play"), filteredOwner.Text);

        void WriteType(string directory, string name, string method, string call)
        {
            string folder = Path.Combine(root, "Assembly-CSharp", directory);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, name + ".txt"), $"Type: {name}\n\nMethod: System.Void {method}()\n\nISIL:\n\t001 Call {call}, rcx\n");
        }
    }

    private static void IsilLocatorTests(string root)
    {
        Console.WriteLine("[IsilLocator]");
        // 아직 ISIL 덤프를 하지 않은 게임 루트: steam_appid.txt가 있어도 ISIL 폴더로 보면 안 된다.
        string game = Path.Combine(root, "Game");
        Directory.CreateDirectory(Path.Combine(game, "Game_Data", "il2cpp_data"));
        File.WriteAllText(Path.Combine(game, "UnityPlayer.dll"), "");
        File.WriteAllText(Path.Combine(game, "steam_appid.txt"), "774171");
        Check("게임 루트는 ISIL 폴더가 아님", !IsilLocator.LooksLikeIsilDirectory(game, out _));
        Check("덤프가 없으면 안내 메시지", IsilLocator.FindIsilDirectory(game, out var problem) == null && problem != null && problem.Contains("dump-isil"));

        string dump = Path.Combine(game, "IsilDump", "Assembly-CSharp");
        Directory.CreateDirectory(dump);
        File.WriteAllText(Path.Combine(dump, "PlayerController.txt"), "Method: Update\n");
        string? found = IsilLocator.FindIsilDirectory(game, out _);
        Check("게임 루트를 주면 IsilDump를 찾음", found != null && Path.GetFileName(found) == "IsilDump", found);

        // Assembly-CSharp가 없는 덤프(보조 판정)는 계속 인식한다.
        string other = Path.Combine(root, "OtherDump", "GameCode");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "Foo.txt"), "x");
        Check("Assembly-CSharp 없는 덤프도 인식", IsilLocator.LooksLikeIsilDirectory(Path.Combine(root, "OtherDump"), out _));

        // 네임스페이스 하위 폴더에만 .txt가 있는 asmdef 덤프도 인식한다.
        string nestedAsmdef = Path.Combine(root, "NestedDump", "GameCode", "Game", "Core");
        Directory.CreateDirectory(nestedAsmdef);
        File.WriteAllText(Path.Combine(nestedAsmdef, "Bar.txt"), "x");
        Check("네임스페이스 하위 폴더의 asmdef 덤프도 인식", IsilLocator.LooksLikeIsilDirectory(Path.Combine(root, "NestedDump"), out _));
    }

    private static void ReferenceIndexTests(string root)
    {
        Console.WriteLine("[ReferenceIndex]");
        string module = Path.Combine(root, "Assembly-CSharp");
        Directory.CreateDirectory(module);
        File.WriteAllText(Path.Combine(module, "PlayerController.cs"), """
            namespace Game.Core
            {
                public class PlayerController
                {
                    public int Hp;
                    public void TakeDamage(int amount) { }
                    private System.Collections.IEnumerator Respawn() { yield break; }
                    private sealed class <Respawn>d__12 { }
                }
            }
            """);

        var index = ReferenceIndex.Load(root);
        Check("타입 색인", index.FindTypes("PlayerController").Count == 1);
        var hits = index.Search("TakeDamage");
        Check("메서드 검색", hits.Any(h => h.Member?.Name == "TakeDamage"));
        var generated = index.Search("Respawn", SearchScope.All, null, 30, includeGenerated: false, out int skipped);
        Check("컴파일러 생성 타입은 기본 결과에서 빠짐", generated.All(h => !h.Type.IsCompilerGenerated) && skipped >= 0);

        var toolkit = new ModdingToolkit();
        var read = toolkit.ReadType("PlayerController", root, null, includeBodies: false, maxChars: 40);
        Check("read_reference_type 글자 수 한도 안내", !read.IsError && read.Text.Contains("40자에서 잘림"), read.Text[..Math.Min(200, read.Text.Length)]);
    }

    private static async Task AgentInstallerTests(string root)
    {
        Console.WriteLine("[AgentInstaller]");
        string skills = Path.Combine(root, "src", "skills");
        Directory.CreateDirectory(Path.Combine(skills, "demo-skill"));
        File.WriteAllText(Path.Combine(skills, "README.md"), "not a skill");
        File.WriteAllText(Path.Combine(skills, "demo-skill", "SKILL.md"), "---\nname: demo-skill\n---\n");

        var log = new List<string>();
        var files = await AgentInstaller.LoadSkillFilesAsync(Path.Combine(root, "src"), log.Add, CancellationToken.None);
        Check("skills 루트의 README는 스킬로 읽지 않음", files.Keys.SequenceEqual(new[] { "skills/demo-skill/SKILL.md" }), string.Join(",", files.Keys));

        string home = Path.Combine(root, "home");
        Directory.CreateDirectory(home);
        bool ok = await AgentInstaller.InstallAsync(new AgentInstallOptions
        {
            Clients = { AgentClient.Claude },
            UserScope = true,
            Source = Path.Combine(root, "src"),
            HomeDirectory = home,
            RegisterMcp = true
        }, log.Add);
        string installed = Path.Combine(home, ".claude", "skills", "demo-skill");
        Check("테스트 홈에 스킬 설치", ok && File.Exists(Path.Combine(installed, "SKILL.md")) && File.Exists(Path.Combine(installed, AgentInstaller.MarkerFileName)),
            string.Join(" / ", log));
        Check("스킬 폴더 루트에 파일이 흩어지지 않음", !File.Exists(Path.Combine(home, ".claude", "skills", "README.md")));
        var claudeJson = JsonNode.Parse(File.ReadAllText(Path.Combine(home, ".claude.json")));
        Check("MCP 항목 병합", claudeJson?["mcpServers"]?[AppPaths.McpServerName]?["args"]?[0]?.GetValue<string>() == "mcp");
        Check("임시 파일이 남지 않음", Directory.GetFiles(home, "*.mst-tmp").Length == 0);

        bool removed = await AgentInstaller.UninstallAsync(new AgentInstallOptions
        {
            Clients = { AgentClient.Claude },
            UserScope = true,
            HomeDirectory = home,
            RegisterMcp = true
        }, log.Add);
        Check("제거", removed && !Directory.Exists(installed));
    }

    private static async Task McpServerTests()
    {
        Console.WriteLine("[McpServer]");
        string requests = string.Join("\n",
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":7}}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""",
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"search_reference","arguments":{}}}""",
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":42}}""",
            """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"no_such_tool","arguments":{}}}""") + "\n";

        using var input = new MemoryStream(Encoding.UTF8.GetBytes(requests));
        using var output = new MemoryStream();
        using (var server = new McpServer(input, output, TextWriter.Null, new ModdingToolkit()))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await server.RunAsync(timeout.Token);
        }

        var responses = Encoding.UTF8.GetString(output.ToArray())
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => JsonNode.Parse(l)!)
            .Where(n => n["id"] != null)
            .ToDictionary(n => n["id"]!.GetValue<int>());

        Check("응답 5개", responses.Count == 5, $"{responses.Count}개");
        Check("숫자 protocolVersion은 최신으로 협상", responses.TryGetValue(1, out var init) && init["result"]?["protocolVersion"]?.GetValue<string>() == "2025-11-25");
        var tools = responses.TryGetValue(2, out var list) ? list["result"]?["tools"]?.AsArray() : null;
        Check("도구 11개", tools?.Count == 11, $"{tools?.Count}");
        var destructive = tools?.Where(t => t?["annotations"]?["destructiveHint"]?.GetValue<bool>() == true).Select(t => t!["name"]!.GetValue<string>()).OrderBy(n => n).ToList();
        Check("destructiveHint는 쓰기 도구 3개뿐", destructive != null && destructive.SequenceEqual(new[] { "dump_game_isil", "dump_game_reference", "generate_melon_mod_project" }),
            destructive == null ? null : string.Join(",", destructive));
        Check("필수 인자 누락은 isError 결과", responses.TryGetValue(3, out var missing) && missing["result"]?["isError"]?.GetValue<bool>() == true);
        Check("이름이 문자열이 아니면 -32602", responses.TryGetValue(4, out var badName) && badName["error"]?["code"]?.GetValue<int>() == -32602);
        Check("모르는 도구는 -32602", responses.TryGetValue(5, out var unknown) && unknown["error"]?["code"]?.GetValue<int>() == -32602);
    }
    private static async Task<List<JsonNode>> RunMcpAsync(params string[] lines)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(string.Join("\n", lines) + "\n"));
        using var output = new MemoryStream();
        using (var server = new McpServer(input, output, TextWriter.Null, new ModdingToolkit()))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await server.RunAsync(timeout.Token);
        }
        return Encoding.UTF8.GetString(output.ToArray())
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => JsonNode.Parse(l)!)
            .ToList();
    }

    private static async Task McpBatchTests()
    {
        var wrong = await RunMcpAsync(
            """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"search_reference","arguments":{"query":"a","referenceDir":"C:/x"}}}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"search_reference","arguments":{"query":"a","kind":"classes"}}}""",
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"search_reference","arguments":{"query":"a","kind":"Type","namespace":null,"reference_dir":"C:/none"}}}""",
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"search_reference","arguments":"not-an-object"}}""");
        string Text(int id) => wrong.First(n => n["id"]?.GetValue<int>() == id)["result"]!["content"]![0]!["text"]!.GetValue<string>();
        Check("모르는 인자는 무시하지 않고 알림", Text(1).Contains("referenceDir") && Text(1).Contains("reference_dir"), Text(1));
        Check("고를 수 없는 값은 거절", Text(2).Contains("kind") && Text(2).Contains("member"), Text(2));
        Check("대소문자·null은 그대로 받음", Text(3).Contains("C:/none"), Text(3));
        Check("객체가 아닌 arguments는 -32602", wrong.First(n => n["id"]?.GetValue<int>() == 4)["error"]?["code"]?.GetValue<int>() == -32602);

        Console.WriteLine("[McpServer 배치]");
        var empty = await RunMcpAsync("[]");
        Check("빈 배치는 -32600 한 개", empty.Count == 1 && empty[0]["error"]?["code"]?.GetValue<int>() == -32600, $"{empty.Count}개");

        var mixed = await RunMcpAsync("""[1, {"jsonrpc":"2.0","id":6,"method":"ping"}, "x"]""");
        int invalid = mixed.Count(n => n["error"]?["code"]?.GetValue<int>() == -32600);
        Check("객체가 아닌 배치 항목마다 -32600", invalid == 2, $"{invalid}개");
        Check("배치 안의 정상 요청은 응답", mixed.Any(n => n["id"]?.GetValue<int>() == 6 && n["result"] != null));
    }

    private static void ReferenceManifestTests(string root)
    {
        Console.WriteLine("[ReferenceManifest]");
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, ReferenceManifest.FileName);

        File.WriteAllText(path, """{"schema":1,"modules":null}""");
        var loaded = ReferenceManifest.Load(root);
        Check("modules가 null이어도 빈 목록으로 읽음", loaded?.Modules != null && loaded.Modules.Count == 0);

        ReferenceManifest.Record(root, null, UnityBackend.Mono, new ReferenceModule { Name = "Assembly-CSharp", Engine = "ilspycmd", Path = "Assembly-CSharp" });
        Check("modules null 파일에 기록", ReferenceManifest.Load(root)?.Modules.Count == 1);
        Check("임시 파일이 남지 않음", Directory.GetFiles(root, "*.tmp").Length == 0);

        File.WriteAllText(path, "{ 깨진 json");
        ReferenceManifest.Record(root, null, UnityBackend.Mono, new ReferenceModule { Name = "Other", Engine = "ilspycmd", Path = "Other" });
        Check("읽지 못한 파일은 .bak으로 남김", File.Exists(path + ".bak") && File.ReadAllText(path + ".bak") == "{ 깨진 json");
        Check("새 기록은 정상 JSON", ReferenceManifest.Load(root)?.Modules.Count == 1);
    }

    private static async Task DumpServiceTests(string root)
    {
        Console.WriteLine("[DumpService]");
        Check("파일 이름은 허용", DumpService.IsPlainFileName("Assembly-CSharp.dll"));
        Check("상대 경로는 거부", !DumpService.IsPlainFileName(@"..\Other\Evil.dll") && !DumpService.IsPlainFileName("sub/Evil.dll"));
        Check("드라이브 경로는 거부", !DumpService.IsPlainFileName(@"C:\Evil.dll") && !DumpService.IsPlainFileName(".."));

        Directory.CreateDirectory(root);
        string blocker = Path.Combine(root, "not-a-folder");
        File.WriteAllText(blocker, "x");
        var lines = new List<string>();
        var result = await new DumpService().RunDumpAsync(
            new DumpRequest { InputPath = root, OutputDirectory = Path.Combine(blocker, "out") },
            lines.Add, CancellationToken.None);
        Check("출력 폴더를 못 만들면 예외 대신 실패 결과", !result.IsSuccess && lines.Any(l => l.Contains("출력 폴더를 만들 수 없습니다")),
            string.Join(" | ", lines));

        var lines2 = new List<string>();
        await new DumpService().RunDumpAsync(
            new DumpRequest { InputPath = root, OutputDirectory = Path.Combine(root, "out"), TargetAssemblyNames = "A.dll, a.dll, ../B.dll" },
            lines2.Add, CancellationToken.None);
        Check("중복 대상은 한 번만", lines2.Count(l => l.Contains("A.dll", StringComparison.OrdinalIgnoreCase) && l.Contains("[건너뜀]")) == 1, string.Join(" | ", lines2));
        Check("경로가 섞인 대상은 건너뜀", lines2.Any(l => l.Contains("파일 이름만")));
        Check("예약 장치명은 접두사로 회피",
            GameLocator.ToFolderName("CON") == "_CON" &&
            GameLocator.ToFolderName("lpt1.game") == "_lpt1.game" &&
            GameLocator.ToFolderName("CONIN$") == "_CONIN$" &&
            GameLocator.ToFolderName("conout$.dat") == "_conout$.dat");
        Check("끝 점·공백은 제거", GameLocator.ToFolderName("MyGame. . ") == "MyGame" && GameLocator.ToFolderName("...") == "Game");
        Check("IsPlainFileName 예약 장치명·끝 점 거부",
            !DumpService.IsPlainFileName("CON.dll") &&
            !DumpService.IsPlainFileName("CONIN$.dll") &&
            !DumpService.IsPlainFileName("CONOUT$") &&
            !DumpService.IsPlainFileName("foo.dll.") &&
            !DumpService.IsPlainFileName("foo.dll "));
    }

    private static async Task AgentInstallerSecurityTests()
    {
        Console.WriteLine("[AgentInstaller 보안]");
        Check("사설·루프백·링크로컬·IPv4-mapped IPv6 차단",
            AgentInstaller.IsBlockedIpAddress(IPAddress.Loopback) &&
            AgentInstaller.IsBlockedIpAddress(IPAddress.IPv6Loopback) &&
            AgentInstaller.IsBlockedIpAddress(IPAddress.Parse("10.0.0.1")) &&
            AgentInstaller.IsBlockedIpAddress(IPAddress.Parse("172.16.0.1")) &&
            AgentInstaller.IsBlockedIpAddress(IPAddress.Parse("192.168.1.1")) &&
            AgentInstaller.IsBlockedIpAddress(IPAddress.Parse("169.254.169.254")) &&
            AgentInstaller.IsBlockedIpAddress(IPAddress.Parse("100.64.0.1")) &&
            AgentInstaller.IsBlockedIpAddress(IPAddress.Parse("::ffff:127.0.0.1")) &&
            AgentInstaller.IsBlockedIpAddress(IPAddress.Parse("fc00::1")) &&
            AgentInstaller.IsBlockedIpAddress(IPAddress.Parse("fe80::1")));
        Check("공인 IP는 허용",
            !AgentInstaller.IsBlockedIpAddress(IPAddress.Parse("93.184.216.34")) &&
            !AgentInstaller.IsBlockedIpAddress(IPAddress.Parse("2606:2800:220:1:248:1893:25c8:1946")));

        async Task<bool> IsRejected(string url)
        {
            try
            {
                await AgentInstaller.ValidateRemoteUriAsync(new Uri(url), CancellationToken.None);
                return false;
            }
            catch (HttpRequestException)
            {
                return true;
            }
        }

        Check("끝 점 localhost·자격증명·file 스킴·사설 IP URL 거부",
            await IsRejected("https://localhost./skill.md") &&
            await IsRejected("https://user:pass@example.com/skill.md") &&
            await IsRejected("file:///C:/Windows/System32/cmd.exe") &&
            await IsRejected("http://127.0.0.1:8080/skill.md") &&
            await IsRejected("http://169.254.169.254/latest/meta-data/") &&
            await IsRejected("http://[::1]/skill.md"));

        Check("상대 스킬 경로 탈출·예약 장치명 거부",
            AgentInstaller.IsSafeRelativeSkillPath("skills/demo/SKILL.md") &&
            !AgentInstaller.IsSafeRelativeSkillPath("skills/demo/../../evil.md") &&
            !AgentInstaller.IsSafeRelativeSkillPath("skills/demo/CON.md") &&
            !AgentInstaller.IsSafeRelativeSkillPath("skills/demo/CONIN$") &&
            !AgentInstaller.IsSafeRelativeSkillPath("skills/demo/trailing."));
    }

    private static void McpArgumentsTests()
    {
        Console.WriteLine("[McpArguments]");
        var args = new McpArguments(new JsonObject
        {
            ["nan_str"] = "NaN",
            ["inf_str"] = "Infinity",
            ["bad_int"] = "not-a-number",
            ["ok_int"] = "42",
            ["num_ok"] = 12.0
        });
        Check("비수치·Infinity 문자열은 fallback 반환",
            args.Int("nan_str", 7) == 7 &&
            args.Int("inf_str", 7) == 7 &&
            args.Int("bad_int", 7) == 7 &&
            args.Int("ok_int", 7) == 42 &&
            args.Int("num_ok", 7) == 12);

        // JsonValue double NaN/Infinity 방어 확인
        var infNode = JsonValue.Create(double.PositiveInfinity);
        var nanNode = JsonValue.Create(double.NaN);
        var floatArgs = new McpArguments(new JsonObject
        {
            ["inf"] = infNode,
            ["nan"] = nanNode
        });
        Check("double Infinity/NaN은 fallback 반환",
            floatArgs.Int("inf", 9) == 9 && floatArgs.Int("nan", 9) == 9);
    }

    private static void ClosurePatchAndConcurrencyTests(string dummyDir)
    {
        Console.WriteLine("[ClosurePatch & 동시성]");
        var ctorTarget = new ClosureTargetInfo(
            IsMono: false,
            AssemblyName: "Assembly-CSharp",
            OwnerNamespace: "Game",
            OwnerDisplayName: "Foo",
            DeclaringFullName: "Game.Foo",
            DeclaringDisplayName: "Foo",
            NestedTypeName: null,
            OriginalMethodName: ".ctor",
            ParentMethodName: null,
            InteropTypeName: "Il2CppGame.Foo",
            InteropMethodName: ".ctor",
            MissingInInterop: false,
            RenamedInInterop: false,
            ReturnType: "void",
            Parameters: Array.Empty<(string, string, string)>(),
            IsStatic: false,
            IsStateMachine: false,
            StateMachineKind: null,
            Rva: "0x1234",
            IcfSharingCount: 0,
            IcfPeers: Array.Empty<string>(),
            CapturedFields: Array.Empty<(string, string, string?)>(),
            BodySummary: null);

        var ctorPatch = HarmonyPatchGenerator.GenerateForClosure(new[] { ctorTarget }, PatchKind.Postfix);
        Check("Il2Cpp 클로저 .ctor 패치는 MethodType.Constructor 사용",
            ctorPatch.Error == null && ctorPatch.Code != null && ctorPatch.Code.Contains("MethodType.Constructor"),
            ctorPatch.Code ?? ctorPatch.Error);

        Directory.CreateDirectory(dummyDir);
        string srcDll = typeof(EventSample).Assembly.Location;
        File.Copy(srcDll, Path.Combine(dummyDir, Path.GetFileName(srcDll)), overwrite: true);
        string runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        foreach (var dep in new[] { "mscorlib.dll", "System.Private.CoreLib.dll", "System.Runtime.dll" })
        {
            string depPath = Path.Combine(runtimeDir, dep);
            if (File.Exists(depPath)) File.Copy(depPath, Path.Combine(dummyDir, dep), overwrite: true);
        }
        var tasks = Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => ClosureInspector.Use(dummyDir, ci => ci.GetFieldOffsets(nameof(EventSample)))))
            .ToArray();
        Task.WaitAll(tasks);
        Check("ClosureInspector.Use 동시 호출 안전", tasks.All(t => t.IsCompletedSuccessfully));
    }
}
