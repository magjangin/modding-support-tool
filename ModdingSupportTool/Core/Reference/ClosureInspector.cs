using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using ModdingSupportTool.Core.Detection;
using ModdingSupportTool.Core.Isil;

namespace ModdingSupportTool.Core.Reference;

public sealed record ClosureReport(string Text, bool IsError = false);

/// <summary>패치 생성기(HarmonyPatchGenerator)가 람다·클로저·코루틴·로컬 함수 패치를 만들 때 쓰는 구조화 정보.</summary>
public sealed record ClosureTargetInfo(
    bool IsMono,
    string AssemblyName,
    string OwnerNamespace,
    string OwnerDisplayName,
    string DeclaringFullName,
    string DeclaringDisplayName,
    string? NestedTypeName,
    string OriginalMethodName,
    string? ParentMethodName,
    string? InteropTypeName,
    string? InteropMethodName,
    bool MissingInInterop,
    bool RenamedInInterop,
    string ReturnType,
    IReadOnlyList<(string Name, string Type, string RefKind)> Parameters,
    bool IsStatic,
    bool IsStateMachine,
    string? StateMachineKind,
    string? Rva,
    int IcfSharingCount,
    IReadOnlyList<string> IcfPeers,
    IReadOnlyList<(string Name, string Type, string? Offset)> CapturedFields,
    MethodBodySummary? BodySummary);

/// <summary>Il2CppInterop 레퍼런스에서 이름을 찾은 결과. TypeResolved인데 Name이 없으면 Interop 어셈블리에 그 멤버가 없다는 뜻이다.</summary>
public readonly record struct InteropLookup(string? Name, bool TypeResolved);

/// <summary>
/// Il2Cpp 게임에서 기본 덤프(Il2CppInterop 시그니처)만으로 훅을 잡다 막혔을 때 쓰는 조회 도구.
/// Cpp2IL/Il2CppDumper DummyDll에서 메서드 하나(또는 타입 하나)에 딸린 람다·클로저·코루틴 상태 머신·로컬 함수를 찾아
/// RVA, 필드 오프셋, 같은 기계어를 공유하는(ICF) 다른 메서드, Il2CppInterop에서 쓰는 이름을 보여 준다.
/// 전체 덤프에 주소를 늘 붙이면 공용 코드 경고가 수천 줄 생기므로, 필요한 순간에 필요한 범위만 본다.
/// </summary>
public sealed partial class ClosureInspector : IDisposable
{
    // MelonLoader가 Il2CppAssemblies를 만들 때 Cpp2IL로 함께 생성하는 더미 어셈블리 폴더 후보들
    public static readonly string MelonLoaderCpp2IlOut = Path.Combine("Dependencies", "Il2CppAssemblyGenerator", "Cpp2IL", "cpp2il_out");
    private static readonly string[] RelativeCpp2IlOutPaths =
    {
        Path.Combine("Dependencies", "Il2CppAssemblyGenerator", "Cpp2IL", "cpp2il_out"),
        Path.Combine("Dependencies", "Cpp2IL", "cpp2il_out"),
        Path.Combine("Il2CppAssemblyGenerator", "Cpp2IL", "cpp2il_out"),
        Path.Combine("Il2CppAssemblyGenerator", "cpp2il_out"),
        "cpp2il_out"
    };

    // Il2CppDumper는 Il2CppDummyDll 어셈블리에, Cpp2IL은 각 어셈블리 안 Cpp2ILInjected 네임스페이스에 주소 속성을 정의한다.
    private static readonly string[] DummyAttributeNamespaces = { "Il2CppDummyDll", "Cpp2ILInjected" };

    // 이 횟수 이상 공유되는 주소는 빈 메서드·단순 반환 같은 공용 코드라 공유 상대를 나열하지 않는다.
    private const int CommonCodeThreshold = 20;
    private const int PeerListLimit = 6;

    private static readonly Dictionary<string, string> Keywords = new(StringComparer.Ordinal)
    {
        ["System.Void"] = "void", ["System.Boolean"] = "bool", ["System.Byte"] = "byte", ["System.SByte"] = "sbyte",
        ["System.Char"] = "char", ["System.Decimal"] = "decimal", ["System.Double"] = "double", ["System.Single"] = "float",
        ["System.Int32"] = "int", ["System.UInt32"] = "uint", ["System.Int64"] = "long", ["System.UInt64"] = "ulong",
        ["System.Int16"] = "short", ["System.UInt16"] = "ushort", ["System.String"] = "string", ["System.Object"] = "object"
    };

