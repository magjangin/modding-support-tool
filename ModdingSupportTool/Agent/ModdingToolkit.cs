using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ModdingSupportTool.Core;
using ModdingSupportTool.Core.Detection;
using ModdingSupportTool.Core.Reference;
using ModdingSupportTool.Models;
using ModdingSupportTool.Services;

namespace ModdingSupportTool.Agent;

public sealed record ToolResult(string Text, bool IsError = false)
{
    public static ToolResult Fail(string text) => new(text, true);
}

public sealed class DumpArguments
{
    public string GamePath { get; set; } = string.Empty;
    public string? OutputDirectory { get; set; }
    public string? Targets { get; set; }
    public string? Engine { get; set; } // auto | signature | ilspy
    public bool IncludeInteropMembers { get; set; }
    public bool Outline { get; set; } = true;
}

/// <summary>
/// 에이전트용 기능 모음. MCP 서버의 도구와 CLI 하위 명령이 같은 구현을 쓴다.
/// 이 도구의 범위는 "Unity(Mono/Il2Cpp) 게임에 MelonLoader로 주입할 모드 DLL을 만들 때 참고할 C# 레퍼런스"다.
/// </summary>
public sealed partial class ModdingToolkit
{
    public const string ScopeNotice =
        "이 도구는 Unity(Mono/Il2Cpp) 게임에서 MelonLoader로 주입할 모드 DLL을 만들 때 참고할 C# 레퍼런스를 만듭니다. " +
        "Il2Cpp 메서드 본문(로직)은 dump-isil/isil/search-isil(Cpp2IL ISIL)로 읽을 수 있습니다. " +
        "Unreal Engine 게임은 UE4SS, 네이티브 완전 디컴파일(C 의사코드)은 Ghidra/IDA 같은 다른 도구를 쓰세요.";

    private const string ReferenceEnvironmentVariable = "MST_REFERENCE_DIR";

    private readonly DumpService _dumpService = new();
    private string? _lastReferenceDirectory;
    private string? _lastIsilDirectory;

    /// <summary>mcp --ref 로 지정한 기본 레퍼런스 폴더</summary>
    public string? DefaultReferenceDirectory { get; set; }

    // ───────────────────────────── detect ─────────────────────────────

    public ToolResult Detect(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return ToolResult.Fail("path가 비어 있습니다.");
        if (!File.Exists(path) && !Directory.Exists(path)) return ToolResult.Fail($"경로가 없습니다: {path}");

        var plan = DumpService.Plan(path);
        var sb = new StringBuilder();
        sb.AppendLine($"경로: {path}");
        sb.AppendLine($"Unity 백엔드: {plan.Detection.Backend} ({plan.Detection.Reason})");

        if (plan.Game != null)
        {
            sb.AppendLine($"게임: {plan.Game.Name} · 루트 {plan.Game.Root}" + (plan.Game.Company != null ? $" · 회사 {plan.Game.Company}" : ""));
            string? ml = plan.Game.MelonLoaderDirectory;
            sb.AppendLine(ml != null ? $"MelonLoader: 설치됨 ({ml})" : "MelonLoader: 설치되지 않음 → 모드를 로드하려면 먼저 설치해야 합니다.");
            if (plan.Detection.Backend == UnityBackend.Il2Cpp)
            {
                bool hasAssemblies = ml != null && Directory.Exists(Path.Combine(ml, "Il2CppAssemblies"));
                sb.AppendLine(hasAssemblies
                    ? "Il2CppAssemblies: 있음 (덤프 가능)"
                    : "Il2CppAssemblies: 없음 → MelonLoader 설치 후 게임을 한 번 실행해야 생성됩니다. 그 전엔 덤프할 수 없습니다.");
            }
        }

        if (plan.Detection.Backend == UnityBackend.Unknown)
        {
            string? other = GuessOtherEngine(plan.Game?.Root ?? (Directory.Exists(path) ? path : Path.GetDirectoryName(path)));
            sb.AppendLine(other ?? "Unity 게임 마커를 찾지 못했습니다.");
            sb.AppendLine();
            sb.AppendLine(ScopeNotice);
            return new ToolResult(sb.ToString().TrimEnd());
        }

        sb.AppendLine($"덤프 입력: {plan.InputPath}" + (plan.InputPathAdjusted ? " (자동 보정됨)" : ""));
        sb.AppendLine($"덤프 엔진: {DumpService.EngineDisplayName(plan.Engine)}" +
                      (plan.Engine == DumpEngineType.IlSpyCmd ? " → 메서드 본문까지 포함 + AI 아웃라인" : " → 시그니처 스켈레톤 (Il2Cpp는 메서드 본문 없음)"));
        sb.AppendLine($"기본 출력 폴더: {DefaultDumpOutput(plan)}");
        return new ToolResult(sb.ToString().TrimEnd());
    }

