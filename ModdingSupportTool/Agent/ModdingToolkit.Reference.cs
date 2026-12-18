using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ModdingSupportTool.Core;
using ModdingSupportTool.Core.Detection;
using ModdingSupportTool.Core.Reference;

namespace ModdingSupportTool.Agent;

public sealed partial class ModdingToolkit
{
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
        if (truncated) code = TextCut.Head(code, max);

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
