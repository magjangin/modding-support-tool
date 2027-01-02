using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using ModdingSupportTool.Core.Reference;

namespace ModdingSupportTool.Core.Isil;

public sealed record IsilMethodInfo(
    string Signature,
    string MethodName,
    int StartLine,
    int EndLine,
    string Body);

/// <summary>ISIL 조회 결과. IsError면 CLI 종료 코드·MCP isError로 실패를 알린다.</summary>
public sealed record IsilReport(string Text, bool IsError = false);

public static class IsilInspector
{
    private const string MethodMarker = "Method: ";
    private const string NestedTypeMarker = "_NestedType_";
    private const int MethodListPreview = 30;
    private const int MaxSearchLimit = 500;
    private static readonly SearchValues<char> InvalidQuickFileNameChars = SearchValues.Create(
        Path.GetInvalidFileNameChars().Concat(new[] { '.' }).Distinct().ToArray());

    /// <summary>
    /// ISIL 덤프 폴더에서 타입 하나 또는 특정 메서드의 본문(ISIL + Disassembly)을 읽고,
    /// 더미 어셈블리가 있으면 필드 오프셋 테이블도 함께 붙여서 돌려준다.
    /// </summary>
    public static IsilReport Inspect(
        string isilHint,
        string typeQuery,
        string? methodName = null,
        string? dummyHint = null,
        int maxChars = 40000)
    {
        string? isilDir = IsilLocator.FindIsilDirectory(isilHint, out var isilProblem);
        if (isilDir == null) return new IsilReport(isilProblem ?? "ISIL 덤프 폴더를 찾지 못했습니다.", true);
        if (string.IsNullOrWhiteSpace(typeQuery)) return new IsilReport("type이 비어 있습니다.", true);

        string cleanQuery = CleanTypeName(typeQuery);
        string? file = FindTypeFile(isilDir, cleanQuery);
        if (file == null)
        {
            return new IsilReport($"'{typeQuery}'에 해당하는 ISIL 덤프 파일(*.txt)을 찾지 못했습니다. ({isilDir})\n" +
                                  "- 단순 이름이나 중첩 클래스 이름(Outer.Inner 또는 Outer_NestedType_Inner)을 확인하세요.\n" +
                                  "- ISIL 덤프가 최신인지 확인하세요: `ModdingSupportTool dump-isil <게임경로>`", true);
        }

        string? trimmedMethod = string.IsNullOrWhiteSpace(methodName) ? null : methodName.Trim();
        var methods = ParseMethods(file, trimmedMethod);

        var sb = new StringBuilder();
        sb.AppendLine($"# ISIL: {Path.GetFileNameWithoutExtension(file)}");
        sb.AppendLine($"파일: {file}");
        sb.AppendLine();

        // 1. 더미 어셈블리(cpp2il_out)에서 필드 오프셋 조회 시도
        TryAppendFieldOffsets(sb, dummyHint ?? isilHint, cleanQuery);

        // 2. 메서드 본문 출력 또는 메서드 목록 출력
        bool found = true;
        if (trimmedMethod != null)
        {
            found = AppendMethodBodies(sb, methods, trimmedMethod);
        }
        else
        {
            sb.AppendLine($"총 {methods.Count}개 메서드가 정의되어 있습니다. 상세 본문(ISIL)을 보려면 method 인자를 지정하세요:");
            sb.AppendLine();
            foreach (var m in methods) sb.AppendLine($"  • {m.Signature}");
        }

        return new IsilReport(Truncate(sb.ToString(), maxChars, "method 인자로 특정 메서드만 조회하세요"), !found);
    }