    private static string? GuessOtherEngine(string? dir)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;
        try
        {
            // 큰 폴더를 통째로 뒤지지 않도록 Unreal 패키지 구조(<Project>/Content/Paks, <Project>/Binaries/Win64)만 1단계 확인한다.
            bool unreal = Directory.Exists(Path.Combine(dir, "Engine")) ||
                          Directory.EnumerateDirectories(dir).Any(d =>
                              Directory.Exists(Path.Combine(d, "Content", "Paks")) || Directory.Exists(Path.Combine(d, "Binaries", "Win64")));
            if (unreal) return "Unreal Engine 게임으로 보입니다 → 이 도구 대신 UE4SS(Lua/C++ 모드, 헤더 덤프)를 쓰세요.";
            if (Directory.EnumerateFiles(dir, "*.pck", SearchOption.TopDirectoryOnly).Any()) return "Godot 게임으로 보입니다 → 이 도구의 대상이 아닙니다.";
        }
        catch (Exception)
        {
            // 접근할 수 없는 폴더는 추측하지 않는다.
        }
        return null;
    }

    // ───────────────────────────── dump ─────────────────────────────

    public async Task<ToolResult> DumpAsync(DumpArguments args, Action<string>? progress, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(args.GamePath)) return ToolResult.Fail("game_path가 비어 있습니다.");
        if (!File.Exists(args.GamePath) && !Directory.Exists(args.GamePath)) return ToolResult.Fail($"경로가 없습니다: {args.GamePath}");

        if (!DumpService.TryParseEngine(args.Engine, out var forced))
        {
            return ToolResult.Fail($"알 수 없는 engine: {args.Engine} ({DumpService.EngineChoices})");
        }

        var plan = DumpService.Plan(args.GamePath, forced, ct);
        if (plan.Detection.Backend == UnityBackend.Unknown && forced == null)
        {
            return ToolResult.Fail($"Unity 백엔드를 판별하지 못했습니다: {plan.Detection.Reason}\n{ScopeNotice}");
        }

        string output;
        if (string.IsNullOrWhiteSpace(args.OutputDirectory))
        {
            output = DefaultDumpOutput(plan);
        }
        else
        {
            try { output = Path.GetFullPath(args.OutputDirectory); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return ToolResult.Fail($"output_dir 경로 형식이 잘못되었습니다: {args.OutputDirectory} ({ex.Message})");
            }
        }
        var tail = new Queue<string>();
        void Log(string line)
        {
            lock (tail)
            {
                tail.Enqueue(line);
                while (tail.Count > 25) tail.Dequeue();
            }
            progress?.Invoke(line);
        }

        var request = new DumpRequest
        {
            Engine = plan.Engine,
            InputPath = plan.InputPath,
            OutputDirectory = output,
            TargetAssemblyNames = string.IsNullOrWhiteSpace(args.Targets) ? DumpService.DefaultTargets : args.Targets!,
            GenerateAiOutline = args.Outline,
            IncludeInteropMembers = args.IncludeInteropMembers,
            Backend = plan.Detection.Backend,
            Game = plan.Game,
            CaptureWrittenSources = true
        };

        var result = await _dumpService.RunDumpAsync(request, Log, ct);
        if (!result.IsSuccess)
        {
            return ToolResult.Fail($"덤프 실패 (성공 {result.SucceededCount}, 실패 {result.FailedCount}). 마지막 로그:\n{string.Join("\n", tail)}");
        }

        _lastReferenceDirectory = output;
        ReferenceIndex.Invalidate(output);
        var index = ReferenceIndex.Load(output, ct, result.WrittenSources);

        var sb = new StringBuilder();
        sb.AppendLine($"덤프 완료: {plan.Game?.Name ?? Path.GetFileName(args.GamePath)} ({plan.Detection.Backend}, {DumpService.EngineDisplayName(plan.Engine)})");
        sb.AppendLine($"레퍼런스 폴더: {output}");
        foreach (var module in result.Modules)
        {
            sb.AppendLine($"- {module.Name}: 파일 {module.FileCount:N0}개 → {module.OutputPath}" + (module.OutlinePath != null ? $" (아웃라인: {module.OutlinePath})" : ""));
        }
        sb.AppendLine($"색인: 타입 {index.Types.Count:N0}개 · 멤버 {index.MemberCount:N0}개 ({index.BuildTime.TotalMilliseconds:N0}ms)");
        sb.AppendLine("이제 search_reference / read_reference_type / generate_harmony_patch 로 필요한 선언만 찾아 쓰세요. (이 폴더가 이후 호출의 기본 레퍼런스가 됩니다)");
        return new ToolResult(sb.ToString().TrimEnd());
    }

    private static string DefaultDumpOutput(DumpPlan plan)
    {
        // 에이전트 모드는 게임마다 하위 폴더를 쓴다. (여러 게임 레퍼런스가 서로 덮어쓰지 않게)
        string name = plan.Game?.Name ?? Path.GetFileName(plan.OriginalInputPath.TrimEnd('\\', '/'));
        return Path.Combine(AppPaths.DefaultOutputDirectory, GameLocator.ToFolderName(name));
    }

    // ───────────────────────────── reference ─────────────────────────────

    private ReferenceIndex? OpenIndex(string? explicitDirectory, out ToolResult? error, CancellationToken ct = default)
    {
        error = null;
        string? dir = ResolveReferenceDirectory(explicitDirectory, out string? problem);
        if (dir == null)
        {
            error = ToolResult.Fail(problem ?? "레퍼런스 폴더를 찾지 못했습니다.");
            return null;
        }

        try
        {
            var index = ReferenceIndex.Load(dir, ct);
            if (index.Types.Count == 0)
            {
                error = ToolResult.Fail($"레퍼런스 폴더에 C# 선언이 없습니다: {index.Root}\n먼저 dump_game_reference로 게임을 덤프하세요.");
                return null;
            }
            return index;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = ToolResult.Fail($"레퍼런스를 읽지 못했습니다: {ex.Message}");
            return null;
        }
    }

    public string? ResolveReferenceDirectory(string? explicitDirectory, out string? problem)
    {
        problem = null;
        if (!string.IsNullOrWhiteSpace(explicitDirectory))
        {
            if (Directory.Exists(explicitDirectory)) return explicitDirectory;
            problem = $"reference_dir가 없습니다: {explicitDirectory}";
            return null;
        }

        foreach (var candidate in new[] { _lastReferenceDirectory, DefaultReferenceDirectory, Environment.GetEnvironmentVariable(ReferenceEnvironmentVariable) })
        {
            if (!string.IsNullOrWhiteSpace(candidate) && Directory.Exists(candidate)) return candidate;
        }

        string root = AppPaths.DefaultOutputDirectory;
        if (!Directory.Exists(root))
        {
            problem = $"레퍼런스가 아직 없습니다. 먼저 dump_game_reference로 게임을 덤프하세요. (기본 출력 폴더: {root})";
            return null;
        }
        if (File.Exists(Path.Combine(root, ReferenceManifest.FileName))) return root;

        var games = ListReferenceFolders(root);
        if (games.Count == 1) return games[0];
        if (games.Count > 1)
        {
            problem = "레퍼런스가 여러 개입니다. reference_dir로 하나를 지정하세요:\n" + string.Join("\n", games.Select(g => "  " + g));
            return null;
        }

        // reference.json이 없던 예전 덤프(Decompiled/Assembly-CSharp 등)도 그대로 쓸 수 있다.
        return Directory.EnumerateDirectories(root).Any() ? root : null;
    }

    private static List<string> ListReferenceFolders(string root) =>
        Directory.EnumerateDirectories(root)
            .Where(d => File.Exists(Path.Combine(d, ReferenceManifest.FileName)))
            .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public ToolResult DescribeReference(string? referenceDirectory)
    {
        var index = OpenIndex(referenceDirectory, out var error);
        if (index == null)
        {
            // 하위에 게임별 레퍼런스가 있으면 목록이라도 보여준다.
            string root = AppPaths.DefaultOutputDirectory;
            var games = Directory.Exists(root) ? ListReferenceFolders(root) : new List<string>();
            return games.Count > 0 && string.IsNullOrWhiteSpace(referenceDirectory)
                ? new ToolResult("게임별 레퍼런스 목록 (reference_dir로 지정):\n" + string.Join("\n", games.Select(g => $"  {g}  ({ReferenceManifest.Load(g)?.Backend})")))
                : error!;
        }

        var sb = new StringBuilder();
        var manifest = index.Manifest;
        sb.AppendLine($"레퍼런스: {index.Root}" + (index.OutlineRoot != null ? $"  (아웃라인: {index.OutlineRoot})" : ""));
        if (manifest != null)
        {
            sb.AppendLine($"게임: {manifest.GameName ?? "?"} · 백엔드 {manifest.Backend} · 갱신 {manifest.UpdatedAt:yyyy-MM-dd HH:mm}");
            if (manifest.GameRoot != null) sb.AppendLine($"게임 루트: {manifest.GameRoot}");
            foreach (var m in manifest.Modules)
            {
                sb.AppendLine($"- 모듈 {m.Name}: {m.Engine}, 파일 {m.Files:N0}개, 메서드 본문 {(m.HasMethodBodies ? "있음" : "없음")}" +
                              (m.OmittedInteropMembers is > 0 ? $", Il2CppInterop 내부 멤버 {m.OmittedInteropMembers:N0}개 생략" : ""));
            }
        }
        sb.AppendLine($"색인: 타입 {index.Types.Count:N0}개 · 멤버 {index.MemberCount:N0}개 ({index.BuildTime.TotalMilliseconds:N0}ms)");
        sb.AppendLine();
        sb.AppendLine("네임스페이스 (타입 수 상위 40):");
        foreach (var group in index.Types.GroupBy(t => (t.Module, t.Namespace)).OrderByDescending(g => g.Count()).Take(40))
        {
            sb.AppendLine($"  {group.Count(),5}  {group.Key.Module} / {(group.Key.Namespace.Length > 0 ? group.Key.Namespace : "(전역)")}");
        }
        return new ToolResult(sb.ToString().TrimEnd());
    }
}
