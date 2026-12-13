#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
#if !NETFRAMEWORK
using System.Runtime.Loader;
#endif
using System.Text;
using System.Threading;
using System.Threading.Tasks;

// 이 파일(및 BuiltinSignatureDumper.Analysis.cs / BuiltinSignatureDumper.Output.cs)은 앱(.NET 10)과
// "SignatureDumper 소스 내보내기"로 만드는 독립 프로젝트(net472;net8.0)가 함께 쓰는 소스다.
// (SignatureDumperExporter가 이 파일들을 임베디드 리소스로 그대로 내보낸다.)
// 그래서 net472에서도 컴파일되도록 최신 BCL 전용 API(string.Contains(char), Path.GetRelativePath, record 등)는 쓰지 않는다.
namespace ModdingSupportTool.Core;

public sealed class SignatureDumperOptions
{
    public string TargetAssemblyPath { get; set; } = string.Empty;
    public string? SearchDirectory { get; set; }
    public string OutputDirectory { get; set; } = string.Empty;

    // Il2CppInterop가 만든 내부 배관 멤버(NativeFieldInfoPtr_*/NativeMethodInfoPtr_* 필드, IntPtr 생성자,
    // 정적 생성자, MethodInfoStoreGeneric_* 중첩 타입)를 출력에 넣을지. 모드 작성엔 쓰이지 않고 출력의 절반가량을 차지한다.
    public bool IncludeInteropMembers { get; set; }

    // 파일을 쓸 때마다 (전체 경로, 내용)으로 호출된다. 병렬로 불리므로 받는 쪽이 스레드 안전해야 한다.
    // 덤프 직후 레퍼런스 색인을 디스크에서 다시 읽지 않고 만들 때 쓴다.
    public Action<string, string>? FileWritten { get; set; }
}

public sealed class SignatureDumpResult
{
    public int TypeCount { get; set; }
    public int FileCount { get; set; }
    public bool IsIl2CppInterop { get; set; }
    public int OmittedInteropMembers { get; set; }
    public long AnalyzeMilliseconds { get; set; }
    public long WriteMilliseconds { get; set; }
}

internal sealed class TypeSignatureInfo
{
    public string Namespace = string.Empty; // 전역 타입은 빈 문자열
    public string Name = string.Empty;
    public string FileStem = string.Empty; // 중첩 타입은 Outer.Inner 형태
    public string? DeclaringTypeName;
    public string Kind = "class"; // class, struct, interface, enum, delegate
    public string AccessModifiers = "public";
    public string? BaseType;
    public List<string> Usings = new List<string>();
    public List<string> Interfaces = new List<string>();
    public List<string> EnumMembers = new List<string>();
    public List<string> Fields = new List<string>();
    public List<string> Properties = new List<string>();
    public List<string> Events = new List<string>();
    public List<string> Constructors = new List<string>();
    public List<string> Methods = new List<string>();
    public List<string> GenericConstraints = new List<string>();
}

public sealed partial class BuiltinSignatureDumper
{
    private static readonly Dictionary<Type, string> TypeKeywords = new Dictionary<Type, string>
    {
        [typeof(void)] = "void", [typeof(bool)] = "bool", [typeof(byte)] = "byte", [typeof(sbyte)] = "sbyte",
        [typeof(char)] = "char", [typeof(decimal)] = "decimal", [typeof(double)] = "double", [typeof(float)] = "float",
        [typeof(int)] = "int", [typeof(uint)] = "uint", [typeof(long)] = "long", [typeof(ulong)] = "ulong",
        [typeof(short)] = "short", [typeof(ushort)] = "ushort", [typeof(string)] = "string", [typeof(object)] = "object"
    };

    private static readonly HashSet<char> InvalidFileNameChars = new HashSet<char>(Path.GetInvalidFileNameChars().Concat("<>:*?\"|/"));

    private static readonly string[] InteropRuntimeAssemblies = { "Il2CppInterop.Runtime", "UnhollowerBaseLib" };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    private readonly SignatureDumperOptions _options;
    private readonly Action<string> _log;
    private readonly ConcurrentDictionary<Assembly, Dictionary<string, HashSet<string>>> _namespaceIndex = new ConcurrentDictionary<Assembly, Dictionary<string, HashSet<string>>>();
    private Assembly? _targetAssembly;
    private bool _stripInterop;
    private int _omittedInteropMembers;

    public BuiltinSignatureDumper(SignatureDumperOptions options, Action<string>? log = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _log = log ?? (_ => { });
    }

