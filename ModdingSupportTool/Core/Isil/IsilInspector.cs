using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ModdingSupportTool.Core.Reference;

namespace ModdingSupportTool.Core.Isil;

public sealed record IsilMethodInfo(
    string Signature,
    string MethodName,
    int StartLine,
    int EndLine,
    string Body);

public static class IsilInspector
{
    /// <summary>
    /// ISIL 덤프 폴더에서 타입 하나 또는 특정 메서드의 본문(ISIL + Disassembly)을 읽고,
    /// 더미 어셈블리가 있으면 필드 오프셋 테이블도 함께 붙여서 돌려준다.
    /// </summary>
    public static string Inspect(
        string isilHint,
        string typeQuery,
        string? methodName = null,
        string? dummyHint = null,
        int maxChars = 40000)
    {
        string? isilDir = IsilLocator.FindIsilDirectory(isilHint, out var isilProblem);
        if (isilDir == null) return isilProblem ?? "ISIL 덤프 폴더를 찾지 못했습니다.";

        string cleanQuery = CleanTypeName(typeQuery);
        var file = FindTypeFile(isilDir, cleanQuery);
        if (file == null)
        {
            return $"'{typeQuery}'에 해당하는 ISIL 덤프 파일(*.txt)을 찾지 못했습니다. ({isilDir})\n" +
                   "- 단순 이름이나 중첩 클래스 이름(Outer.Inner 또는 Outer_NestedType_Inner)을 확인하세요.\n" +
                   "- ISIL 덤프가 최신인지 확인하세요: `ModdingSupportTool dump-isil <게임경로>`";
        }

        var lines = File.ReadAllLines(file);
        var methods = ParseMethods(lines);

        var sb = new StringBuilder();
        sb.AppendLine($"# ISIL: {Path.GetFileNameWithoutExtension(file)}");
        sb.AppendLine($"파일: {file}");
        sb.AppendLine();

        // 1. 더미 어셈블리(cpp2il_out)에서 필드 오프셋 조회 시도
        TryAppendFieldOffsets(sb, dummyHint ?? isilHint, cleanQuery);

        // 2. 메서드 본문 출력 또는 메서드 목록 출력
        if (!string.IsNullOrWhiteSpace(methodName))
        {
            string targetMethod = methodName.Trim();
            var matches = methods.Where(m =>
                m.MethodName.Equals(targetMethod, StringComparison.OrdinalIgnoreCase) ||
                m.Signature.Contains(targetMethod, StringComparison.OrdinalIgnoreCase)).ToList();

            if (matches.Count == 0)
            {
                sb.AppendLine($"[!] '{targetMethod}' 메서드를 찾지 못했습니다.");
                sb.AppendLine($"정의된 메서드 목록 ({methods.Count}개):");
                foreach (var m in methods.Take(30))
                {
                    sb.AppendLine($"  - {m.Signature} (L{m.StartLine})");
                }
                if (methods.Count > 30) sb.AppendLine($"  ... 외 {methods.Count - 30}개");
            }
            else
            {
                foreach (var m in matches)
                {
                    sb.AppendLine("────────────────────────────────────────────────────────────────");
                    sb.AppendLine($"Method: {m.Signature} (L{m.StartLine}~L{m.EndLine})");
                    sb.AppendLine("────────────────────────────────────────────────────────────────");
                    sb.AppendLine(m.Body.TrimEnd());
                    sb.AppendLine();
                }
            }
        }
        else
        {
            // 메서드가 지정되지 않은 경우: 메서드 요약 목록
            sb.AppendLine($"총 {methods.Count}개 메서드가 정의되어 있습니다. 상세 본문(ISIL)을 보려면 method 인자를 지정하세요:");
            sb.AppendLine();
            foreach (var m in methods)
            {
                sb.AppendLine($"  • {m.Signature}");
            }
        }

        string result = sb.ToString();
        if (maxChars > 0 && result.Length > maxChars)
        {
            result = result[..maxChars] + $"\n... ({maxChars:N0}자에서 잘림. method 인자로 특정 메서드만 조회하세요)";
        }

        return result;
    }

    /// <summary>
    /// ISIL 덤프 파일들 전체에서 지정한 텍스트/패턴을 검색한다.
    /// </summary>
    public static string Search(
        string isilHint,
        string query,
        string? typeFilter = null,
        int limit = 30)
    {
        string? isilDir = IsilLocator.FindIsilDirectory(isilHint, out var isilProblem);
        if (isilDir == null) return isilProblem ?? "ISIL 덤프 폴더를 찾지 못했습니다.";

        if (string.IsNullOrWhiteSpace(query)) return "검색어를 입력하세요.";

        string q = query.Trim();
        var results = new ConcurrentBag<(string File, string Method, int LineNum, string Line)>();

        void SearchDirectory(string dir)
        {
            if (!Directory.Exists(dir)) return;
            IEnumerable<string> files = Directory.EnumerateFiles(dir, "*.txt", SearchOption.AllDirectories);
            if (!string.IsNullOrWhiteSpace(typeFilter))
            {
                string cleanFilter = CleanTypeName(typeFilter);
                files = files.Where(f => Path.GetFileName(f).Contains(cleanFilter, StringComparison.OrdinalIgnoreCase));
            }

            Parallel.ForEach(files, (file, state) =>
            {
                if (results.Count >= limit) { state.Stop(); return; }

                string currentMethod = "(상단 선언부)";
                int lineNum = 0;
                try
                {
                    // 빠른 전체 텍스트 확인: 검색어가 없는 파일은 라인 파싱을 완전히 건너뛴다
                    string text = File.ReadAllText(file);
                    if (!text.Contains(q, StringComparison.OrdinalIgnoreCase)) return;

                    using var reader = new StringReader(text);
                    string? line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        lineNum++;
                        if (line.StartsWith("Method: ", StringComparison.Ordinal))
                        {
                            currentMethod = line[8..].Trim();
                        }

                        if (line.Contains(q, StringComparison.OrdinalIgnoreCase))
                        {
                            results.Add((Path.GetFileName(file), currentMethod, lineNum, line.Trim()));
                            if (results.Count >= limit)
                            {
                                state.Stop();
                                break;
                            }
                        }
                    }
                }
                catch { }
            });
        }

