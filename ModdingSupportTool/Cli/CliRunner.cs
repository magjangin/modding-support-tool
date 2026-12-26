using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ModdingSupportTool.Agent;
using ModdingSupportTool.Agent.Mcp;
using ModdingSupportTool.Core;
using ModdingSupportTool.Core.Detection;
using ModdingSupportTool.Models;
using ModdingSupportTool.Services;

namespace ModdingSupportTool.Cli;

public static class CliRunner
{
    // 종료 코드: 0 성공, 1 입력/인자 오류, 2 취소, 3 덤프·도구 실패
    private const int Ok = 0, BadInput = 1, Cancelled = 2, Failed = 3;

    private static readonly string[] Commands = { "dump", "outline", "detect", "refs", "search", "type", "patch", "closures", "template", "dump-isil", "isil", "inspect-isil", "search-isil", "mcp", "agent", "help" };

    public static bool IsCommand(string arg) => Commands.Contains(arg, StringComparer.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(string[] args)
    {
        string first = args.Length > 0 ? args[0] : "";

        // 예전 사용법 호환: --outline/-outline <소스> [출력], 그 밖의 플래그나 경로로 시작하면 덤프
        if (first is "--outline" or "-outline") return await RunOutlineAsync(CliArgs.Parse(args.Skip(1)));
        if (first is "--help" or "-h" or "help") { PrintUsage(); return Ok; }
        if (!IsCommand(first))
        {
            // 경로도 옵션도 아닌 단어(예: "serach")는 예전 덤프 형식으로 넘기지 않고 오타로 알려 준다.
            if (LooksLikeMistypedCommand(first))
            {
                string? suggestion = SuggestCommand(first);
                Console.Error.WriteLine($"[오류] 알 수 없는 명령: {first}" + (suggestion != null ? $" — '{suggestion}'을(를) 찾으셨나요?" : ""));
                Console.Error.WriteLine("명령 목록은 'ModdingSupportTool.exe help'로 볼 수 있습니다.");
                return BadInput;
            }
            return await RunDumpAsync(CliArgs.Parse(args), legacy: true);
        }

        var rest = CliArgs.Parse(args.Skip(1));
        if (rest.Has("help")) { PrintUsage(); return Ok; }

        var toolkit = new ModdingToolkit { DefaultReferenceDirectory = rest.Get("ref") };
        switch (first.ToLowerInvariant())
        {
            case "dump": return await RunDumpAsync(rest, legacy: false);
            case "outline": return await RunOutlineAsync(rest);
            case "mcp": return await McpServer.RunStdioAsync(rest.Get("ref"));
            case "agent": return await RunAgentAsync(rest);
            case "detect": return Print(toolkit.Detect(rest.Positional(0) ?? rest.Get("input") ?? ""));
            case "refs": return Print(toolkit.DescribeReference(rest.Positional(0) ?? rest.Get("ref")));
            case "search":
                return Print(toolkit.Search(string.Join(" ", rest.Positionals), rest.Get("ref"), rest.Get("kind"), rest.Get("ns", "namespace"), rest.GetInt("limit", 30), rest.Has("include-generated")));
            case "type":
                return Print(toolkit.ReadType(rest.Positional(0) ?? "", rest.Get("ref"), rest.Get("member"), rest.Has("full"), rest.GetInt("max-chars", 40000)));
            case "patch":
                return Print(toolkit.HarmonyPatch(rest.Positional(0) ?? "", rest.Positional(1) ?? rest.Get("member") ?? "", rest.Get("ref"), rest.Get("kind"), rest.Get("dummy")));
            case "closures":
                return Print(toolkit.Closures(rest.Positional(0) ?? "", rest.Positional(1) ?? rest.Get("method"), rest.Get("dummy"), rest.Get("ref"), rest.Get("assembly"), rest.GetInt("max-chars", 40000)));
            case "template":
                return Print(toolkit.ModTemplate(rest.Positional(0) ?? "", rest.Positional(1) ?? rest.Get("name") ?? "", rest.Get("author"), rest.Get("out", "output"), rest.Has("force") || rest.Has("overwrite")));
            case "dump-isil":
                return await RunDumpIsilAsync(toolkit, rest);
            case "isil":
            case "inspect-isil":
                return Print(toolkit.InspectIsil(
                    rest.Positional(0) ?? rest.Get("type") ?? "",
                    rest.Positional(1) ?? rest.Get("method"),
                    rest.Get("isil", "dir", "path"),
                    rest.Get("dummy"),
                    rest.GetInt("max-chars", 40000)));
            case "search-isil":
                return Print(toolkit.SearchIsil(
                    string.Join(" ", rest.Positionals),
                    rest.Get("isil", "dir", "path"),
                    rest.Get("type", "filter"),
                    rest.GetInt("limit", 30)));
            default:
                PrintUsage();
                return Ok;
        }
    }

    // 예전 덤프 형식은 첫 인자로 경로(또는 옵션)를 받는다. 존재하지 않고 경로 구분자·드라이브 문자도 없는 짧은 단어는 명령 오타로 본다.
    private static bool LooksLikeMistypedCommand(string arg) =>
        arg.Length is > 0 and <= 20 &&
        !arg.StartsWith('-') &&
        arg.IndexOfAny(new[] { '/', '\\', ':', '.' }) < 0 &&
        !File.Exists(arg) && !Directory.Exists(arg);

    private static string? SuggestCommand(string arg)
    {
        string lower = arg.ToLowerInvariant();
        var best = Commands
            .Select(c => (Command: c, Distance: EditDistance(lower, c)))
            .OrderBy(x => x.Distance)
            .First();
        return best.Distance <= Math.Max(1, best.Command.Length / 3) ? best.Command : null;
    }

    private static int EditDistance(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    private static int Print(ToolResult result)
    {
        if (result.IsError) Console.Error.WriteLine(result.Text);
        else Console.WriteLine(result.Text);
        return result.IsError ? Failed : Ok;
    }

    private static void PrintBanner(string title)
    {
        Console.WriteLine("=================================================");
        Console.WriteLine($" Modding Support Tool {AppPaths.Version} - {title}");
        Console.WriteLine("=================================================");
    }

    // ───────────────────────────── dump ─────────────────────────────

    private static async Task<int> RunDumpAsync(CliArgs a, bool legacy)
    {
        PrintBanner("자동 덤프 CLI 모드");

        // 위치 인자: [입력경로] [출력폴더] [타겟DLL목록]
        string inputPath = a.Get("input") ?? a.Positional(0) ?? "";
        string outputPath = a.Get("output", "out") ?? a.Positional(1) ?? AppPaths.DefaultOutputDirectory;
        string targets = a.Get("targets") ?? a.Positional(2) ?? DumpService.DefaultTargets;
        bool generateOutline = !a.Has("no-outline");

        if (string.IsNullOrWhiteSpace(inputPath))
        {
            inputPath = PresetService.ResolveInitialPath();
            if (string.IsNullOrWhiteSpace(inputPath) || !Directory.Exists(inputPath))
            {
                Console.Error.WriteLine("[오류] 입력 경로가 지정되지 않았으며 기본 경로를 찾을 수 없습니다.");
                PrintUsage();
                return BadInput;
            }
        }
        else if (!File.Exists(inputPath) && !Directory.Exists(inputPath))
        {
            Console.Error.WriteLine($"[오류] 지정된 입력 경로가 존재하지 않습니다: {inputPath}");
            PrintUsage();
            return BadInput;
        }

        if (!DumpService.TryParseEngine(a.Get("engine"), out var forced))
        {
            Console.Error.WriteLine($"[오류] 알 수 없는 --engine 값: {a.Get("engine")} ({DumpService.EngineChoices})");
            return BadInput;
        }

        Console.WriteLine($"[입력 경로] {inputPath}");
        Console.WriteLine($"[출력 폴더] {outputPath}");
        Console.WriteLine($"[대상 어셈블리] {targets}");
        Console.WriteLine($"[AI 아웃라인 동시 생성] {(generateOutline ? "활성화" : "비활성화")}");

        Console.WriteLine("\n[1] Unity 엔진 백엔드 자동 판별 중...");
        var plan = DumpService.Plan(inputPath, forced);
        Console.WriteLine($"  -> 판별 결과: {plan.Detection.Backend} ({plan.Detection.Reason})");
        Console.WriteLine(plan.Detection.Backend == UnityBackend.Unknown && forced == null
            ? "  -> 백엔드 미확정: 기본 엔진(SignatureDumper)으로 시도합니다."
            : $"  -> 엔진 선택: {DumpService.EngineDisplayName(plan.Engine)}");
        if (plan.InputPathAdjusted)
        {
            Console.WriteLine($"  -> 추천 어셈블리 폴더로 자동 보정: {plan.InputPath}");
        }

        Console.WriteLine("\n[2] 덤프 작업 시작...");
        var request = new DumpRequest
        {
            Engine = plan.Engine,
            InputPath = plan.InputPath,
            OutputDirectory = outputPath,
            TargetAssemblyNames = targets,
            IlSpyCreateProject = true,
            IlSpyNestedDirectories = true,
            GenerateAiOutline = generateOutline,
            IncludeInteropMembers = a.Has("keep-interop"),
            Backend = plan.Detection.Backend,
            Game = plan.Game
        };

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
            Console.WriteLine("\n[작업 취소 요청됨]");
        };
        Console.CancelKeyPress += onCancel;

        try
        {
            var result = await new DumpService().RunDumpAsync(request, Console.WriteLine, cts.Token);
            if (!result.IsSuccess)
            {
                Console.Error.WriteLine($"\n[실패] 덤프에 실패했습니다. (성공 {result.SucceededCount}개, 실패 {result.FailedCount}개) 위 로그를 확인하세요.");
                return Failed;
            }

            Console.WriteLine("\n[성공] 모든 작업이 성공적으로 완료되었습니다!");
            Console.WriteLine($"결과물 위치: {outputPath}");
            return Ok;
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("\n[작업이 취소되었습니다.]");
            return Cancelled;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"\n[오류 발생] {ex.Message}");
            return Failed;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    // ───────────────────────────── outline ─────────────────────────────

    // 독립 아웃라인 변환: outline <소스폴더> [출력폴더]
    private static async Task<int> RunOutlineAsync(CliArgs a)
    {
        PrintBanner("AI 아웃라인 생성");
        string sourceDir = Path.GetFullPath(a.Positional(0) ?? a.Get("input") ?? AppPaths.DefaultOutputDirectory);
        string outDir = Path.GetFullPath(a.Positional(1) ?? a.Get("output", "out") ?? DumpService.GetOutlineDirectory(sourceDir));

        if (!Directory.Exists(sourceDir))
        {
            Console.Error.WriteLine($"[오류] 대상 폴더가 존재하지 않습니다: {sourceDir}");
            return BadInput;
        }

        Console.WriteLine($"  -> 원본 폴더: {sourceDir}");
        Console.WriteLine($"  -> 아웃라인 폴더: {outDir}");

        try
        {
            var stats = await RoslynOutliner.ProcessDirectoryAsync(sourceDir, outDir, Console.WriteLine, CancellationToken.None);
            Console.WriteLine($"\n[성공] 총 {stats.ProcessedFiles}개 파일 변환 완료! (실패 {stats.FailedFiles}개)");
            Console.WriteLine($"  -> 라인 수: {stats.OriginalLines:N0}줄 -> {stats.OutlineLines:N0}줄 ({stats.LineReductionPercent}% 절감)");
            Console.WriteLine($"  -> 글자 수(토큰 근사): {stats.OriginalChars:N0} -> {stats.OutlineChars:N0} ({stats.CharReductionPercent}% 절감)");
            Console.WriteLine($"  -> 저장 위치: {outDir}");
            return stats.FailedFiles == 0 ? Ok : Failed;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[오류] 아웃라인 생성 실패: {ex.Message}");
            return BadInput;
        }
    }

    // ───────────────────────────── agent ─────────────────────────────

    private static async Task<int> RunAgentAsync(CliArgs a)
    {
        string action = (a.Positional(0) ?? "status").ToLowerInvariant();
        if (!AgentInstaller.TryParseClients(a.Get("client"), out var clients, out var error))
        {
            Console.Error.WriteLine(error);
            return BadInput;
        }

        // --scope가 우선이고, 없으면 --project(폴더 지정 포함)·--project-scope는 프로젝트 범위, --user는 사용자 범위다.
        // 예전에는 --project-scope를 받아 놓고 읽지 않아 사용자 전역에 설치되었다.
        bool wantsProject = a.Has("project") || a.Has("project-scope");
        if (a.Get("scope") == null && wantsProject && a.Has("user"))
        {
            Console.Error.WriteLine("[오류] --user와 --project(--project-scope)를 함께 줄 수 없습니다. --scope user|project 중 하나만 지정하세요.");
            return BadInput;
        }
        string scope = (a.Get("scope") ?? (wantsProject ? "project" : "user")).ToLowerInvariant();
        if (scope is not ("user" or "project"))
        {
            Console.Error.WriteLine($"알 수 없는 범위: {scope} (user | project)");
            return BadInput;
        }

        var options = new AgentInstallOptions
        {
            Clients = clients,
            UserScope = scope == "user",
            ProjectDirectory = a.Get("project"),
            RegisterMcp = !a.Has("no-mcp"),
            Source = a.Get("source"),
            HomeDirectory = a.Get("home"),
            DryRun = a.Has("dry-run"),
            Force = a.Has("force")
        };

        switch (action)
        {
            case "install":
                return await AgentInstaller.InstallAsync(options, Console.WriteLine) ? Ok : Failed;
            case "uninstall":
                return await AgentInstaller.UninstallAsync(options, Console.WriteLine) ? Ok : Failed;
            case "status":
                AgentInstaller.PrintStatus(options, Console.WriteLine);
                return Ok;
            default:
                Console.Error.WriteLine($"알 수 없는 agent 동작: {action} (install | uninstall | status)");
                return BadInput;
        }
    }

    private static async Task<int> RunDumpIsilAsync(ModdingToolkit toolkit, CliArgs args)
    {
        string? game = args.Positional(0) ?? args.Get("input", "game");
        if (string.IsNullOrWhiteSpace(game))
        {
            Console.Error.WriteLine("게임 폴더를 지정하세요: ModdingSupportTool dump-isil <게임경로> [-o 출력폴더]");
            return BadInput;
        }

        string? outDir = args.Positional(1) ?? args.Get("out", "output");

        // Cpp2IL은 큰 게임에서 오래 걸리므로 Ctrl+C로 자식 프로세스까지 정리하며 멈출 수 있게 한다.
        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
            Console.WriteLine("\n[작업 취소 요청됨]");
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            var result = await toolkit.DumpIsilAsync(game, outDir, Console.WriteLine, cts.Token);
            if (cts.IsCancellationRequested) { Console.Error.WriteLine(result.Text); return Cancelled; }
            return Print(result);
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine($"""
Modding Support Tool {AppPaths.Version} — MelonLoader 모드(DLL) 작성용 C# 레퍼런스 생성기 (Unity Mono/Il2Cpp 전용)
※ Unreal Engine 게임은 UE4SS, 네이티브 바이너리는 Ghidra/IDA 등 다른 도구를 쓰세요.

사용법: ModdingSupportTool.exe <명령> [인자] [옵션]   (인자 없이 실행하면 GUI)

덤프
  dump [입력] [출력] [대상DLL목록]      게임/어셈블리를 C# 레퍼런스로 덤프 (예전 형식: [입력] [출력] [대상], -i/-o/-t, --cli)
       --engine auto|signature|ilspy   엔진 강제 선택 (기본: 백엔드에 맞춤)
       --no-outline                    Mono 덤프 시 AI 아웃라인 생략
       --keep-interop                  Il2CppInterop 내부 포인터 멤버도 출력
  outline <소스폴더> [출력폴더]          기존 디컴파일 폴더를 AI 아웃라인으로 변환 (예전 형식: --outline)

에이전트용 레퍼런스 조회 (--ref <덤프폴더>, 생략 시 기본 출력 폴더)
  detect <경로>                         Unity 백엔드·MelonLoader 상태 판별
  refs [덤프폴더]                        레퍼런스 개요 (게임·모듈·네임스페이스)
  search <이름> [--kind type|method|property|field] [--ns 네임스페이스] [--limit N] [--include-generated]
  type <타입> [--member 멤버] [--full]   선언 읽기 (member는 본문 포함, 람다·코루틴 감지 시 에스컬레이션 힌트)
  patch <타입> <메서드> [--kind prefix|postfix|both] [--dummy 폴더]
                                        Harmony 패치 코드 생성 (람다·클로저·코루틴·NativeHook 자동 대응)
  closures <타입> [메서드] [--dummy 게임폴더|DummyDll|Managed] [--assembly 이름]
                                        일반 패치가 안 잡힐 때: 람다·클로저·코루틴 분석 + IL/ISIL 동작 요약 (Mono/Il2Cpp)
  template <게임폴더> <모드이름> [--author 이름] [--out 폴더] [--force]   MelonLoader 모드 프로젝트 생성

ISIL 본문 및 메서드 로직 분석 (Cpp2IL 연계)
  dump-isil <게임폴더> [-o 출력폴더]       Cpp2IL을 실행해 게임 전체 메서드 본문(ISIL) 덤프
  isil <타입> [메서드] [--isil 폴더] [--dummy 폴더] [--max-chars N]
                                        메서드 내부 ISIL/디스어셈블리 및 필드 오프셋 조회
  search-isil <검색어> [--type 타입] [--limit N] [--isil 폴더]
                                        ISIL 덤프 전체에서 호출/필드/문자열 고속 검색
       --isil 생략 시: 마지막 dump-isil 결과 → 레퍼런스(reference.json)의 게임 루트 순으로 찾음

AI 에이전트 연동
  mcp [--ref 덤프폴더]                    MCP 서버(stdio)로 실행 — 에이전트가 직접 띄웁니다
  agent install [--client claude,antigravity,gemini|all] [--scope user|project] [--project 폴더]
                [--source github|<URL>|<폴더>] [--no-mcp] [--dry-run] [--force]
                                        스킬 MD 파일 설치 + MCP 서버 등록
  agent uninstall [같은 옵션]             설치한 스킬·MCP 등록 제거
  agent status                           설치 상태 확인

종료 코드: 0 성공, 1 입력/인자 오류, 2 취소, 3 덤프·도구 실패
""");
    }
}
