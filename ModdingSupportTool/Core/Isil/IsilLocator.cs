using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ModdingSupportTool.Core.Detection;

namespace ModdingSupportTool.Core.Isil;

public static class IsilLocator
{
    private static readonly string[] RelativeCpp2IlPaths =
    {
        Path.Combine("MelonLoader", "Dependencies", "Il2CppAssemblyGenerator", "Cpp2IL", "Cpp2IL.exe"),
        Path.Combine("MelonLoader", "Dependencies", "Cpp2IL", "Cpp2IL.exe"),
        Path.Combine("MelonLoader", "Il2CppAssemblyGenerator", "Cpp2IL", "Cpp2IL.exe"),
        Path.Combine("MelonLoader", "Il2CppAssemblyGenerator", "Cpp2IL.exe"),
        Path.Combine("Dependencies", "Il2CppAssemblyGenerator", "Cpp2IL", "Cpp2IL.exe"),
        Path.Combine("Dependencies", "Cpp2IL", "Cpp2IL.exe"),
        Path.Combine("Cpp2IL", "Cpp2IL.exe"),
        "Cpp2IL.exe"
    };

    /// <summary>
    /// 게임 루트 또는 MelonLoader 폴더 등에서 Cpp2IL.exe의 실제 위치를 찾는다.
    /// </summary>
    public static string? FindCpp2IlExe(string? hintPath)
    {
        if (string.IsNullOrWhiteSpace(hintPath)) hintPath = Directory.GetCurrentDirectory();

        // 1. 직접 Cpp2IL.exe 경로를 준 경우
        if (File.Exists(hintPath) && Path.GetFileName(hintPath).Equals("Cpp2IL.exe", StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetFullPath(hintPath);
        }

        // 2. 게임 루트 탐색
        var game = GameLocator.Find(hintPath);
        if (game != null)
        {
            foreach (var rel in RelativeCpp2IlPaths)
            {
                string candidate = Path.Combine(game.Root, rel);
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
        }

        // 3. hintPath 기준 하위/상위 탐색
        string? current = Directory.Exists(hintPath) ? hintPath : Path.GetDirectoryName(hintPath);
        while (current != null)
        {
            foreach (var rel in RelativeCpp2IlPaths)
            {
                string candidate = Path.Combine(current, rel);
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
            current = Path.GetDirectoryName(current);
        }

        // 4. 환경 변수 PATH 검색
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (pathEnv != null)
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim().Trim('"'), "Cpp2IL.exe");
                    if (File.Exists(candidate)) return Path.GetFullPath(candidate);
                }
                catch (ArgumentException)
                {
                    // PATH에 잘못된 문자가 든 항목은 건너뛴다.
                }
            }
        }

        return null;
    }

    /// <summary>
    /// ISIL 덤프 폴더를 찾는다. IsilDump 루트 또는 하위 중 어셈블리 폴더나 .txt 파일이 있는 곳을 감지한다.
    /// </summary>
    public static string? FindIsilDirectory(string? hintPath, out string? problem)
    {
        problem = null;
        if (string.IsNullOrWhiteSpace(hintPath)) hintPath = Directory.GetCurrentDirectory();

        // 후보 디렉토리 목록 수집
        var candidates = new List<string>();

        if (Directory.Exists(hintPath))
        {
            candidates.Add(hintPath);
            candidates.Add(Path.Combine(hintPath, "IsilDump"));
            candidates.Add(Path.Combine(hintPath, "IsilDump", "IsilDump"));
        }
        else if (File.Exists(hintPath))
        {
            string? dir = Path.GetDirectoryName(hintPath);
            if (dir != null)
            {
                candidates.Add(dir);
                candidates.Add(Path.Combine(dir, "IsilDump"));
            }
        }

        var game = GameLocator.Find(hintPath);
        if (game != null)
        {
            candidates.Add(Path.Combine(game.Root, "IsilDump"));
            candidates.Add(Path.Combine(game.Root, "IsilDump", "IsilDump"));
            candidates.Add(Path.Combine(AppPaths.DefaultOutputDirectory, GameLocator.ToFolderName(game.Name), "IsilDump"));
        }

        foreach (var c in candidates)
        {
            if (LooksLikeIsilDirectory(c, out var resolved))
            {
                return resolved;
            }
        }

        problem = $"ISIL 덤프 폴더를 찾지 못했습니다: {hintPath}\n" +
                  "- Cpp2IL로 ISIL 덤프를 먼저 생성하세요: `ModdingSupportTool dump-isil <게임경로>`\n" +
                  "- 또는 ISIL 덤프가 있는 폴더(`IsilDump/`)를 직접 지정하세요.";
        return null;
    }

    /// <summary>
    /// 해당 폴더가 ISIL 덤프인지 확인한다.
    /// 1순위는 Assembly-CSharp 폴더 안의 .txt다. Assembly-CSharp가 없는 게임을 위해 루트·하위 폴더의 .txt도 보지만,
    /// 게임 설치 루트(steam_appid.txt·readme.txt 같은 .txt가 흔하다)에서는 이 보조 판정을 쓰지 않는다.
    /// </summary>
    public static bool LooksLikeIsilDirectory(string dir, out string resolved)
    {
        resolved = dir;
        if (!Directory.Exists(dir)) return false;

        // Cpp2IL이 output-to 하위에 IsilDump라는 동일 이름 폴더를 중첩 생성하는 경우가 있음
        string nested = Path.Combine(dir, "IsilDump");
        if (Directory.Exists(nested) && Directory.EnumerateFileSystemEntries(nested).Any())
        {
            dir = nested;
            resolved = nested;
        }

        try
        {
            // 1. Assembly-CSharp 폴더 안에 .txt가 있거나 (C# 레퍼런스 덤프 폴더도 Assembly-CSharp 하위 폴더가 있어서 폴더만 보면 오인한다)
            string assemblyCSharp = Path.Combine(dir, "Assembly-CSharp");
            if (Directory.Exists(assemblyCSharp) && Directory.EnumerateFiles(assemblyCSharp, "*.txt", SearchOption.AllDirectories).Any()) return true;

            // 게임 루트는 ISIL 덤프가 아니다. 여기서 보조 판정을 하면 아직 덤프하지 않은 게임 폴더를
            // ISIL 폴더로 오인해 "먼저 dump-isil 하세요" 안내 대신 빈 검색 결과를 돌려주게 된다.
            if (GameLocator.IsGameRoot(dir)) return false;

            // 2. 직접 .txt 파일이 존재하는지 확인
            if (Directory.EnumerateFiles(dir, "*.txt").Any()) return true;
            // 3. 하위 어셈블리 폴더 내에 .txt가 있는지 (asmdef 분리 게임의 네임스페이스 하위 폴더 포함, 깊이 제한)
            var subEnumOptions = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true };
            if (Directory.EnumerateDirectories(dir).Any(sub => Directory.EnumerateFiles(sub, "*.txt", subEnumOptions).Any())) return true;
        }
        catch (Exception)
        {
            return false; // 접근할 수 없는 폴더
        }

        return false;
    }
}
