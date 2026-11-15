using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ModdingSupportTool.Core.Isil;

/// <summary>
/// ISIL 덤프 폴더의 .txt 파일 목록을 한 번만 훑어 두는 색인. Muse Dash 기준 파일이 1만 5천 개라
/// 타입 하나를 찾을 때마다 폴더 전체를 재귀로 여러 번 뒤지면(예전 방식) 그것만으로 수백 ms가 든다.
/// 파일은 검색 우선순위 순(게임 코드 → 루트 파일 → 기타 어셈블리 → UnityEngine·mscorlib)으로 정렬한다.
/// </summary>
internal sealed class IsilFileIndex
{
    private static readonly ConcurrentDictionary<string, IsilFileIndex> Cache = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, List<IsilFile>> _byName;

    private IsilFileIndex(string root, DateTime stamp, IReadOnlyList<IsilFile> files)
    {
        Root = root;
        Stamp = stamp;
        Files = files;
        _byName = files.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
    }

    public string Root { get; }
    private DateTime Stamp { get; }

    /// <summary>검색 우선순위 순으로 정렬된 전체 파일</summary>
    public IReadOnlyList<IsilFile> Files { get; }

    /// <summary>폴더가 바뀌지 않았으면(다시 덤프하지 않았으면) 캐시를 돌려준다. MCP 서버처럼 오래 사는 프로세스에서 효과가 크다.</summary>
    public static IsilFileIndex Get(string root)
    {
        string key = Key(root);
        DateTime stamp = Directory.GetLastWriteTimeUtc(key);
        if (Cache.TryGetValue(key, out var cached) && cached.Stamp == stamp) return cached;

        var index = Build(key, stamp);
        Cache[key] = index;
        return index;
    }

    public static void Invalidate(string root) => Cache.TryRemove(Key(root), out _);

    public static bool IsCached(string root) => Cache.ContainsKey(Key(root));

    private static string Key(string root) => Path.GetFullPath(root).TrimEnd('\\', '/');

    /// <summary>확장자를 뗀 파일 이름이 정확히 같은 파일들 (우선순위 순)</summary>
    public IReadOnlyList<IsilFile> ByName(string name) =>
        _byName.TryGetValue(name, out var list) ? list : Array.Empty<IsilFile>();

    private static IsilFileIndex Build(string root, DateTime stamp)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var files = Directory.EnumerateFiles(root, "*.txt", options)
            .Select(path => new IsilFile(path, Path.GetRelativePath(root, path)))
            .OrderBy(f => f.Rank)
            .ThenBy(f => f.Assembly, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.Depth)
            .ThenBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new IsilFileIndex(root, stamp, files);
    }
}

internal sealed class IsilFile
{
    public IsilFile(string path, string relativePath)
    {
        Path = path;
        RelativePath = relativePath;
        Name = System.IO.Path.GetFileNameWithoutExtension(path);
        FileName = System.IO.Path.GetFileName(path);

        var segments = relativePath.Split(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
        Depth = segments.Length;
        Assembly = segments.Length > 1 ? segments[0] : "";
        Rank = RankOf(Assembly);
    }

    public string Path { get; }
    public string RelativePath { get; }
    public string Name { get; }
    public string FileName { get; }

    /// <summary>ISIL 루트 바로 아래 어셈블리 폴더 이름. 루트에 바로 있는 파일이면 빈 문자열.</summary>
    public string Assembly { get; }

    public int Depth { get; }

    /// <summary>0 Assembly-CSharp · 1 Assembly-CSharp-firstpass 등 · 2 루트 파일 · 3 기타 · 4 UnityEngine*/mscorlib(기본 검색에서 제외)</summary>
    public int Rank { get; }

    public bool IsEngineLibrary => Rank == 4;

    private static int RankOf(string assembly)
    {
        if (assembly.Equals("Assembly-CSharp", StringComparison.OrdinalIgnoreCase)) return 0;
        if (assembly.StartsWith("Assembly-CSharp", StringComparison.OrdinalIgnoreCase)) return 1;
        if (assembly.Length == 0) return 2;
        if (assembly.StartsWith("UnityEngine", StringComparison.OrdinalIgnoreCase) ||
            assembly.Equals("mscorlib", StringComparison.OrdinalIgnoreCase)) return 4;
        return 3;
    }
}