    public SignatureDumpResult Dump(CancellationToken ct = default)
    {
        string assemblyPath = _options.TargetAssemblyPath;
        if (string.IsNullOrEmpty(assemblyPath) || !File.Exists(assemblyPath))
        {
            throw new FileNotFoundException($"어셈블리를 찾을 수 없습니다: {assemblyPath}");
        }

        _log($"[내장 SignatureDumper] 대상 어셈블리: {assemblyPath}");
        string searchDir = _options.SearchDirectory ?? Path.GetDirectoryName(assemblyPath) ?? AppDomain.CurrentDomain.BaseDirectory;
        string? melonLoaderRoot = Directory.GetParent(searchDir)?.FullName;
        string[] dependencyDirs = GetDependencyDirectories(searchDir, melonLoaderRoot);
        // 바이트/스트림으로 올린 어셈블리는 같은 의존성을 두 번 로드하면 타입 정체성이 갈라지므로 이름별로 한 번만 로드한다.
        var resolved = new Dictionary<string, Assembly?>(StringComparer.OrdinalIgnoreCase);

#if NETFRAMEWORK
        ResolveEventHandler handler = (_, e) => ResolveDependency(new AssemblyName(e.Name).Name, dependencyDirs, resolved, LoadAssemblyBytes);
        AppDomain.CurrentDomain.AssemblyResolve += handler;
        try
        {
            return DumpLoaded(LoadAssemblyBytes(assemblyPath), ct);
        }
        finally
        {
            AppDomain.CurrentDomain.AssemblyResolve -= handler;
            Reset();
        }
#else
        // 수집 가능한 AssemblyLoadContext에 스트림으로 올려서 분석 대상 DLL 파일을 잠그지 않고, 끝나면 통째로 언로드한다.
        var alc = new AssemblyLoadContext($"SignatureDumper_{Guid.NewGuid()}", isCollectible: true);
        alc.Resolving += (context, name) => ResolveDependency(name.Name, dependencyDirs, resolved, path => LoadFromStream(context, path));
        try
        {
            return DumpLoaded(LoadFromStream(alc, assemblyPath), ct);
        }
        finally
        {
            Reset();
            alc.Unload();
        }
#endif
    }

#if NETFRAMEWORK
    private static Assembly LoadAssemblyBytes(string path) => Assembly.Load(File.ReadAllBytes(path));
#else
    private static Assembly LoadFromStream(AssemblyLoadContext context, string path)
    {
        using var stream = File.OpenRead(path);
        return context.LoadFromStream(stream);
    }
#endif

    private void Reset()
    {
        _namespaceIndex.Clear();
        _targetAssembly = null;
    }

    private static string[] GetDependencyDirectories(string searchDir, string? melonLoaderRoot)
    {
        var dirs = new List<string> { searchDir };
        if (melonLoaderRoot != null)
        {
            // MelonLoader 0.6+ 폴더 구조 (Il2CppAssemblies의 부모 = MelonLoader)
            dirs.Add(Path.Combine(melonLoaderRoot, "net6"));
            dirs.Add(Path.Combine(melonLoaderRoot, "net472"));
            dirs.Add(Path.Combine(melonLoaderRoot, "net35"));
            dirs.Add(Path.Combine(melonLoaderRoot, "Dependencies", "SupportModules"));
            dirs.Add(melonLoaderRoot);
        }
        return dirs.ToArray();
    }

    private static Assembly? ResolveDependency(string? simpleName, string[] dirs, Dictionary<string, Assembly?> resolved, Func<string, Assembly> load)
    {
        if (string.IsNullOrEmpty(simpleName)) return null;

        // 병렬 분석 중에도 해석 요청이 올 수 있다.
        lock (resolved)
        {
            if (resolved.TryGetValue(simpleName!, out var cached)) return cached;

            Assembly? result = null;
            try
            {
                foreach (string dir in dirs)
                {
                    string path = Path.Combine(dir, simpleName + ".dll");
                    if (File.Exists(path))
                    {
                        result = load(path);
                        break;
                    }
                }
            }
            catch
            {
                // 의존성을 못 읽으면 해당 타입만 빠지고(ReflectionTypeLoadException) 나머지는 계속 덤프한다.
            }

            resolved[simpleName!] = result;
            return result;
        }
    }