        // 1. Assembly-CSharp 및 Assembly-CSharp-firstpass 먼저 검색
        string acDir = Path.Combine(isilDir, "Assembly-CSharp");
        if (Directory.Exists(acDir)) SearchDirectory(acDir);

        string acFirst = Path.Combine(isilDir, "Assembly-CSharp-firstpass");
        if (Directory.Exists(acFirst) && results.Count < limit) SearchDirectory(acFirst);

        // 2. 결과가 부족하면 기타 게임 폴더 검색
        if (results.Count < limit)
        {
            foreach (var sub in Directory.EnumerateDirectories(isilDir))
            {
                string name = Path.GetFileName(sub);
                if (name.StartsWith("Assembly-CSharp", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.StartsWith("UnityEngine", StringComparison.OrdinalIgnoreCase) || name.Equals("mscorlib", StringComparison.OrdinalIgnoreCase)) continue;

                SearchDirectory(sub);
                if (results.Count >= limit) break;
            }
        }

        var sorted = results
            .OrderBy(r => r.File, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.LineNum)
            .Take(limit)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine($"# ISIL 검색 결과: '{query}' ({sorted.Count}건)");
        sb.AppendLine($"폴더: {isilDir}");
        sb.AppendLine();

        if (sorted.Count == 0)
        {
            sb.AppendLine("일치하는 결과가 없습니다.");
            return sb.ToString();
        }

        foreach (var r in sorted)
        {
            sb.AppendLine($"{r.File}:{r.LineNum}  [{r.Method}]");
            sb.AppendLine($"  {r.Line}");
        }

        if (results.Count > limit)
        {
            sb.AppendLine();
            sb.AppendLine($"... 총 {results.Count}건 중 상위 {limit}건만 표시했습니다. type 인자로 검색 범위를 좁히세요.");
        }

        return sb.ToString();
    }

    private static string? FindTypeFile(string isilDir, string cleanType)
    {
        string targetFile = cleanType + ".txt";

        // 0. Assembly-CSharp 하위 우선 확인
        string assemblyCSharp = Path.Combine(isilDir, "Assembly-CSharp");
        if (Directory.Exists(assemblyCSharp))
        {
            string directInAc = Path.Combine(assemblyCSharp, targetFile);
            if (File.Exists(directInAc)) return directInAc;

            var inAc = Directory.EnumerateFiles(assemblyCSharp, targetFile, SearchOption.AllDirectories).FirstOrDefault();
            if (inAc != null) return inAc;
        }

        // 1. 단순 일치 (SpecialSongManager.txt)
        var direct = Directory.EnumerateFiles(isilDir, targetFile, SearchOption.AllDirectories).FirstOrDefault();
        if (direct != null) return direct;

        // 2. 중첩 클래스 매칭 (SpecialSongManager_NestedType_HideBmsInfo.txt)
        if (cleanType.Contains('.'))
        {
            string nestedName = cleanType.Replace('.', '_');
            var nestedMatch = Directory.EnumerateFiles(isilDir, $"*{nestedName}*.txt", SearchOption.AllDirectories).FirstOrDefault();
            if (nestedMatch != null) return nestedMatch;
        }

        // 3. 끝 이름 매칭
        int lastDot = cleanType.LastIndexOf('.');
        string shortName = lastDot >= 0 ? cleanType[(lastDot + 1)..] : cleanType;
        return Directory.EnumerateFiles(isilDir, $"*{shortName}.txt", SearchOption.AllDirectories)
            .OrderBy(f => Path.GetFileName(f).Length)
            .FirstOrDefault();
    }

    private static List<IsilMethodInfo> ParseMethods(string[] lines)
    {
        var list = new List<IsilMethodInfo>();
        int i = 0;
        while (i < lines.Length)
        {
            if (lines[i].StartsWith("Method: ", StringComparison.Ordinal))
            {
                int startLine = i + 1;
                string sig = lines[i][8..].Trim();
                string methodName = ExtractMethodName(sig);

                i++;
                var bodyLines = new List<string>();
                while (i < lines.Length && !lines[i].StartsWith("Method: ", StringComparison.Ordinal))
                {
                    bodyLines.Add(lines[i]);
                    i++;
                }

                int endLine = i;
                list.Add(new IsilMethodInfo(sig, methodName, startLine, endLine, string.Join("\n", bodyLines)));
            }
            else
            {
                i++;
            }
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
            if (offsets != null && offsets.Count > 0)
            {
                sb.AppendLine("[필드 오프셋 (cpp2il_out / DummyDll)]");
                foreach (var f in offsets)
                {
                    string offsetStr = f.Offset != null ? $"@{f.Offset,-8}" : "          ";
                    sb.AppendLine($"  {offsetStr} {f.Type} {f.Name}");
                }
                sb.AppendLine();
            }
        }
        catch
        {
            // 더미 DLL 읽기 실패는 부가 정보이므로 조용히 생략
        }
    }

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