    private static bool AppendMethodBodies(StringBuilder sb, List<IsilMethodInfo> methods, string target)
    {
        // 이름이 정확히 같은 메서드가 있으면 그것만 보여 준다. ("Start"가 StartGame·Restart까지 끌고 오지 않게)
        var matches = methods.Where(m => m.MethodName.Equals(target, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0)
        {
            matches = methods.Where(m => m.Signature.Contains(target, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        if (matches.Count == 0)
        {
            sb.AppendLine($"[!] '{target}' 메서드를 찾지 못했습니다.");
            sb.AppendLine($"정의된 메서드 목록 ({methods.Count}개):");
            foreach (var m in methods.Take(MethodListPreview)) sb.AppendLine($"  - {m.Signature} (L{m.StartLine})");
            if (methods.Count > MethodListPreview) sb.AppendLine($"  ... 외 {methods.Count - MethodListPreview}개");
            return false;
        }

        const string rule = "────────────────────────────────────────────────────────────────";
        foreach (var m in matches)
        {
            sb.AppendLine(rule);
            sb.AppendLine($"Method: {m.Signature} (L{m.StartLine}~L{m.EndLine})");
            sb.AppendLine(rule);
            sb.AppendLine(m.Body.TrimEnd());
            sb.AppendLine();
        }
        return true;
    }

    /// <summary>
    /// ISIL 덤프 파일들 전체에서 지정한 텍스트를 대소문자 구분 없이 검색한다.
    /// 결과는 항상 같은 순서(게임 코드 → 기타 어셈블리, 파일 경로 → 줄 번호)로 나온다.
    /// type 필터가 없으면 UnityEngine*·mscorlib은 건너뛴다.
    /// </summary>
    public static IsilReport Search(
        string isilHint,
        string query,
        string? typeFilter = null,
        int limit = 30,
        CancellationToken ct = default)
    {
        string? isilDir = IsilLocator.FindIsilDirectory(isilHint, out var isilProblem);
        if (isilDir == null) return new IsilReport(isilProblem ?? "ISIL 덤프 폴더를 찾지 못했습니다.", true);
        if (string.IsNullOrWhiteSpace(query)) return new IsilReport("검색어를 입력하세요.", true);

        string q = query.Trim();
        int max = Math.Clamp(limit <= 0 ? 30 : limit, 1, MaxSearchLimit);
        var index = IsilFileIndex.Get(isilDir);

        IEnumerable<IsilFile> files;
        if (string.IsNullOrWhiteSpace(typeFilter))
        {
            files = index.Files.Where(f => !f.IsEngineLibrary);
        }
        else
        {
            string clean = CleanTypeName(typeFilter);
            string nested = clean.Replace(".", NestedTypeMarker);
            if (clean.Contains('.'))
            {
                string sanitized = clean.Replace('<', '_').Replace('>', '_').Replace('|', '_');
                var candidates = BuildQualifiedFilterCandidates(sanitized);
                files = index.Files.Where(f => MatchesQualifiedFilter(f, candidates, nested));
            }
            else
            {
                files = index.Files.Where(f => f.FileName.Contains(clean, StringComparison.OrdinalIgnoreCase) ||
                                               f.FileName.Contains(nested, StringComparison.OrdinalIgnoreCase));
            }
        }

        // 순서를 지키는 병렬 검색: 예전에는 병렬 스레드가 먼저 끝난 순서대로 limit개를 잘라서 실행할 때마다 결과가 달랐다.
        // limit+1개까지 모아서 더 있는지만 판단한다.
        var matcher = new IsilTextMatcher(q);
        var hits = Partitioner.Create(files.ToList(), loadBalance: true)
            .AsParallel()
            .AsOrdered()
            .WithCancellation(ct)
            .SelectMany(f => SearchFile(f, matcher, max + 1))
            .Take(max + 1)
            .ToList();

        bool more = hits.Count > max;
        if (more) hits.RemoveRange(max, hits.Count - max);

        var sb = new StringBuilder();
        sb.AppendLine($"# ISIL 검색 결과: '{q}' ({hits.Count}건{(more ? "+" : "")})");
        sb.AppendLine($"폴더: {isilDir}");
        sb.AppendLine();

        if (hits.Count == 0)
        {
            sb.AppendLine("일치하는 결과가 없습니다." + (typeFilter == null ? " (UnityEngine*·mscorlib은 type 필터를 줄 때만 검색합니다)" : ""));
            return new IsilReport(sb.ToString().TrimEnd());
        }

        foreach (var h in hits)
        {
            sb.AppendLine($"{h.File}:{h.Line}  [{h.Method}]");
            sb.AppendLine($"  {h.Text}");
        }

        if (more)
        {
            sb.AppendLine();
            sb.AppendLine($"... 결과가 더 있습니다. 상위 {max}건만 표시했습니다. type 인자로 범위를 좁히거나 limit을 늘리세요.");
        }

        return new IsilReport(sb.ToString().TrimEnd());
    }

    private readonly record struct SearchHit(string File, string Method, int Line, string Text);

    private static List<SearchHit> SearchFile(IsilFile file, IsilTextMatcher matcher, int cap)
    {
        var hits = new List<SearchHit>();
        string? text;
        try { text = matcher.ReadIfContains(file.Path); }
        catch (IOException) { return hits; }
        catch (UnauthorizedAccessException) { return hits; }
        if (text == null) return hits;

        string currentMethod = "(상단 선언부)";
        int lineNum = 0;
        ReadOnlySpan<char> methodMarker = MethodMarker.AsSpan();
        var tokens = matcher.Tokens;

        foreach (var line in text.AsSpan().EnumerateLines())
        {
            lineNum++;
            if (line.StartsWith(methodMarker, StringComparison.Ordinal))
            {
                currentMethod = line[methodMarker.Length..].Trim().ToString();
            }

            bool matches = true;
            for (int t = 0; t < tokens.Length; t++)
            {
                if (!line.Contains(tokens[t].AsSpan(), StringComparison.OrdinalIgnoreCase))
                {
                    matches = false;
                    break;
                }
            }
            if (!matches) continue;

            hits.Add(new SearchHit(file.RelativePath, currentMethod, lineNum, line.Trim().ToString()));
            if (hits.Count >= cap) break;
        }
        return hits;
    }

    private static string? FindTypeFile(string isilDir, string cleanType)
    {
        // 0. 흔한 경우(게임 코드의 단순 이름)는 전체 색인 없이 Assembly-CSharp 하위만 본다. CLI처럼 매번 새 프로세스일 때 색인 비용을 아낀다.
        string assemblyCSharp = Path.Combine(isilDir, "Assembly-CSharp");
        if (!IsilFileIndex.IsCached(isilDir) && Directory.Exists(assemblyCSharp) && cleanType.AsSpan().IndexOfAny(InvalidQuickFileNameChars) < 0)
        {
            string? quick = Directory.EnumerateFiles(assemblyCSharp, cleanType + ".txt", SearchOption.AllDirectories)
                .OrderBy(p => p.Length)
                .FirstOrDefault();
            if (quick != null) return quick;
        }

        return FindTypeFile(IsilFileIndex.Get(isilDir), cleanType)?.Path;
    }

    private static List<string> BuildQualifiedFilterCandidates(string sanitized)
    {
        var sep = Path.DirectorySeparatorChar;
        string[] parts = sanitized.Split('.');
        var candidates = new List<string>(parts.Length)
        {
            sep + string.Join(sep, parts)
        };
        for (int ns = parts.Length - 2; ns > 0; ns--)
        {
            candidates.Add(sep + string.Join(sep, parts[..ns]) + sep + string.Join(NestedTypeMarker, parts[ns..]));
        }
        return candidates;
    }

    private static bool MatchesQualifiedFilter(IsilFile file, List<string> candidates, string nested)
    {
        if (file.FileName.Contains(nested, StringComparison.OrdinalIgnoreCase)) return true;
        string relNoExt = Path.DirectorySeparatorChar + (file.RelativePath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? file.RelativePath[..^4] : file.RelativePath);
        foreach (var candidate in candidates)
        {
            if (relNoExt.EndsWith(candidate, StringComparison.OrdinalIgnoreCase) ||
                relNoExt.Contains(candidate + NestedTypeMarker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static IsilFile? FindTypeFile(IsilFileIndex index, string cleanType)
    {
        // 1. 파일 이름이 정확히 같은 것 (Assembly-CSharp 우선 정렬되어 있음)
        if (index.ByName(cleanType).FirstOrDefault() is { } exact) return exact;

        if (cleanType.Contains('.'))
        {
            // 2. 네임스페이스 포함 이름: FormulaBase.StageBattleComponent → .../FormulaBase/StageBattleComponent.txt
            string asPath = Path.DirectorySeparatorChar + cleanType.Replace('.', Path.DirectorySeparatorChar) + ".txt";
            if (index.Files.FirstOrDefault(f => (Path.DirectorySeparatorChar + f.RelativePath).EndsWith(asPath, StringComparison.OrdinalIgnoreCase)) is { } byPath) return byPath;

            // 3. 중첩 클래스: SpecialSongManager.HideBmsInfo → SpecialSongManager_NestedType_HideBmsInfo.txt
            // Cpp2IL은 컴파일러 생성 이름의 < > | 문자를 _로 바꿔 파일명을 만든다.
            string sanitized = cleanType.Replace('<', '_').Replace('>', '_').Replace('|', '_');
            if (FindNamespacedNestedTypeFile(index, sanitized) is { } namespacedHit) return namespacedHit;
            if (FindNestedTypeFile(index, cleanType) is { } nestedHit) return nestedHit;
            if (!string.Equals(sanitized, cleanType, StringComparison.Ordinal) &&
                FindNestedTypeFile(index, sanitized) is { } sanitizedHit)
            {
                return sanitizedHit;
            }
        }

        // 4. 끝 이름 매칭: 가장 짧은 파일 이름
        int lastDot = cleanType.LastIndexOf('.');
        string shortName = lastDot >= 0 ? cleanType[(lastDot + 1)..] : cleanType;
        return index.Files
            .Where(f => f.Name.EndsWith(shortName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.FileName.Length)
            .FirstOrDefault();
    }

    /// <summary>
    /// 네임스페이스가 있는 중첩 타입: Game.Play.Guide.__c → .../Game/Play/Guide_NestedType___c.txt.
    /// 이름만으로는 어디까지가 네임스페이스인지 알 수 없어, 가능한 자리마다 폴더와 파일 이름이 함께 맞는지 본다.
    /// </summary>
    private static IsilFile? FindNamespacedNestedTypeFile(IsilFileIndex index, string typeName)
    {
        string[] parts = typeName.Split('.');
        for (int ns = parts.Length - 2; ns > 0; ns--)
        {
            string directory = Path.DirectorySeparatorChar + string.Join(Path.DirectorySeparatorChar, parts[..ns]);
            foreach (var file in index.ByName(string.Join(NestedTypeMarker, parts[ns..])))
            {
                string actual = Path.DirectorySeparatorChar + Path.GetDirectoryName(file.RelativePath);
                if (actual.EndsWith(directory, StringComparison.OrdinalIgnoreCase)) return file;
            }
        }
        return null;
    }

    private static IsilFile? FindNestedTypeFile(IsilFileIndex index, string candidate)
    {
        string withMarker = candidate.Replace(".", NestedTypeMarker);
        if (index.ByName(withMarker).FirstOrDefault() is { } mExact) return mExact;
        if (index.Files.FirstOrDefault(f => f.Name.EndsWith(withMarker, StringComparison.OrdinalIgnoreCase)) is { } mSuffix) return mSuffix;

        string withUnderscore = candidate.Replace('.', '_');
        if (index.ByName(withUnderscore).FirstOrDefault() is { } uExact) return uExact;
        if (index.Files.FirstOrDefault(f => f.Name.EndsWith(withUnderscore, StringComparison.OrdinalIgnoreCase)) is { } uSuffix) return uSuffix;

        return null;
    }

    private static List<IsilMethodInfo> ParseMethods(string filePath, string? targetMethod)
    {
        var list = new List<IsilMethodInfo>();
        var bodyBuilder = new StringBuilder();
        string? currentSig = null;
        string? currentName = null;
        int startLine = 0;
        bool captureBody = false;
        int lineNum = 0;

        foreach (string line in File.ReadLines(filePath))
        {
            lineNum++;
            if (line.StartsWith(MethodMarker, StringComparison.Ordinal))
            {
                if (currentSig != null)
                {
                    list.Add(new IsilMethodInfo(currentSig, currentName!, startLine, lineNum - 1, captureBody ? bodyBuilder.ToString() : string.Empty));
                    bodyBuilder.Clear();
                }

                startLine = lineNum;
                currentSig = line[MethodMarker.Length..].Trim();
                currentName = ExtractMethodName(currentSig);
                captureBody = targetMethod == null ||
                              currentName.Equals(targetMethod, StringComparison.OrdinalIgnoreCase) ||
                              currentSig.Contains(targetMethod, StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (currentSig != null && captureBody)
            {
                if (bodyBuilder.Length > 0) bodyBuilder.Append('\n');
                bodyBuilder.Append(line);
            }
        }

        if (currentSig != null)
        {
            list.Add(new IsilMethodInfo(currentSig, currentName!, startLine, lineNum, captureBody ? bodyBuilder.ToString() : string.Empty));
        }

        return list;
    }

    private static string ExtractMethodName(string signature)
    {
        int paren = signature.IndexOf('(');
        string beforeParen = paren >= 0 ? signature[..paren].Trim() : signature;
        int space = beforeParen.LastIndexOf(' ');
        return space >= 0 ? beforeParen[(space + 1)..] : beforeParen;
    }

    private static void TryAppendFieldOffsets(StringBuilder sb, string hint, string cleanType)
    {
        string? dummyDir = ClosureInspector.FindDummyDirectory(hint, out _);
        if (dummyDir == null) return;

        try
        {
            var offsets = ClosureInspector.Use(dummyDir, ci => ci.GetFieldOffsets(cleanType));
            if (offsets.Count == 0) return;

            sb.AppendLine("[필드 오프셋 (cpp2il_out / DummyDll)]");
            foreach (var f in offsets)
            {
                string offsetStr = f.Offset != null ? $"@{f.Offset,-8}" : "          ";
                sb.AppendLine($"  {offsetStr} {f.Type} {f.Name}");
            }
            sb.AppendLine();
        }
        catch (Exception)
        {
            // 더미 DLL 읽기 실패는 부가 정보이므로 조용히 생략
        }
    }

    /// <summary>
    /// ISIL 덤프에서 특정 타입·메서드의 핵심 호출(Call)과 문자열 리터럴을 한 줄로 요약한다.
    /// ClosureInspector가 Il2Cpp 람다/코루틴의 동작을 빠르게 구분하는 데 사용한다.
    /// </summary>
    public static MethodBodySummary? TrySummarizeMethod(string isilDir, string typeQuery, string methodName)
    {
        if (string.IsNullOrWhiteSpace(isilDir) || string.IsNullOrWhiteSpace(typeQuery) || string.IsNullOrWhiteSpace(methodName)) return null;
        try
        {
            string cleanQuery = CleanTypeName(typeQuery);
            string? file = FindTypeFile(isilDir, cleanQuery);
            if (file == null || !File.Exists(file)) return null;

            string trimmedMethod = methodName.Trim();
            var methods = ParseMethods(file, trimmedMethod);
            var hit = methods.FirstOrDefault(m => m.MethodName.Equals(trimmedMethod, StringComparison.OrdinalIgnoreCase))
                      ?? methods.FirstOrDefault(m => m.Signature.Contains(trimmedMethod, StringComparison.OrdinalIgnoreCase));
            if (hit == null) return null;

            var summary = SummarizeBody(hit.Body);
            return summary.IsEmpty ? null : summary;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static MethodBodySummary SummarizeBody(string body)
    {
        var calls = new UniqueList(6);
        var strings = new UniqueList(4);
        foreach (var rawLine in body.AsSpan().EnumerateLines())
        {
            var line = rawLine.Trim();
            if (line.IsEmpty) continue;

            // Cpp2IL ISIL 호출 형태: "075 Call Math2D.LookAt2D, rcx, rdx" 또는 "001 Call System.Void Foo::Bar(...)"
            bool isCallLine = line.Contains("Call ".AsSpan(), StringComparison.Ordinal) || line.Contains("CallNoReturn ".AsSpan(), StringComparison.Ordinal);
            if (isCallLine && !calls.IsFull && TryReadCallTarget(line.ToString(), out string target)) calls.Add(target);
            if (!strings.IsFull && line.IndexOf('"') >= 0 && TryReadLiteral(line.ToString(), isCallLine, out string literal)) strings.Add(literal);
        }
        return new MethodBodySummary(calls.Items, strings.Items, Array.Empty<string>(), 0);
    }

    private static bool TryReadCallTarget(string line, out string target)
    {
        var m = IsilCallRegex.Match(line);
        target = m.Success ? m.Groups[1].Value.Replace("::", ".") : "";
        return m.Success &&
               !target.StartsWith("System.Object.", StringComparison.Ordinal) &&
               !target.StartsWith("Object.", StringComparison.Ordinal);
    }

    // 문자열 리터럴: "..." (단, Call "il2cpp_..." 내부 런타임 심볼 호출은 제외)
    private static bool TryReadLiteral(string line, bool isCallLine, out string literal)
    {
        var m = IsilStringRegex.Match(line);
        literal = m.Success ? m.Groups[1].Value.Trim() : "";
        if (literal.Length == 0 || (isCallLine && literal.StartsWith("il2cpp_", StringComparison.OrdinalIgnoreCase))) return false;
        if (literal.Length > 36) literal = TextCut.Head(literal, 36) + "…";
        return true;
    }

    private static readonly Regex IsilCallRegex = new(@"\bCall(?:NoReturn)?\s+(?:[A-Za-z0-9_<>`.\[\]]+\s+)?([A-Za-z_][A-Za-z0-9_<>`]*?(?:\.|::)[A-Za-z0-9_<>`.|]+)", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex IsilStringRegex = new(@"""([^""\r\n]{1,80})""", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static string Truncate(string text, int maxChars, string hint) =>
        maxChars > 0 && text.Length > maxChars ? TextCut.Head(text, maxChars) + $"\n... ({maxChars:N0}자에서 잘림. {hint})" : text;

    private static string CleanTypeName(string name)
    {
        string s = name.Trim();
        if (s.StartsWith("Il2Cpp", StringComparison.Ordinal) && s.Length > 6 && char.IsLetter(s[6]))
        {
            s = s[6..];
        }
        return s.Replace('/', '.').Replace('+', '.');
    }
}
