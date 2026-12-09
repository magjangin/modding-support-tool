using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ModdingSupportTool.Core;
using ModdingSupportTool.Core.Detection;
using ModdingSupportTool.Core.Isil;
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
public sealed class ModdingToolkit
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

        DumpEngineType? forced = (args.Engine ?? "auto").ToLowerInvariant() switch
        {
            "signature" or "signaturedumper" => DumpEngineType.SignatureDumper,
            "ilspy" or "ilspycmd" => DumpEngineType.IlSpyCmd,
            _ => null
        };

        var plan = DumpService.Plan(args.GamePath, forced, ct);
        if (plan.Detection.Backend == UnityBackend.Unknown && forced == null)
        {
            return ToolResult.Fail($"Unity 백엔드를 판별하지 못했습니다: {plan.Detection.Reason}\n{ScopeNotice}");
        }

        string output = string.IsNullOrWhiteSpace(args.OutputDirectory) ? DefaultDumpOutput(plan) : Path.GetFullPath(args.OutputDirectory);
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
            return games.Count > 0 && referenceDirectory == null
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

    public ToolResult Search(string query, string? referenceDirectory, string? kind, string? namespaceFilter, int limit, bool includeGenerated = false)
    {
        if (string.IsNullOrWhiteSpace(query)) return ToolResult.Fail("query가 비어 있습니다.");
        var index = OpenIndex(referenceDirectory, out var error);
        if (index == null) return error!;

        var scope = (kind ?? "all").ToLowerInvariant() switch
        {
            "type" or "types" => SearchScope.Types,
            "member" or "members" => SearchScope.Members,
            "method" or "methods" => SearchScope.Methods,
            "property" or "properties" => SearchScope.Properties,
            "field" or "fields" => SearchScope.Fields,
            _ => SearchScope.All
        };

        int max = Math.Clamp(limit <= 0 ? 30 : limit, 1, 200);
        var hits = index.Search(query, scope, string.IsNullOrWhiteSpace(namespaceFilter) ? null : namespaceFilter, max, includeGenerated, out int skippedGenerated);
        if (hits.Count == 0)
        {
            string extra = skippedGenerated > 0
                ? $"\nℹ 컴파일러 생성 람다·클로저·상태 머신 {skippedGenerated}건은 1차 깔끔한 탐색에서 제외되었습니다. 일반 메서드로 안 잡히면 사용자에게 안내한 뒤 inspect_closures로 전환하거나 include_generated=true로 다시 검색하세요."
                : "";
            return new ToolResult($"'{query}'와 일치하는 선언이 없습니다. (레퍼런스 {index.Root}, 타입 {index.Types.Count:N0}개) 철자나 kind를 바꾸거나 '*'/'?' 와일드카드를 써 보세요.{extra}");
        }

        var sb = new StringBuilder();
        sb.AppendLine($"'{query}' 검색 결과 {hits.Count}건 · 레퍼런스 {index.Root} (경로는 이 폴더 기준)");
        foreach (var hit in hits)
        {
            if (hit.Member == null)
            {
                sb.AppendLine($"[{hit.Type.Kind}] {hit.Type.FullName}  — {hit.Type.Declaration}");
                sb.AppendLine($"    {hit.Type.RelativePath}:{hit.Type.Line} · 멤버 {hit.Type.Members.Count}개");
            }
            else
            {
                sb.AppendLine($"[{hit.Member.Kind.ToString().ToLowerInvariant()}] {hit.Type.FullName}.{hit.Member.Name}  — {hit.Member.Signature}");
                sb.AppendLine($"    {hit.Type.RelativePath}:{hit.Member.Line}");
            }
        }
        if (skippedGenerated > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"ℹ 컴파일러 생성 람다·클로저·상태 머신 {skippedGenerated}건은 1차 깔끔한 탐색에서 제외되었습니다. 일반 메서드로 안 잡히면 사용자에게 안내한 뒤 inspect_closures로 전환하세요.");
        }
        return new ToolResult(sb.ToString().TrimEnd());
    }

    public ToolResult ReadType(string typeName, string? referenceDirectory, string? member, bool includeBodies, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(typeName)) return ToolResult.Fail("type이 비어 있습니다.");
        var index = OpenIndex(referenceDirectory, out var error);
        if (index == null) return error!;

        var type = PickSingleType(index, typeName, out var ambiguity);
        if (type == null) return ambiguity!;

        // 멤버 하나만 읽을 땐 본문을 보는 게 목적이므로 전체 소스(있으면)를 쓴다.
        bool bodies = includeBodies || !string.IsNullOrWhiteSpace(member);
        string path = bodies ? index.GetFullSourcePath(type) : index.GetOutlinePath(type);
        if (!File.Exists(path)) path = index.GetOutlinePath(type);

        var located = ReferenceIndex.LocateTypeNode(type, path);
        if (located is not { } found) return ToolResult.Fail($"파일에서 '{type.FullName}' 선언을 찾지 못했습니다: {path}");

        string code;
        string what;
        if (string.IsNullOrWhiteSpace(member))
        {
            var usings = found.Root.Usings.Select(u => u.ToString().Trim());
            code = string.Join(Environment.NewLine, usings) + (found.Root.Usings.Count > 0 ? Environment.NewLine + Environment.NewLine : "") +
                   (type.Namespace.Length > 0 ? $"namespace {type.Namespace};{Environment.NewLine}{Environment.NewLine}" : "") +
                   Dedent(found.Node.ToFullString());
            what = type.FullName;
        }
        else
        {
            var members = MemberNodes(found.Node, member.Trim(), type.Name).ToList();
            if (members.Count == 0)
            {
                var similar = type.Members.Where(m => m.Name.Contains(member.Trim(), StringComparison.OrdinalIgnoreCase)).Select(m => "  " + m.Signature).Distinct().Take(15).ToList();
                return ToolResult.Fail($"'{type.FullName}'에 '{member}' 멤버가 없습니다." + (similar.Count > 0 ? "\n비슷한 멤버:\n" + string.Join("\n", similar) : ""));
            }
            code = string.Join(Environment.NewLine + Environment.NewLine, members.Select(m => Dedent(m.ToFullString())));
            what = $"{type.FullName}.{member.Trim()} ({members.Count}개 선언)";
        }

        int max = maxChars <= 0 ? 40000 : maxChars;
        bool truncated = code.Length > max;
        if (truncated) code = code[..max];

        var sb = new StringBuilder();
        sb.AppendLine($"{what}");
        sb.AppendLine($"파일: {path}");
        if (!index.HasMethodBodies(type))
        {
            sb.AppendLine("메서드 본문: 없음 (Il2Cpp 더미 어셈블리/시그니처 스켈레톤). 실제 로직은 네이티브 GameAssembly.dll에 있습니다.");
        }
        else if (!bodies)
        {
            sb.AppendLine("메서드 본문 생략 (아웃라인). 특정 메서드 본문은 member를 지정하거나 include_bodies=true로 읽으세요.");
        }
        sb.AppendLine("```csharp");
        sb.AppendLine(code.TrimEnd());
        sb.AppendLine("```");
        if (truncated) sb.AppendLine($"(… {max:N0}자에서 잘림. member로 범위를 좁히거나 max_chars를 늘리세요)");

        string? escalationHint = BuildEscalationHint(index, type, member, code);
        if (escalationHint != null)
        {
            sb.AppendLine();
            sb.AppendLine(escalationHint);
        }
        return new ToolResult(sb.ToString().TrimEnd());
    }

    public ToolResult HarmonyPatch(string typeName, string memberName, string? referenceDirectory, string? kind, string? dummyPath = null)
    {
        if (string.IsNullOrWhiteSpace(typeName) || string.IsNullOrWhiteSpace(memberName)) return ToolResult.Fail("type과 method가 필요합니다.");

        var patchKind = (kind ?? "both").ToLowerInvariant() switch
        {
            "prefix" => PatchKind.Prefix,
            "postfix" => PatchKind.Postfix,
            _ => PatchKind.Both
        };

        // 람다·클로저·코루틴(MoveNext)·로컬 함수 대상이면 ClosureInspector 기반 전용 패치 생성기로 라우팅한다.
        if (LooksLikeClosureTarget(typeName, memberName))
        {
            var closureResult = TryGenerateClosurePatch(typeName, memberName, dummyPath, referenceDirectory, patchKind);
            if (closureResult != null) return closureResult;
        }

        var index = OpenIndex(referenceDirectory, out var error);
        if (index == null) return error!;

        var type = PickSingleType(index, typeName, out var ambiguity);
        if (type == null)
        {
            // 레퍼런스에 없는 Mono 중첩 클로저/람다 등일 수 있으므로 어셈블리에서 한 번 더 시도한다.
            var fallback = TryGenerateClosurePatch(typeName, memberName, dummyPath, referenceDirectory, patchKind);
            return fallback ?? ambiguity!;
        }

        var backend = index.Manifest?.Backend ?? UnityBackend.Unknown;
        var result = HarmonyPatchGenerator.Generate(index, type, memberName, patchKind, backend);
        if (result.Error != null)
        {
            var fallback = TryGenerateClosurePatch(typeName, memberName, dummyPath, referenceDirectory, patchKind);
            return fallback ?? ToolResult.Fail(result.Error);
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Harmony 패치: {type.FullName}.{memberName} ({(backend == UnityBackend.Unknown ? "백엔드 미상" : backend.ToString())})");
        sb.AppendLine("```csharp");
        sb.AppendLine(result.Code!.TrimEnd());
        sb.AppendLine("```");
        foreach (var note in result.Notes) sb.AppendLine("- " + note);

        string? escalationHint = BuildEscalationHint(index, type, memberName, result.Code);
        if (escalationHint != null)
        {
            sb.AppendLine("- " + escalationHint);
        }
        return new ToolResult(sb.ToString().TrimEnd());
    }

    private ToolResult? TryGenerateClosurePatch(string typeName, string memberName, string? dummyPath, string? referenceDirectory, PatchKind patchKind)
    {
        string? refDir = null;
        if (!string.IsNullOrWhiteSpace(referenceDirectory))
        {
            refDir = ResolveReferenceDirectory(referenceDirectory, out _);
        }
        else if (string.IsNullOrWhiteSpace(dummyPath))
        {
            refDir = ResolveReferenceDirectory(null, out _);
        }

        string? source = string.IsNullOrWhiteSpace(dummyPath)
            ? (refDir != null ? ReferenceManifest.Load(refDir)?.GameRoot : null)
            : dummyPath;
        if (string.IsNullOrWhiteSpace(source)) return null;

        string? dummyDir = ClosureInspector.FindDummyDirectory(source, out _);
        if (dummyDir == null) return null;

        refDir ??= FindReferenceForGame(GameLocator.Find(dummyDir)?.Root);
        ReferenceIndex? index = null;
        if (refDir != null)
        {
            try { index = ReferenceIndex.Load(refDir); }
            catch (Exception) { index = null; }
            if (index?.Types.Count == 0) index = null;
        }

        var lookup = BuildInteropLookup(index);
        try
        {
            var (targets, err) = ClosureInspector.Use(dummyDir, ci => ci.ResolveClosureTargets(typeName, memberName, null, lookup));
            if (err != null || targets.Count == 0) return null;

            var result = HarmonyPatchGenerator.GenerateForClosure(targets, patchKind);
            if (result.Error != null) return ToolResult.Fail(result.Error);

            string mode = targets[0].IsMono ? "Mono 람다·클로저" : targets[0].MissingInInterop ? "Il2Cpp NativeHook" : "Il2Cpp 람다·클로저";
            var sb = new StringBuilder();
            sb.AppendLine($"람다·클로저 패치 ({mode}): {targets[0].DeclaringFullName}.{targets[0].OriginalMethodName}");
            sb.AppendLine("```csharp");
            sb.AppendLine(result.Code!.TrimEnd());
            sb.AppendLine("```");
            foreach (var note in result.Notes) sb.AppendLine("- " + note);
            return new ToolResult(sb.ToString().TrimEnd());
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool LooksLikeClosureTarget(string typeName, string memberName) =>
        typeName.Contains('<') ||
        typeName.Contains("__c", StringComparison.OrdinalIgnoreCase) ||
        typeName.Contains("DisplayClass", StringComparison.OrdinalIgnoreCase) ||
        typeName.Contains("_d__", StringComparison.OrdinalIgnoreCase) ||
        memberName.Contains('<') ||
        memberName.Contains("b__", StringComparison.OrdinalIgnoreCase) ||
        memberName.Contains("g__", StringComparison.OrdinalIgnoreCase) ||
        memberName.Contains("_PDM_", StringComparison.OrdinalIgnoreCase) ||
        memberName.Equals("MoveNext", StringComparison.OrdinalIgnoreCase);

    private static string? BuildEscalationHint(ReferenceIndex index, ReferenceType type, string? memberName, string code)
    {
        if (type.IsCompilerGenerated) return null;

        var reasons = new List<string>();
        bool hasAsyncOrCoroutine = false;
        if (!string.IsNullOrWhiteSpace(memberName))
        {
            var matched = type.Members.Where(m => m.Name.Equals(memberName.Trim(), StringComparison.Ordinal)).ToList();
            hasAsyncOrCoroutine = matched.Any(m =>
                m.Signature.Contains("IEnumerator", StringComparison.Ordinal) ||
                m.Signature.Contains("UniTask", StringComparison.Ordinal) ||
                m.Signature.Contains("Task<", StringComparison.Ordinal) ||
                m.Signature.Contains(" Task ", StringComparison.Ordinal) ||
                m.Signature.Contains("ValueTask", StringComparison.Ordinal) ||
                m.Signature.Contains("async ", StringComparison.Ordinal));
            if (hasAsyncOrCoroutine)
            {
                reasons.Add("코루틴/async 반환 메서드(본문은 상태 머신 MoveNext에서 실행)");
            }
            if (code.Contains("=>", StringComparison.Ordinal) && code.Contains('{'))
            {
                reasons.Add("본문에 람다/콜백(=>) 포함");
            }
        }

        int relatedGen = index.CountRelatedGenerated(type, memberName);
        if (relatedGen > 0)
        {
            reasons.Add($"관련 컴파일러 생성 람다·클로저·상태 머신 {relatedGen}건 감지");
        }

        if (reasons.Count == 0) return null;
        string targetArg = string.IsNullOrWhiteSpace(memberName) ? $"\"{type.DisplayName}\"" : $"\"{type.DisplayName}\", \"{memberName.Trim()}\"";
        return $"💡 [람다·클로저 에스컬레이션 힌트] {string.Join(" / ", reasons)}. " +
               $"먼저 일반 메서드 패치를 시도해 보고, 원하는 시점이 안 잡히면 사용자에게 \"일반 메서드만으로는 안 잡혀서 람다/클로저/코루틴 후킹으로 전환하겠습니다\"라고 안내한 뒤 inspect_closures({targetArg})로 분석하세요.";
    }

    private static Func<string, string?, InteropLookup>? BuildInteropLookup(ReferenceIndex? index)
    {
        if (index == null) return null;
        var byDisplay = index.Types.ToLookup(t => ReferenceIndex.StripGenericArguments(t.DisplayName), StringComparer.Ordinal);
        return (display, member) =>
        {
            var hits = byDisplay[display].Take(2).ToList();
            if (hits.Count != 1) return new InteropLookup(null, false);
            var type = hits[0];
            if (member == null) return new InteropLookup(type.FullName, true);
            bool exists = member == ".ctor"
                ? type.Members.Any(m => m.Kind == MemberKind.Constructor)
                : type.Members.Any(m => m.Name == member);
            return new InteropLookup(exists ? $"{type.FullName}.{member}" : null, true);
        };
    }

    // ───────────────────────────── closures ─────────────────────────────

    /// <summary>
    /// 기본 덤프로 훅을 잡다 막혔을 때: DummyDll(MelonLoader cpp2il_out 또는 Il2CppDumper)에서 메서드에 딸린 람다·클로저·코루틴의
    /// RVA, 공유 주소(ICF), 캡처 변수 오프셋, Il2CppInterop 이름을 보여 준다.
    /// </summary>
    public ToolResult Closures(string typeName, string? method, string? dummyPath, string? referenceDirectory, string? assembly, int maxChars, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(typeName)) return ToolResult.Fail("type이 비어 있습니다.");

        // 레퍼런스는 없어도 된다. 있으면 게임 위치(cpp2il_out)와 실제 Interop 이름 확인에 쓴다.
        // 단 다른 게임의 레퍼런스로 이름을 "확인"하면 안 되므로, 명시하지 않았으면 같은 게임 루트의 레퍼런스만 쓴다.
        string? refDir = null;
        if (!string.IsNullOrWhiteSpace(referenceDirectory))
        {
            refDir = ResolveReferenceDirectory(referenceDirectory, out var refProblem);
            if (refDir == null) return ToolResult.Fail(refProblem!);
        }
        else if (string.IsNullOrWhiteSpace(dummyPath))
        {
            refDir = ResolveReferenceDirectory(null, out _);
        }

        string? source = string.IsNullOrWhiteSpace(dummyPath) ? (refDir != null ? ReferenceManifest.Load(refDir)?.GameRoot : null) : dummyPath;
        if (string.IsNullOrWhiteSpace(source))
        {
            return ToolResult.Fail("dummy_path가 필요합니다. 게임 폴더(MelonLoader cpp2il_out을 자동으로 찾음)나 Il2CppDumper의 DummyDll 폴더를 지정하세요.");
        }

        string? dummyDir = ClosureInspector.FindDummyDirectory(source, out var problem);
        if (dummyDir == null) return ToolResult.Fail(problem!);

        refDir ??= FindReferenceForGame(GameLocator.Find(dummyDir)?.Root);
        ReferenceIndex? index = null;
        if (refDir != null)
        {
            try { index = ReferenceIndex.Load(refDir, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { index = null; }
            if (index?.Types.Count == 0) index = null;
        }

        var lookup = BuildInteropLookup(index);

        try
        {
            var report = ClosureInspector.Use(dummyDir, inspector => inspector.Inspect(typeName, method, assembly, lookup, maxChars <= 0 ? 40000 : maxChars, ct));
            return new ToolResult(report.Text, report.IsError);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ToolResult.Fail($"DummyDll을 읽지 못했습니다: {dummyDir}\n{ex.Message}");
        }
    }

    // 마지막 덤프·--ref·환경 변수·기본 출력 폴더의 게임별 레퍼런스 중 reference.json의 게임 루트가 같은 것을 찾는다.
    private string? FindReferenceForGame(string? gameRoot)
    {
        if (string.IsNullOrWhiteSpace(gameRoot)) return null;
        string root = Path.GetFullPath(gameRoot).TrimEnd('\\', '/');

        var candidates = new List<string?> { _lastReferenceDirectory, DefaultReferenceDirectory, Environment.GetEnvironmentVariable(ReferenceEnvironmentVariable), AppPaths.DefaultOutputDirectory };
        if (Directory.Exists(AppPaths.DefaultOutputDirectory)) candidates.AddRange(ListReferenceFolders(AppPaths.DefaultOutputDirectory));

        foreach (var dir in candidates)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
            string? manifestRoot = ReferenceManifest.Load(dir)?.GameRoot;
            if (manifestRoot != null && string.Equals(Path.GetFullPath(manifestRoot).TrimEnd('\\', '/'), root, StringComparison.OrdinalIgnoreCase)) return dir;
        }
        return null;
    }

    public ToolResult ModTemplate(string gamePath, string modName, string? author, string? outputDirectory, bool overwrite)
    {
        if (string.IsNullOrWhiteSpace(gamePath)) return ToolResult.Fail("game_path가 비어 있습니다.");
        if (string.IsNullOrWhiteSpace(modName)) return ToolResult.Fail("mod_name이 비어 있습니다.");

        var game = GameLocator.Find(gamePath);
        if (game == null) return ToolResult.Fail($"게임 루트를 찾지 못했습니다: {gamePath}\n{ScopeNotice}");

        var backend = UnityBackendDetector.Detect(game.Root).Backend;
        var template = MelonModTemplate.Create(game, backend, modName, author);

        var sb = new StringBuilder();
        sb.AppendLine($"MelonLoader 모드 템플릿: {template.ModName} · {game.Name} ({backend})");

        if (!string.IsNullOrWhiteSpace(outputDirectory))
        {
            try
            {
                foreach (var file in MelonModTemplate.WriteTo(template, outputDirectory, overwrite)) sb.AppendLine($"작성: {file}");
            }
            catch (IOException ex)
            {
                return ToolResult.Fail(ex.Message);
            }
        }
        else
        {
            sb.AppendLine($"--- {template.ProjectFileName}");
            sb.AppendLine("```xml");
            sb.AppendLine(template.ProjectXml.TrimEnd());
            sb.AppendLine("```");
            sb.AppendLine($"--- {template.CoreFileName}");
            sb.AppendLine("```csharp");
            sb.AppendLine(template.CoreSource.TrimEnd());
            sb.AppendLine("```");
        }

        foreach (var note in template.Notes) sb.AppendLine("- " + note);
        return new ToolResult(sb.ToString().TrimEnd());
    }

    /// <summary>Cpp2IL을 실행하여 게임 어셈블리 전체의 메서드 본문(ISIL)을 덤프한다.</summary>
    public async Task<ToolResult> DumpIsilAsync(string gamePath, string? outputDir, Action<string>? progress, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(gamePath)) return ToolResult.Fail("game_path가 비어 있습니다.");
        var result = await IsilDumper.RunDumpAsync(gamePath, outputDir, progress, ct);
        if (!result.Success)
        {
            return ToolResult.Fail($"ISIL 덤프 실패:\n{result.Problem}");
        }
        _lastIsilDirectory = result.OutputDirectory;

        var sb = new StringBuilder();
        sb.AppendLine("ISIL 덤프가 완료되었습니다.");
        sb.AppendLine($"- 출력 폴더: {result.OutputDirectory}");
        sb.AppendLine($"- 파일 수: {result.FileCount:N0}개");
        sb.AppendLine($"- 소요 시간: {result.Elapsed.TotalSeconds:F1}초");
        sb.AppendLine();
        sb.AppendLine("다음 도구로 메서드 로직을 조회하거나 검색할 수 있습니다:");
        sb.AppendLine($"- 메서드 본문 조회: `ModdingSupportTool isil <타입> [메서드]` 또는 MCP `inspect_isil_method`");
        sb.AppendLine($"- 텍스트/패턴 검색: `ModdingSupportTool search-isil <검색어>` 또는 MCP `search_isil`");
        return new ToolResult(sb.ToString().TrimEnd());
    }

    /// <summary>특정 타입의 ISIL 디스어셈블리 및 메서드 본문과 필드 오프셋 테이블을 조회한다.</summary>
    public ToolResult InspectIsil(string typeQuery, string? method, string? isilPath, string? dummyPath, int maxChars = 40000)
    {
        if (string.IsNullOrWhiteSpace(typeQuery)) return ToolResult.Fail("type이 비어 있습니다.");
        var report = IsilInspector.Inspect(IsilHint(isilPath), typeQuery, method, dummyPath, maxChars);
        return new ToolResult(report.Text, report.IsError);
    }

    /// <summary>덤프된 ISIL 파일 전체에서 텍스트를 검색한다.</summary>
    public ToolResult SearchIsil(string query, string? isilPath, string? typeFilter, int limit = 30, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return ToolResult.Fail("query가 비어 있습니다.");
        var report = IsilInspector.Search(IsilHint(isilPath), query, typeFilter, limit, ct);
        return new ToolResult(report.Text, report.IsError);
    }

    // ISIL 폴더를 지정하지 않았으면 마지막 ISIL 덤프 → 현재 레퍼런스(reference.json)의 게임 루트 → 작업 폴더 순으로 찾는다.
    // (예전에는 레퍼런스 폴더 자체를 넘겨서, Decompiled/<게임> 아래에 IsilDump가 없으면 게임 폴더를 찾지 못했다)
    private string IsilHint(string? isilPath)
    {
        if (!string.IsNullOrWhiteSpace(isilPath)) return isilPath;
        if (_lastIsilDirectory != null && Directory.Exists(_lastIsilDirectory)) return _lastIsilDirectory;

        string? refDir = ResolveReferenceDirectory(null, out _);
        string? gameRoot = refDir != null ? ReferenceManifest.Load(ReferenceIndex.NormalizeRoot(refDir))?.GameRoot : null;
        if (!string.IsNullOrWhiteSpace(gameRoot) && Directory.Exists(gameRoot)) return gameRoot;

        return refDir ?? Directory.GetCurrentDirectory();
    }

    // ───────────────────────────── helpers ─────────────────────────────

    private static ReferenceType? PickSingleType(ReferenceIndex index, string typeName, out ToolResult? problem)
    {
        problem = null;
        var types = index.FindTypes(typeName);
        if (types.Count == 1) return types[0];

        if (types.Count == 0)
        {
            var similar = index.Search(typeName, SearchScope.Types, null, 10);
            problem = ToolResult.Fail($"'{typeName}' 타입이 없습니다." +
                (similar.Count > 0 ? "\n비슷한 타입:\n" + string.Join("\n", similar.Select(h => "  " + h.Type.FullName)) : ""));
            return null;
        }

        problem = ToolResult.Fail($"'{typeName}'에 해당하는 타입이 {types.Count}개입니다. 전체 이름으로 지정하세요:\n" +
                                  string.Join("\n", types.Take(20).Select(t => $"  {t.FullName}  ({t.Module}/{t.RelativePath})")));
        return null;
    }

    private static IEnumerable<Microsoft.CodeAnalysis.SyntaxNode> MemberNodes(Microsoft.CodeAnalysis.SyntaxNode typeNode, string member, string typeSimpleName)
    {
        bool ctor = member is ".ctor" or "ctor" || member == typeSimpleName;
        foreach (var node in typeNode.ChildNodes())
        {
            switch (node)
            {
                case Microsoft.CodeAnalysis.CSharp.Syntax.ConstructorDeclarationSyntax when ctor:
                    yield return node;
                    break;
                case Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax m when !ctor && m.Identifier.Text == member:
                case Microsoft.CodeAnalysis.CSharp.Syntax.PropertyDeclarationSyntax p when !ctor && p.Identifier.Text == member:
                case Microsoft.CodeAnalysis.CSharp.Syntax.EventDeclarationSyntax e when !ctor && e.Identifier.Text == member:
                    yield return node;
                    break;
                case Microsoft.CodeAnalysis.CSharp.Syntax.BaseFieldDeclarationSyntax f when !ctor && f.Declaration.Variables.Any(v => v.Identifier.Text == member):
                    yield return node;
                    break;
            }
        }
    }

    // 중첩 깊이만큼 들어간 들여쓰기를 걷어내 토큰을 아낀다.
    private static string Dedent(string code)
    {
        var lines = code.Replace("\r\n", "\n").Split('\n');
        int indent = lines.Where(l => l.Trim().Length > 0)
            .Select(l => l.TakeWhile(c => c == ' ' || c == '\t').Count())
            .DefaultIfEmpty(0)
            .Min();
        return string.Join(Environment.NewLine, lines.Select(l => l.Length >= indent ? l[indent..] : l.TrimStart())).Trim('\r', '\n');
    }
}