    private SignatureDumpResult DumpLoaded(Assembly asm, CancellationToken ct)
    {
        _targetAssembly = asm;
        bool isInterop = IsIl2CppInteropAssembly(asm);
        _stripInterop = isInterop && !_options.IncludeInteropMembers;
        _omittedInteropMembers = 0;

        Type[] types;
        try
        {
            types = asm.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types.Where(t => t != null).ToArray()!;
            var missing = ex.LoaderExceptions.Where(e => e != null).Select(e => e!.Message).Distinct().ToList();
            _log($"[내장 SignatureDumper] 경고: 일부 참조 누락 상태에서 {types.Length}개 타입을 로드했습니다.");
            foreach (var loaderEx in missing.Take(5))
            {
                _log($"[내장 SignatureDumper]   누락 참조: {loaderEx}");
            }

            // 타입을 하나도 못 읽었으면 빈 결과를 성공으로 보고하지 않는다.
            if (types.Length == 0)
            {
                bool newerRuntime = missing.Any(m => m.IndexOf("System.Runtime", StringComparison.Ordinal) >= 0);
                throw new InvalidOperationException(newerRuntime
                    ? "이 어셈블리는 .NET 6 이상을 대상으로 합니다(Il2CppInterop). .NET Framework(net472) 빌드로는 읽을 수 없으니 net8.0 이상으로 실행하세요."
                    : "어셈블리에서 타입을 하나도 읽지 못했습니다. 의존성 DLL이 같은 폴더나 MelonLoader 폴더에 있는지 확인하세요.");
            }
        }

        if (_stripInterop)
        {
            types = types.Where(t => !IsInteropPlumbingType(t)).ToArray();
            _log("[내장 SignatureDumper] Il2CppInterop 어셈블리 감지: 내부 포인터 멤버(NativeFieldInfoPtr_ 등)를 생략합니다.");
        }

        ct.ThrowIfCancellationRequested();
        _log($"[내장 SignatureDumper] {types.Length}개 타입 정적 분석 시작...");

        var sorted = types
            .OrderBy(t => t.Namespace, StringComparer.Ordinal)
            .ThenBy(t => t.Name, StringComparer.Ordinal)
            .ThenBy(t => t.FullName, StringComparer.Ordinal)
            .ToArray();

        // 타입마다 독립적으로 분석할 수 있으므로 병렬로 처리하고, 결과 순서는 정렬 순서대로 유지한다.
        var watch = Stopwatch.StartNew();
        var analyzed = new TypeSignatureInfo?[sorted.Length];
        var parallel = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Environment.ProcessorCount };
        Parallel.For(0, sorted.Length, parallel, i =>
        {
            try
            {
                analyzed[i] = AnalyzeType(sorted[i]);
            }
            catch (Exception ex)
            {
                _log($"[내장 SignatureDumper] 타입 분석 경고 '{sorted[i].FullName}': {ex.Message}");
            }
        });
        var infos = analyzed.Where(i => i != null).Select(i => i!).ToList();
        long analyzeMs = watch.ElapsedMilliseconds;

        ct.ThrowIfCancellationRequested();
        watch.Restart();
        Directory.CreateDirectory(_options.OutputDirectory);
        int fileCount = WriteIndividualFiles(_options.OutputDirectory, infos, parallel, _options.FileWritten);
        long writeMs = watch.ElapsedMilliseconds;

        _log($"[내장 SignatureDumper] 완료: 총 {fileCount}개 C# 스켈레톤 소스 파일 생성 -> {_options.OutputDirectory} (분석 {analyzeMs}ms, 쓰기 {writeMs}ms)");
        if (_stripInterop)
        {
            _log($"[내장 SignatureDumper]   생략한 Il2CppInterop 내부 멤버: {_omittedInteropMembers:N0}개");
        }

        return new SignatureDumpResult
        {
            TypeCount = infos.Count,
            FileCount = fileCount,
            IsIl2CppInterop = isInterop,
            OmittedInteropMembers = _omittedInteropMembers,
            AnalyzeMilliseconds = analyzeMs,
            WriteMilliseconds = writeMs
        };
    }

    private static bool IsIl2CppInteropAssembly(Assembly asm)
    {
        try
        {
            return asm.GetReferencedAssemblies().Any(r => InteropRuntimeAssemblies.Contains(r.Name, StringComparer.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    private static bool IsInteropPlumbingType(Type t) =>
        t.IsNested && t.Name.StartsWith("MethodInfoStoreGeneric_", StringComparison.Ordinal);

    private static bool IsInteropPlumbingField(FieldInfo f) =>
        f.Name.StartsWith("NativeFieldInfoPtr_", StringComparison.Ordinal) ||
        f.Name.StartsWith("NativeMethodInfoPtr_", StringComparison.Ordinal);

    // Il2CppInterop 프록시의 (IntPtr pointer) 생성자와 정적 생성자는 런타임 연결용이다.
    private static bool IsInteropPlumbingConstructor(ConstructorInfo c)
    {
        if (c.IsStatic) return true;
        var parameters = c.GetParameters();
        return parameters.Length == 1 && parameters[0].ParameterType == typeof(IntPtr);
    }
}
