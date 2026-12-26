using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ModdingSupportTool.Core;
using ModdingSupportTool.Core.Detection;
using ModdingSupportTool.Core.Isil;
using ModdingSupportTool.Core.Reference;

namespace ModdingSupportTool.Agent;

public sealed partial class ModdingToolkit
{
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
            if (string.IsNullOrWhiteSpace(manifestRoot)) continue;
            try
            {
                if (string.Equals(Path.GetFullPath(manifestRoot).TrimEnd('\\', '/'), root, StringComparison.OrdinalIgnoreCase)) return dir;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // 손상된 reference.json의 경로는 건너뛴다.
            }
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // 이미 있는 파일, 쓰기 권한 없음, 잘못된 경로 문자 등은 도구 실패로 알려 준다.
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
}