    private static readonly Regex InvalidIdentifierChars = new(@"[^A-Za-z0-9_]", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private sealed class CacheEntry
    {
        public readonly object OpLock = new();
        public readonly DateTime Stamp;
        public readonly ClosureInspector Inspector;
        private int _refCount = 1; // 캐시 자체의 참조 1

        public CacheEntry(DateTime stamp, ClosureInspector inspector)
        {
            Stamp = stamp;
            Inspector = inspector;
        }

        public void Acquire() => Interlocked.Increment(ref _refCount);

        public void Release()
        {
            if (Interlocked.Decrement(ref _refCount) == 0)
            {
                Inspector.Dispose();
            }
        }
    }

    private static readonly object CacheGate = new();
    private static readonly Dictionary<string, CacheEntry> Cache = new(StringComparer.OrdinalIgnoreCase);

    private readonly MetadataLoadContext _mlc;
    private readonly List<Assembly> _assemblies = new();
    private readonly List<string> _assemblyPaths = new();
    private readonly Dictionary<Assembly, Type[]> _types = new();
    private Dictionary<string, List<AddressEntry>>? _addressMap;
    private readonly DateTime _stamp;

    public string Directory { get; }
    public string Flavor { get; }
    public bool IsMono => Flavor == "Mono";

    // 같은 게임의 MelonLoader/Il2CppAssemblies. 있으면 토큰으로 실제 Interop 이름을 찾는다.
    private readonly string? _interopDirectory;
    private readonly Dictionary<string, InteropTokenMap?> _interopMaps = new(StringComparer.OrdinalIgnoreCase);

    // Mono IL 요약용 어셈블리 경로/리더 및 Il2Cpp ISIL 덤프 경로
    private readonly Dictionary<string, string> _assemblyPathByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MonoIlSummarizer?> _monoSummarizers = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _isilDirectory;

    private ClosureInspector(string directory, DateTime stamp)
    {
        Directory = directory;
        _stamp = stamp;

        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in System.IO.Directory.GetFiles(directory, "*.dll"))
        {
            string asmKey = Path.GetFileNameWithoutExtension(path);
            paths[asmKey] = path;
            _assemblyPathByName[asmKey] = path;
        }

        _mlc = new MetadataLoadContext(new SimpleNameResolver(paths), "mscorlib");
        foreach (string path in paths.Values.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                _assemblies.Add(_mlc.LoadFromAssemblyPath(path));
                _assemblyPaths.Add(path);
            }
            catch (Exception) { /* 메타데이터가 깨진 DLL은 건너뛴다 */ }
        }

        Flavor = paths.ContainsKey("Il2CppDummyDll") ? "Il2CppDumper"
            : _assemblies.Any(IsDummyAssembly) ? "Cpp2IL"
            : "Mono";

        string? melonLoader = GameLocator.Find(directory)?.MelonLoaderDirectory;
        string? interop = !IsMono && melonLoader != null ? Path.Combine(melonLoader, "Il2CppAssemblies") : null;
        _interopDirectory = interop != null && System.IO.Directory.Exists(interop) ? interop : null;
        _isilDirectory = !IsMono ? IsilLocator.FindIsilDirectory(directory, out _) : null;
    }

    public void Dispose() => _mlc.Dispose();

    private InteropTokenMap? GetInteropMap(Assembly dummyAssembly)
    {
        if (_interopDirectory == null) return null;
        string name = dummyAssembly.GetName().Name ?? "";
        if (!_interopMaps.TryGetValue(name, out var map)) _interopMaps[name] = map = InteropTokenMap.TryOpen(_interopDirectory, name);
        return map;
    }

    // Il2CppInterop은 더미 메서드의 [Token(Token = "0x6000123")] 값(il2cpp 런타임 토큰)으로 메서드를 찾는다. 더미 어셈블리 자체의 메타데이터 토큰과 다를 수 있다.
    private static int Il2CppToken(MethodBase m)
    {
        var values = ReadDummyAttribute(m, "TokenAttribute");
        if (values != null && values.TryGetValue("Token", out var text))
        {
            string hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text;
            if (int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int token)) return token;
        }
        return m.MetadataToken;
    }

    // ───────────────────────────── 폴더 찾기 ─────────────────────────────

    /// <summary>
    /// DummyDll 폴더 자체, Il2CppDumper 출력 폴더(DummyDll 하위 폴더), 게임 폴더(MelonLoader의 cpp2il_out) 중 무엇을 넣어도 더미 폴더를 찾는다.
    /// </summary>
    public static string? FindDummyDirectory(string? path, out string? problem)
    {
        problem = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            problem = "DummyDll 폴더나 게임 폴더가 필요합니다.";
            return null;
        }

        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex)
        {
            problem = $"경로 형식이 잘못됐습니다: {path} ({ex.Message})";
            return null;
        }

        string? dir = File.Exists(full) ? Path.GetDirectoryName(full) : full;
        if (dir == null || !System.IO.Directory.Exists(dir))
        {
            problem = $"경로가 없습니다: {path}";
            return null;
        }

        if (LooksLikeDummyFolder(dir)) return dir;
        string dumperOut = Path.Combine(dir, "DummyDll");
        if (LooksLikeDummyFolder(dumperOut)) return dumperOut;

        var game = GameLocator.Find(dir);
        if (game?.MelonLoaderDirectory != null)
        {
            foreach (var rel in RelativeCpp2IlOutPaths)
            {
                string candidate = Path.Combine(game.MelonLoaderDirectory, rel);
                if (LooksLikeDummyFolder(candidate)) return candidate;
            }
        }

        // Mono 게임이면 *_Data/Managed 폴더에서 컴파일러 생성 람다·클로저·코루틴 메타데이터와 IL을 직접 읽는다.
        if (game?.DataDirectory != null)
        {
            string managed = Path.Combine(game.DataDirectory, "Managed");
            if (LooksLikeDummyFolder(managed)) return managed;
        }

        problem = $"어셈블리 폴더(Il2Cpp DummyDll 또는 Mono Managed)를 찾지 못했습니다: {path}\n" +
                  $"- Il2Cpp: MelonLoader로 게임을 한 번 실행하면 <게임>/MelonLoader/{MelonLoaderCpp2IlOut.Replace('\\', '/')} 에 생성됩니다.\n" +
                  "- Il2CppDumper 출력 폴더(또는 DummyDll 하위 폴더)를 지정할 수도 있습니다.\n" +
                  "- Mono: 게임 폴더 또는 <게임>/*_Data/Managed 폴더를 지정하세요.";
        return null;
    }

    // 게임 코드가 asmdef로 나뉜 게임(PLATiNA LAB, Transiruby 등)은 Assembly-CSharp.dll이 없다. 그래서 mscorlib 옆에 다른 어셈블리가 있는지만 본다.
    // (Mono Managed 폴더도 여기를 통과하지만, Inspect에서 더미 주소 속성이 없다고 알려 준다)
    private static bool LooksLikeDummyFolder(string dir) =>
        System.IO.Directory.Exists(dir) && File.Exists(Path.Combine(dir, "mscorlib.dll")) &&
        System.IO.Directory.EnumerateFiles(dir, "*.dll").Skip(1).Any();

    /// <summary>같은 폴더를 연달아 조회할 때(MCP/CLI) 어셈블리와 주소 색인을 다시 만들지 않는다. 멀티 폴더 캐시를 유지하며 동시 호출과 교체 시 해제를 안전하게 직렬화한다.</summary>
    public static T Use<T>(string directory, Func<ClosureInspector, T> action)
    {
        string key = Path.GetFullPath(directory).TrimEnd('\\', '/');
        DateTime stamp = System.IO.Directory.GetLastWriteTimeUtc(key);

        CacheEntry entry;
        CacheEntry? evicted = null;
        lock (CacheGate)
        {
            if (!Cache.TryGetValue(key, out var existing) || existing.Stamp != stamp)
            {
                evicted = existing;
                var created = new ClosureInspector(key, stamp);
                entry = new CacheEntry(stamp, created);
                Cache[key] = entry;
            }
            else
            {
                entry = existing;
            }
            entry.Acquire();
        }

        // 캐시에서 내려간 이전 인스턴스는 다른 스레드가 다 쓴 뒤에만 Dispose된다.
        evicted?.Release();

        try
        {
            // MetadataLoadContext와 내부 캐시 Dictionary는 스레드 안전하지 않으므로 같은 폴더 조회만 직렬화한다.
            lock (entry.OpLock)
            {
                return action(entry.Inspector);
            }
        }
        finally
        {
            entry.Release();
        }
    }

    // ───────────────────────────── 조회 ─────────────────────────────

    /// <param name="typeQuery">타입 이름 (Il2CppInterop 이름 Il2Cpp.Foo, __c__DisplayClass2_0 형태도 받음). 메서드 없이 "Type.Method"로 줘도 된다.</param>
    /// <param name="method">원래 메서드 이름. 주면 그 메서드에서 생긴 람다·코루틴만 보여 준다.</param>
    /// <param name="interopLookup">기본 레퍼런스(Il2CppInterop 덤프)에서 (중첩 타입 표시 이름, 멤버 이름)으로 실제 Interop 전체 이름을 찾는 함수. 없으면 추정 이름만 낸다.</param>
    public ClosureReport Inspect(string typeQuery, string? method, string? assemblyName, Func<string, string?, InteropLookup>? interopLookup, int maxChars, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(typeQuery)) return new ClosureReport("type이 비어 있습니다.", true);

        string query = typeQuery.Trim();
        string? methodFilter = string.IsNullOrWhiteSpace(method) ? null : method.Trim();

        var matches = FindTypes(query, assemblyName);
        if (matches.Count == 0 && methodFilter == null)
        {
            int dot = query.LastIndexOf('.');
            if (dot > 0)
            {
                var split = FindTypes(query[..dot], assemblyName);
                if (split.Count > 0)
                {
                    matches = split;
                    methodFilter = query[(dot + 1)..];
                }
            }
        }

        if (matches.Count == 0)
        {
            return new ClosureReport($"'{query}' 타입을 어셈블리에서 찾지 못했습니다. ({Directory})\n" +
                                     "네임스페이스 포함 이름이나 단순 이름을 써 보세요. 다른 어셈블리라면 assembly를 지정하세요.", true);
        }
        if (matches.Count > 1)
        {
            return new ClosureReport($"'{query}'에 해당하는 타입이 {matches.Count}개입니다. 네임스페이스 포함 이름으로 지정하세요:\n" +
                                     string.Join("\n", matches.Take(20).Select(t => $"  {DisplayFullName(t)}  ({t.Assembly.GetName().Name})")), true);
        }

        var type = matches[0];
        ct.ThrowIfCancellationRequested();
        var map = IsMono ? new Dictionary<string, List<AddressEntry>>(StringComparer.OrdinalIgnoreCase) : GetAddressMap(ct);
        var writer = new ReportWriter(this, map, interopLookup);

        if (IsCompilerGeneratedName(type.Name))
        {
            writer.WriteGeneratedType(type, methodFilter, header: true);
        }
        else
        {
            writer.WriteOwner(type, methodFilter);
        }

        string text = writer.Finish();
        if (maxChars > 0 && text.Length > maxChars)
        {
            text = TextCut.Head(text, maxChars) + $"\n(… {maxChars:N0}자에서 잘림. method로 범위를 좁히세요)";
        }
        return new ClosureReport(text);
    }

    internal MethodBodySummary? SummarizeBody(MethodBase method, Type declaring)
    {
        if (IsMono)
        {
            string asmName = declaring.Assembly.GetName().Name ?? "";
            if (!_monoSummarizers.TryGetValue(asmName, out var summarizer))
            {
                _monoSummarizers[asmName] = summarizer = _assemblyPathByName.TryGetValue(asmName, out var path)
                    ? MonoIlSummarizer.TryOpen(path)
                    : null;
            }
            return summarizer?.Summarize(method.MetadataToken);
        }

        if (_isilDirectory != null)
        {
            return IsilInspector.TrySummarizeMethod(_isilDirectory, DisplayFullName(declaring), method.Name);
        }
        return null;
    }

    /// <summary>
    /// 타입의 모든 필드(인스턴스·정적)와 Cpp2IL/Il2CppDumper가 매긴 FieldOffset("0x...")을 돌려준다.
    /// </summary>
    public IReadOnlyList<(string Name, string Type, string? Offset)> GetFieldOffsets(string typeQuery, string? assemblyName = null)
    {
        var matches = FindTypes(typeQuery.Trim(), assemblyName);
        if (matches.Count == 0)
        {
            int dot = typeQuery.LastIndexOf('.');
            if (dot > 0) matches = FindTypes(typeQuery[..dot].Trim(), assemblyName);
        }
        if (matches.Count == 0) return Array.Empty<(string, string, string?)>();

        var type = matches[0];
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        var fields = type.GetFields(flags);
        var list = new List<(string Name, string Type, string? Offset)>();
        foreach (var f in fields)
        {
            list.Add((f.Name, FormatType(f.FieldType), GetFieldOffset(f)));
        }
        return list;
    }

    // 더미 mscorlib은 공개 키 토큰이 비어 있어 참조 쪽(b77a5c561934e089)과 맞지 않는다. PathAssemblyResolver는 토큰까지 비교해 거부하므로 단순 이름으로만 찾는다.
    private sealed class SimpleNameResolver : MetadataAssemblyResolver
    {
        private readonly Dictionary<string, string> _paths;

        public SimpleNameResolver(Dictionary<string, string> paths) => _paths = paths;

        public override Assembly? Resolve(MetadataLoadContext context, AssemblyName assemblyName) =>
            assemblyName.Name != null && _paths.TryGetValue(assemblyName.Name, out var path) ? context.LoadFromAssemblyPath(path) : null;
    }
}
