using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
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
public sealed class ClosureInspector : IDisposable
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

    private static readonly Regex InvalidIdentifierChars = new(@"[^A-Za-z0-9_]", RegexOptions.Compiled);

    private static readonly object CacheGate = new();
    private static readonly ConcurrentDictionary<string, (DateTime Stamp, ClosureInspector Inspector)> Cache = new(StringComparer.OrdinalIgnoreCase);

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
            if (int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out int token)) return token;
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

    /// <summary>같은 폴더를 연달아 조회할 때(MCP/CLI) 어셈블리와 주소 색인을 다시 만들지 않는다. 멀티 폴더 캐시를 유지한다.</summary>
    public static T Use<T>(string directory, Func<ClosureInspector, T> action)
    {
        string key = Path.GetFullPath(directory).TrimEnd('\\', '/');
        DateTime stamp = System.IO.Directory.GetLastWriteTimeUtc(key);

        ClosureInspector inspector;
        lock (CacheGate)
        {
            if (!Cache.TryGetValue(key, out var entry) || entry.Stamp != stamp)
            {
                entry.Inspector?.Dispose();
                var created = new ClosureInspector(key, stamp);
                Cache[key] = (stamp, created);
                inspector = created;
            }
            else
            {
                inspector = entry.Inspector;
            }
        }

        return action(inspector);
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
            text = text[..maxChars] + $"\n(… {maxChars:N0}자에서 잘림. method로 범위를 좁히세요)";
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
    /// 람다·클로저·코루틴·로컬 함수 하나의 구조화 정보를 조회한다(패치 코드 생성용).
    /// typeQuery는 소유 타입("Foo") 또는 중첩 클로저 타입("Foo.<>c__DisplayClass12_0", "Il2Cpp.Foo.__c__DisplayClass12_0")을 받는다.
    /// </summary>
    public (IReadOnlyList<ClosureTargetInfo> Targets, string? Error) ResolveClosureTargets(
        string typeQuery,
        string methodQuery,
        string? assemblyName,
        Func<string, string?, InteropLookup>? interopLookup,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(typeQuery) || string.IsNullOrWhiteSpace(methodQuery))
        {
            return (Array.Empty<ClosureTargetInfo>(), "type과 method가 필요합니다.");
        }

        var matches = FindTypes(typeQuery.Trim(), assemblyName);
        if (matches.Count == 0)
        {
            return (Array.Empty<ClosureTargetInfo>(), $"'{typeQuery}' 타입을 {Flavor} 어셈블리에서 찾지 못했습니다. ({Directory})");
        }
        if (matches.Count > 1)
        {
            return (Array.Empty<ClosureTargetInfo>(), $"'{typeQuery}'에 해당하는 타입이 {matches.Count}개입니다. 네임스페이스 포함 이름으로 지정하세요:\n" +
                string.Join("\n", matches.Take(10).Select(t => $"  {DisplayFullName(t)} ({t.Assembly.GetName().Name})")));
        }

        var type = matches[0];
        var map = IsMono ? new Dictionary<string, List<AddressEntry>>(StringComparer.OrdinalIgnoreCase) : GetAddressMap(ct);
        string wantedMethod = methodQuery.Trim();
        string mangledWanted = Mangle(wantedMethod);

        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var found = new List<(Type Declaring, MethodBase Method)>();

        void CollectFrom(Type t)
        {
            IEnumerable<MethodBase> ms;
            try { ms = t.GetMethods(All).Cast<MethodBase>(); }
            catch (Exception) { return; }

            foreach (var m in ms)
            {
                if (string.Equals(m.Name, wantedMethod, StringComparison.Ordinal) ||
                    string.Equals(Mangle(m.Name), mangledWanted, StringComparison.OrdinalIgnoreCase))
                {
                    found.Add((t, m));
                    continue;
                }

                // Il2CppInterop 개명된 이름(Method_Internal_..._PDM_0)으로 직접 지정한 경우도 토큰 매핑으로 찾는다.
                if (!IsMono && GetInteropMap(t.Assembly) is { } imap && imap.Resolve(Il2CppToken(m)) is { } hit &&
                    string.Equals(hit.MethodName, wantedMethod, StringComparison.OrdinalIgnoreCase))
                {
                    found.Add((t, m));
                }
            }
        }

        CollectFrom(type);
        if (found.Count == 0 && !IsCompilerGeneratedName(type.Name))
        {
            // 소유 타입을 넘기고 method로 람다/클로저 메서드명을 넘긴 경우 중첩 컴파일러 생성 타입도 검색한다.
            Type[] nested;
            try { nested = type.GetNestedTypes(All); }
            catch (Exception) { nested = Array.Empty<Type>(); }

            foreach (var n in nested.Where(n => IsCompilerGeneratedName(n.Name)))
            {
                CollectFrom(n);
            }
        }

        if (found.Count == 0)
        {
            return (Array.Empty<ClosureTargetInfo>(), $"'{DisplayFullName(type)}' (및 중첩 클로저)에서 '{wantedMethod}' 메서드를 찾지 못했습니다. 먼저 inspect_closures로 정확한 이름을 확인하세요.");
        }

        var results = new List<ClosureTargetInfo>();
        foreach (var (declaring, m) in found)
        {
            Type owner = declaring;
            while (owner.IsNested && owner.DeclaringType != null && IsCompilerGeneratedName(owner.Name))
            {
                owner = owner.DeclaringType;
            }

            string ownerNs = owner.Namespace ?? "";
            Type nsHolder = owner;
            while (nsHolder.IsNested && nsHolder.DeclaringType != null) nsHolder = nsHolder.DeclaringType;
            ownerNs = nsHolder.Namespace ?? "";

            string? nestedName = ReferenceEquals(declaring, owner) ? null : StripArity(declaring.Name);
            string retType = m is MethodInfo mi ? FormatType(mi.ReturnType) : "void";
            var parameters = new List<(string Name, string Type, string RefKind)>();
            try
            {
                foreach (var p in m.GetParameters())
                {
                    string refKind = p.IsOut ? "out" : p.IsIn ? "in" : p.ParameterType.IsByRef ? "ref" : "";
                    parameters.Add((p.Name ?? $"arg{p.Position}", FormatType(p.ParameterType), refKind));
                }
            }
            catch (Exception) { }

            string? rva = IsMono ? null : GetRva(m);
            int icfCount = 0;
            var icfPeers = new List<string>();
            if (rva != null && map.TryGetValue(rva, out var sharing) && sharing.Count > 1)
            {
                icfCount = sharing.Count;
                string self = m.Module.Assembly.GetName().Name ?? "";
                icfPeers = sharing.Where(p => !(p.Token == m.MetadataToken && p.Assembly == self))
                    .Select(p => p.Assembly.StartsWith("Assembly-CSharp", StringComparison.OrdinalIgnoreCase) ? p.Display : $"[{p.Assembly}] {p.Display}")
                    .Distinct()
                    .Take(PeerListLimit)
                    .ToList();
            }

            string? interopType = null;
            string? interopMethod = null;
            bool missingInInterop = false;
            bool renamedInInterop = false;
            if (!IsMono)
            {
                string displayMangled = Mangle(DisplayName(declaring));
                string memberMangled = m.Name == ".ctor" ? ".ctor" : Mangle(m.Name);
                var imap = GetInteropMap(declaring.Assembly);
                if (imap != null)
                {
                    if (imap.Resolve(Il2CppToken(m)) is { } hit)
                    {
                        interopType = hit.TypeName;
                        interopMethod = hit.MethodName;
                        renamedInInterop = m.Name.Contains('|') || (!string.Equals(hit.MethodName, memberMangled, StringComparison.Ordinal) && m.Name != ".ctor");
                    }
                    else
                    {
                        missingInInterop = true;
                    }
                }
                else if (interopLookup != null && interopLookup(displayMangled, memberMangled).Name is { } full)
                {
                    int lastDot = full.LastIndexOf('.');
                    if (lastDot > 0)
                    {
                        interopType = full[..lastDot];
                        interopMethod = full[(lastDot + 1)..];
                    }
                }
                else
                {
                    string guessNs = ownerNs.StartsWith("UnityEngine", StringComparison.Ordinal) || ownerNs.StartsWith("Unity.", StringComparison.Ordinal)
                        ? ownerNs
                        : (ownerNs.Length == 0 ? "Il2Cpp" : "Il2Cpp" + ownerNs);
                    interopType = guessNs + "." + displayMangled;
                    interopMethod = memberMangled;
                }
            }

            var fields = new List<(string Name, string Type, string? Offset)>();
            try
            {
                foreach (var f in declaring.GetFields(All).Where(f => !f.IsLiteral && !f.IsStatic))
                {
                    fields.Add((f.Name, FormatType(f.FieldType), IsMono ? null : GetFieldOffset(f)));
                }
            }
            catch (Exception) { }

            bool isSm = IsStateMachineType(declaring);
            string? smKind = isSm ? GetStateMachineKind(declaring) : null;
            string? parentMethod = ParentMethodName(m.Name) ?? ParentMethodName(declaring.Name);

            results.Add(new ClosureTargetInfo(
                IsMono,
                declaring.Assembly.GetName().Name ?? "",
                ownerNs,
                DisplayName(owner),
                DisplayFullName(declaring),
                DisplayName(declaring),
                nestedName,
                m.Name,
                string.IsNullOrEmpty(parentMethod) ? null : parentMethod,
                interopType,
                interopMethod,
                missingInInterop,
                renamedInInterop,
                retType,
                parameters,
                m.IsStatic,
                isSm,
                smKind,
                rva,
                icfCount,
                icfPeers,
                fields,
                SummarizeBody(m, declaring)));
        }

        return (results, null);
    }

    private static bool IsStateMachineType(Type t)
    {
        try
        {
            return t.GetInterfaces().Any(i =>
                i.FullName is "System.Runtime.CompilerServices.IAsyncStateMachine" or "System.Collections.IEnumerator");
        }
        catch (Exception) { return false; }
    }

    private static string GetStateMachineKind(Type t)
    {
        try
        {
            if (t.GetInterfaces().Any(i => i.FullName == "System.Runtime.CompilerServices.IAsyncStateMachine")) return "async 상태 머신";
        }
        catch (Exception) { }
        return "코루틴/이터레이터 상태 머신";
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

    private List<Type> FindTypes(string query, string? assemblyName)
    {
        // Il2CppInterop 이름(Il2Cpp.Foo, Il2CppRhythmGame.Foo, Foo.__c__DisplayClass2_0)도 원래 이름과 맞도록 식별자 밖 문자를 _로 바꿔 비교한다.
        // 제네릭 표기(ListViewerBase<T>, ListViewerBase`1)는 떼고 비교한다. 비교 키도 arity를 뗀 이름이다.
        string plain = Regex.Replace(query, @"<[^<>]*>|`\d+", "");
        while (plain != (plain = Regex.Replace(plain, @"<[^<>]*>", ""))) { }
        var variants = new List<string> { query, plain };
        foreach (string q in new[] { query, plain })
        {
            if (q.StartsWith("Il2Cpp.", StringComparison.Ordinal)) variants.Add(q["Il2Cpp.".Length..]);
            else if (q.StartsWith("Il2Cpp", StringComparison.Ordinal) && q.Contains('.')) variants.Add(q["Il2Cpp".Length..]);
        }
        var wanted = variants.Select(Mangle).Distinct().ToList();

        IEnumerable<Assembly> scope = _assemblies;
        if (!string.IsNullOrWhiteSpace(assemblyName))
        {
            // HighendGames.GamePlatform.Steam처럼 점이 든 이름에서 GetFileNameWithoutExtension은 ".Steam"을 확장자로 잘라 버린다. .dll만 뗀다.
            string name = assemblyName.Trim();
            if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            scope = _assemblies.Where(a => string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            // 게임 코드를 먼저 본다. 거기 없을 때만 전체 어셈블리를 본다.
            var game = _assemblies.Where(a => a.GetName().Name?.StartsWith("Assembly-CSharp", StringComparison.OrdinalIgnoreCase) == true).ToList();
            var inGame = MatchTypes(game, wanted);
            if (inGame.Count > 0) return NarrowByArity(inGame, query);
        }
        return NarrowByArity(MatchTypes(scope, wanted), query);
    }

    // BTask와 BTask<T>처럼 제네릭 인자만 다른 타입은 arity를 떼면 이름이 같다. 입력에 적힌 제네릭 인자 수(없으면 0)로 고른다.
    private static List<Type> NarrowByArity(List<Type> hits, string query)
    {
        if (hits.Count < 2) return hits;
        int wantedArity = 0;
        var tick = Regex.Match(query, @"`(\d+)$");
        if (tick.Success) wantedArity = int.Parse(tick.Groups[1].Value);
        else
        {
            int open = query.LastIndexOf('<');
            if (open > 0 && query.EndsWith('>')) wantedArity = query[open..].Count(c => c == ',') + 1;
        }
        var narrowed = hits.Where(t => OwnArity(t) == wantedArity).ToList();
        return narrowed.Count > 0 ? narrowed : hits;
    }

    private static int OwnArity(Type t)
    {
        int tick = t.Name.IndexOf('`');
        return tick >= 0 && int.TryParse(t.Name[(tick + 1)..], out int n) ? n : 0;
    }

    private List<Type> MatchTypes(IEnumerable<Assembly> assemblies, List<string> wanted)
    {
        var all = assemblies.SelectMany(GetTypes).ToList();
        foreach (var comparison in new[] { StringComparison.Ordinal, StringComparison.OrdinalIgnoreCase })
        {
            foreach (Func<Type, string> key in new Func<Type, string>[] { DisplayFullName, DisplayName, t => StripArity(t.Name) })
            {
                var hits = all.Where(t => wanted.Any(w => string.Equals(Mangle(key(t)), w, comparison))).ToList();
                if (hits.Count > 0) return hits;
            }
        }
        return new List<Type>();
    }

    // ───────────────────────────── 주소 색인 (ICF) ─────────────────────────────

    // 모든 어셈블리의 메서드를 RVA로 묶는다. ICF는 GameAssembly.dll 전체에서 일어나므로 UnityEngine·mscorlib 메서드와도 겹친다.
    // MetadataLoadContext로 메서드마다 속성을 읽으면 큰 게임에서 15초가 넘게 걸려서, 메타데이터 테이블을 직접 병렬로 읽는다.
    private Dictionary<string, List<AddressEntry>> GetAddressMap(CancellationToken ct)
    {
        if (_addressMap != null) return _addressMap;

        var perAssembly = new ConcurrentBag<List<(string Rva, AddressEntry Entry)>>();
        Parallel.ForEach(_assemblyPaths.Where(File.Exists),
            new ParallelOptions { CancellationToken = ct },
            path => perAssembly.Add(AddressIndexer.Index(path)));

        var map = new Dictionary<string, List<AddressEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rva, entry) in perAssembly.SelectMany(x => x))
        {
            if (!map.TryGetValue(rva, out var list)) map[rva] = list = new List<AddressEntry>();
            list.Add(entry);
        }
        return _addressMap = map;
    }

    private sealed record AddressEntry(string Assembly, int Token, string Display);

    private static class AddressIndexer
    {
        public static List<(string, AddressEntry)> Index(string path)
        {
            var result = new List<(string, AddressEntry)>();
            try
            {
                using var stream = File.OpenRead(path);
                using var pe = new PEReader(stream);
                if (!pe.HasMetadata) return result;
                var md = pe.GetMetadataReader();
                if (!md.IsAssembly) return result;
                string asmName = md.GetString(md.GetAssemblyDefinition().Name);
                var isAddressCtor = new Dictionary<EntityHandle, bool>();
                var provider = new StringTypeProvider();

                foreach (var typeHandle in md.TypeDefinitions)
                {
                    var typeDef = md.GetTypeDefinition(typeHandle);
                    string? typeName = null;
                    foreach (var methodHandle in typeDef.GetMethods())
                    {
                        var methodDef = md.GetMethodDefinition(methodHandle);
                        foreach (var attrHandle in methodDef.GetCustomAttributes())
                        {
                            var attr = md.GetCustomAttribute(attrHandle);
                            if (!isAddressCtor.TryGetValue(attr.Constructor, out bool isAddress))
                            {
                                isAddressCtor[attr.Constructor] = isAddress = IsAddressAttribute(md, attr.Constructor);
                            }
                            if (!isAddress) continue;

                            string? rva = null;
                            try
                            {
                                var value = attr.DecodeValue(provider);
                                foreach (var arg in value.NamedArguments)
                                {
                                    if (arg.Name == "RVA") rva = arg.Value?.ToString();
                                }
                            }
                            catch (Exception) { /* 형식이 다른 속성은 건너뛴다 */ }

                            if (string.IsNullOrEmpty(rva) || rva == "-1" || rva == "0x0") break;
                            typeName ??= TypeDisplay(md, typeHandle);
                            string name = md.GetString(methodDef.Name);
                            result.Add((rva, new AddressEntry(asmName, MetadataTokens.GetToken(methodHandle), $"{typeName}.{name}")));
                            break;
                        }
                    }
                }
            }
            catch (Exception)
            {
                // 메타데이터가 깨진 DLL은 공유 주소 집계에서 뺀다.
            }
            return result;
        }

        private static bool IsAddressAttribute(MetadataReader md, EntityHandle ctor)
        {
            StringHandle name, ns;
            switch (ctor.Kind)
            {
                case HandleKind.MethodDefinition:
                    var declaring = md.GetTypeDefinition(md.GetMethodDefinition((MethodDefinitionHandle)ctor).GetDeclaringType());
                    name = declaring.Name; ns = declaring.Namespace;
                    break;
                case HandleKind.MemberReference:
                    var parent = md.GetMemberReference((MemberReferenceHandle)ctor).Parent;
                    if (parent.Kind == HandleKind.TypeReference)
                    {
                        var tr = md.GetTypeReference((TypeReferenceHandle)parent);
                        name = tr.Name; ns = tr.Namespace;
                    }
                    else if (parent.Kind == HandleKind.TypeDefinition)
                    {
                        var td = md.GetTypeDefinition((TypeDefinitionHandle)parent);
                        name = td.Name; ns = td.Namespace;
                    }
                    else return false;
                    break;
                default:
                    return false;
            }
            return md.StringComparer.Equals(name, "AddressAttribute") && Array.IndexOf(DummyAttributeNamespaces, md.GetString(ns)) >= 0;
        }

        // DisplayFullName과 같은 표기: 네임스페이스.Outer.Inner (제네릭 arity 제거)
        private static string TypeDisplay(MetadataReader md, TypeDefinitionHandle handle)
        {
            var parts = new List<string>();
            var current = handle;
            string ns = "";
            while (!current.IsNil)
            {
                var td = md.GetTypeDefinition(current);
                parts.Add(StripArity(md.GetString(td.Name)));
                ns = md.GetString(td.Namespace);
                current = td.GetDeclaringType();
            }
            parts.Reverse();
            string name = string.Join(".", parts);
            return ns.Length > 0 ? ns + "." + name : name;
        }
    }

    private sealed class StringTypeProvider : ICustomAttributeTypeProvider<string>
    {
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();
        public string GetSystemType() => "System.Type";
        public string GetSZArrayType(string elementType) => elementType + "[]";
        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => reader.GetString(reader.GetTypeDefinition(handle).Name);
        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => reader.GetString(reader.GetTypeReference(handle).Name);
        public string GetTypeFromSerializedName(string name) => name;
        public PrimitiveTypeCode GetUnderlyingEnumType(string type) => PrimitiveTypeCode.Int32;
        public bool IsSystemType(string type) => type == "System.Type";
    }

    private Type[] GetTypes(Assembly asm)
    {
        if (_types.TryGetValue(asm, out var cached)) return cached;
        Type[] types;
        try { types = asm.GetTypes(); }
        catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).Select(t => t!).ToArray(); }
        catch (Exception) { types = Array.Empty<Type>(); }
        return _types[asm] = types;
    }

    // ───────────────────────────── 더미 속성 ─────────────────────────────

    private static bool IsDummyAssembly(Assembly asm)
    {
        try
        {
            if (asm.GetReferencedAssemblies().Any(r => string.Equals(r.Name, "Il2CppDummyDll", StringComparison.OrdinalIgnoreCase))) return true;
            return asm.GetType("Cpp2ILInjected.AddressAttribute", false) != null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // [Address(RVA = "0x..", Offset = "0x..")] 같은 더미 속성의 이름 붙은 인자를 속성을 만들지 않고 메타데이터로만 읽는다.
    private static Dictionary<string, string>? ReadDummyAttribute(MemberInfo member, string attributeName)
    {
        IList<CustomAttributeData> data;
        try { data = member.GetCustomAttributesData(); }
        catch (Exception) { return null; }

        foreach (var attr in data)
        {
            Type attrType;
            try { attrType = attr.AttributeType; }
            catch (Exception) { continue; }
            if (attrType.Name != attributeName || Array.IndexOf(DummyAttributeNamespaces, attrType.Namespace) < 0) continue;

            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var arg in attr.NamedArguments) values[arg.MemberName] = arg.TypedValue.Value?.ToString() ?? string.Empty;
            return values;
        }
        return null;
    }

    private static string? GetRva(MethodBase m)
    {
        var values = ReadDummyAttribute(m, "AddressAttribute");
        if (values == null || !values.TryGetValue("RVA", out var rva) || rva.Length == 0 || rva == "-1" || rva == "0x0") return null;
        return rva;
    }

    private static string? GetFieldOffset(FieldInfo f)
    {
        var values = ReadDummyAttribute(f, "FieldOffsetAttribute");
        return values != null && values.TryGetValue("Offset", out var offset) && offset.Length > 0 ? offset : null;
    }

    // ───────────────────────────── 이름 ─────────────────────────────

    internal static bool IsCompilerGeneratedName(string name) => name.StartsWith("<", StringComparison.Ordinal);

    /// <summary>Il2CppInterop이 원래 이름의 식별자 밖 문자(&lt; &gt; | 등)를 _로 바꾸는 규칙을 흉내 낸다. (예: &lt;Start&gt;b__5_0 → _Start_b__5_0)</summary>
    internal static string Mangle(string name) => InvalidIdentifierChars.Replace(name.Replace('+', '.'), m => m.Value == "." ? "." : "_");

    // <Start>b__5_0 → Start, <<Start>g__Local|5_0>b__1 → Start, <>c → "" (특정 메서드에 속하지 않음)
    internal static string? ParentMethodName(string name)
    {
        if (!IsCompilerGeneratedName(name)) return null;
        int depth = 0;
        for (int i = 0; i < name.Length; i++)
        {
            if (name[i] == '<') depth++;
            else if (name[i] == '>' && --depth == 0)
            {
                string inner = name[1..i];
                return IsCompilerGeneratedName(inner) ? ParentMethodName(inner) : inner;
            }
        }
        return null;
    }

    private static string StripArity(string name)
    {
        int tick = name.IndexOf('`');
        return tick >= 0 ? name[..tick] : name;
    }

    internal static string DisplayName(Type t) =>
        t.IsNested && t.DeclaringType != null ? DisplayName(t.DeclaringType) + "." + StripArity(t.Name) : StripArity(t.Name);

    internal static string DisplayFullName(Type t)
    {
        Type outer = t;
        while (outer.IsNested && outer.DeclaringType != null) outer = outer.DeclaringType;
        return string.IsNullOrEmpty(outer.Namespace) ? DisplayName(t) : outer.Namespace + "." + DisplayName(t);
    }

    internal static string FormatType(Type t)
    {
        try
        {
            if (t.IsByRef) return FormatType(t.GetElementType()!);
            if (t.IsPointer) return FormatType(t.GetElementType()!) + "*";
            if (t.IsArray) return FormatType(t.GetElementType()!) + "[" + new string(',', t.GetArrayRank() - 1) + "]";
            if (t.IsGenericParameter) return t.Name;
            if (!t.IsGenericType && t.FullName != null && Keywords.TryGetValue(t.FullName, out var keyword)) return keyword;
            string name = StripArity(t.Name);
            if (t.IsGenericType) name += "<" + string.Join(", ", t.GetGenericArguments().Select(FormatType)) + ">";
            return name;
        }
        catch (Exception)
        {
            return t.Name;
        }
    }

    // ───────────────────────────── 출력 ─────────────────────────────

    private sealed class ReportWriter
    {
        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        private readonly ClosureInspector _owner;
        private readonly Dictionary<string, List<AddressEntry>> _map;
        private readonly Func<string, string?, InteropLookup>? _interopLookup;
        private readonly StringBuilder _sb = new();
        private bool _sawSharedAddress;
        private bool _sawStateMachine;
        private bool _sawMissingInInterop;
        private bool _sawRenamed;
        private bool _sawGuess;
        private bool _sawLocalFunctionGuess;
        private int _items;

        public ReportWriter(ClosureInspector owner, Dictionary<string, List<AddressEntry>> map, Func<string, string?, InteropLookup>? interopLookup)
        {
            _owner = owner;
            _map = map;
            _interopLookup = interopLookup;
        }

        public void WriteOwner(Type type, string? methodFilter)
        {
            WriteHeader(type, methodFilter);

            var methods = SafeMethods(type);
            if (methodFilter != null)
            {
                var originals = methods.Where(m => NameEquals(m.Name, methodFilter) || (methodFilter is ".ctor" or "ctor" && m is ConstructorInfo)).ToList();
                if (originals.Count > 0)
                {
                    _sb.AppendLine("원래 메서드:");
                    foreach (var m in originals) WriteMethod(m, "  ", type);
                    _sb.AppendLine();
                }
            }

            // 람다가 this만 캡처하면 클로저 클래스 없이 소유 타입의 인스턴스 메서드(<X>b__N_M)로 생긴다. 로컬 함수(<X>g__Name|N_M)도 여기 있다.
            var ownMembers = methods.Where(m => IsCompilerGeneratedName(m.Name) && Matches(m.Name, methodFilter)).ToList();
            if (ownMembers.Count > 0)
            {
                _sb.AppendLine($"소유 타입에 직접 생긴 람다·로컬 함수 ({DisplayName(type)}):");
                foreach (var m in ownMembers) WriteMethod(m, "  ", type);
                _sb.AppendLine();
                _items++;
            }

            Type[] nested;
            try { nested = type.GetNestedTypes(All); }
            catch (Exception) { nested = Array.Empty<Type>(); }

            foreach (var n in nested.Where(n => IsCompilerGeneratedName(n.Name)).OrderBy(n => n.Name, StringComparer.Ordinal))
            {
                WriteGeneratedType(n, methodFilter, header: false);
            }

            if (_items == 0)
            {
                _sb.AppendLine(methodFilter != null
                    ? $"'{methodFilter}'에서 생긴 람다·클로저·코루틴이 없습니다. (메서드 이름 철자를 확인하거나 method 없이 타입 전체를 보세요)"
                    : "컴파일러가 만든 람다·클로저·코루틴이 없습니다.");
            }
        }

        public void WriteGeneratedType(Type type, string? methodFilter, bool header)
        {
            if (header) WriteHeader(type, methodFilter);

            bool stateMachine = IsStateMachine(type);
            var methods = SafeMethods(type).Where(m => m is not ConstructorInfo).ToList();

            List<MethodBase> shown;
            if (stateMachine)
            {
                // 코루틴/async 본문은 MoveNext에 있다. 나머지(IEnumerator.Reset, get_Current 등)는 훅 대상이 아니다.
                if (!header && !Matches(type.Name, methodFilter)) return;
                shown = methods.Where(m => m.Name == "MoveNext").ToList();
            }
            else
            {
                shown = methods.Where(m => header || Matches(m.Name, methodFilter)).ToList();
                if (!header && methodFilter != null && shown.Count == 0) return;
                // <>c는 메서드에 딸리지 않은 정적 람다 모음이라 필터 없이 볼 때 람다만 보여 준다.
                if (!header && methodFilter == null) shown = shown.Where(m => IsCompilerGeneratedName(m.Name)).ToList();
                if (!header && shown.Count == 0) return;
            }

            string kind = stateMachine ? StateMachineKind(type)
                : type.Name.StartsWith("<>c__DisplayClass", StringComparison.Ordinal) ? "클로저(캡처 변수 보관)"
                : type.Name == "<>c" || type.Name.StartsWith("<>c__", StringComparison.Ordinal) ? "정적 람다 모음"
                : "컴파일러 생성 타입";
            string parent = ParentMethodName(type.Name) is { Length: > 0 } p ? $" ← {p}()" : "";

            _sb.AppendLine($"[{kind}] {DisplayName(type)}{parent}");
            if (_owner.IsMono)
            {
                string ownerName = type.DeclaringType != null ? DisplayName(type.DeclaringType) : DisplayName(type);
                _sb.AppendLine($"  Harmony 타입: AccessTools.Inner(typeof({ownerName}), \"{StripArity(type.Name)}\")");
            }
            else
            {
                _sb.AppendLine($"  Interop 타입: {InteropTypeName(type)}");
            }
            if (stateMachine) _sawStateMachine = true;

            var fields = SafeFields(type);
            if (fields.Count > 0)
            {
                string label = stateMachine ? "상태·지역 변수" : "필드";
                _sb.AppendLine($"  {label}: " + string.Join(", ", fields.Select(f => $"{FormatType(f.FieldType)} {f.Name}" + (!_owner.IsMono && GetFieldOffset(f) is { } o ? $" @{o}" : ""))));
            }

            foreach (var m in shown) WriteMethod(m, "  ", type);
            _sb.AppendLine();
            _items++;
        }

        private void WriteHeader(Type type, string? methodFilter)
        {
            string sourceLabel = _owner.IsMono ? "Mono Managed" : $"{_owner.Flavor} DummyDll";
            _sb.AppendLine($"{DisplayFullName(type)}" + (methodFilter != null ? $" · {methodFilter}()" : "") +
                           $"  ({type.Assembly.GetName().Name}, {sourceLabel}: {_owner.Directory})");
            _sb.AppendLine();
        }

        private void WriteMethod(MethodBase m, string indent, Type declaring)
        {
            string ret = m is MethodInfo mi ? FormatType(mi.ReturnType) + " " : "";
            string parameters;
            try { parameters = string.Join(", ", m.GetParameters().Select(p => $"{FormatType(p.ParameterType)} {p.Name}")); }
            catch (Exception) { parameters = "?"; }

            string name = m is ConstructorInfo ? ".ctor" : m.Name;
            string? rva = _owner.IsMono ? null : GetRva(m);
            string rvaSuffix = _owner.IsMono ? "" : $"  RVA {rva ?? "없음"}";
            _sb.AppendLine($"{indent}{(m.IsStatic ? "static " : "")}{ret}{name}({parameters}){rvaSuffix}");

            bool isGeneratedTarget = IsCompilerGeneratedName(m.Name) || IsCompilerGeneratedName(declaring.Name);
            if (isGeneratedTarget)
            {
                if (_owner.IsMono)
                {
                    _sb.AppendLine($"{indent}  Harmony 대상: {DisplayFullName(declaring)} → \"{name}\"  (generate_harmony_patch로 TargetMethod() 코드 생성 가능)");
                }
                else
                {
                    _sb.AppendLine($"{indent}  Interop: {InteropMemberName(m, declaring, name)}");
                }

                if (_owner.SummarizeBody(m, declaring) is { } summary)
                {
                    string tag = _owner.IsMono ? "IL 요약" : "ISIL 요약";
                    _sb.AppendLine($"{indent}  {tag}: {summary.FormatOneLine()}");
                }
            }

            if (m is MethodInfo method && FindStateMachine(method) is { } sm)
            {
                var moveNext = SafeMethods(sm).FirstOrDefault(x => x.Name == "MoveNext");
                if (_owner.IsMono)
                {
                    _sb.AppendLine($"{indent}  → 본문은 {DisplayName(sm)}.MoveNext");
                }
                else
                {
                    _sb.AppendLine($"{indent}  → 본문은 {DisplayName(sm)}.MoveNext  RVA {(moveNext != null ? GetRva(moveNext) ?? "없음" : "없음")}" +
                                   $"  (Interop: {(moveNext != null ? InteropMemberName(moveNext, sm, "MoveNext") : "?")})");
                }
                _sawStateMachine = true;
            }

            if (rva != null && _map.TryGetValue(rva, out var sharing) && sharing.Count > 1)
            {
                _sawSharedAddress = true;
                if (sharing.Count >= CommonCodeThreshold)
                {
                    _sb.AppendLine($"{indent}  ⚠ ICF 공용 코드: {sharing.Count:N0}개 메서드가 이 주소를 공유 (빈 메서드·단순 반환 같은 흔한 기계어). 이 주소의 네이티브 훅은 전부에서 실행됩니다.");
                }
                else
                {
                    string self = m.Module.Assembly.GetName().Name ?? "";
                    var peers = sharing.Where(p => !(p.Token == m.MetadataToken && p.Assembly == self)).Select(Describe).Distinct().ToList();
                    _sb.AppendLine($"{indent}  ⚠ ICF: {sharing.Count}개 메서드가 같은 기계어 → " + string.Join(", ", peers.Take(PeerListLimit)) +
                                   (peers.Count > PeerListLimit ? $" 외 {peers.Count - PeerListLimit}개" : ""));
                }
            }
        }

        public string Finish()
        {
            if (_owner.IsMono || _items > 0 || _sawSharedAddress || _sawStateMachine || _sawMissingInInterop || _sawRenamed || _sawGuess || _sawLocalFunctionGuess)
            {
                _sb.AppendLine("참고:");
            }
            if (_items > 0)
            {
                _sb.AppendLine("- 패치 생성: 원하는 람다·클로저·MoveNext를 골랐으면 generate_harmony_patch(type, method)로 바로 패치 코드를 만들 수 있습니다.");
            }
            if (_owner.IsMono)
            {
                _sb.AppendLine("- Mono 람다/클로저는 '<>'가 들어간 컴파일러 생성 이름이라 [HarmonyPatch(typeof(...))] 대신 TargetMethod() + AccessTools.Inner/Method를 씁니다. " +
                               "게임 업데이트 시 번호(DisplayClassN, b__M)가 밀릴 수 있으므로 부모 메서드 접두사+시그니처 기반 동적 탐색을 권장합니다.");
            }
            if (_sawRenamed)
            {
                _sb.AppendLine("- 개명: 이름에 '|'가 든 로컬 함수 등은 Il2CppInterop이 난독화된 이름으로 보고 Method_<접근>_<반환>_<인자>_N 형태로 바꿉니다. " +
                               "Harmony에는 위에 나온 바뀐 이름을 그대로 쓰세요.");
            }
            if (_sawMissingInInterop)
            {
                _sb.AppendLine("- ✗ 표시: Il2CppAssemblies에 이 메서드가 없습니다. 이름으로 패치할 수 없으니 위 RVA로 네이티브 훅을 걸거나 " +
                               "(GameAssembly.dll 베이스 + RVA), 이 메서드를 부르는 원래 메서드를 패치하세요. generate_harmony_patch로 NativeHook 템플릿을 만들 수 있습니다.");
            }
            if (_sawStateMachine)
            {
                _sb.AppendLine("- 코루틴/async 메서드를 패치하면 상태 머신 객체를 만드는 순간만 잡힙니다. 본문 실행을 잡으려면 상태 머신의 MoveNext를 패치하고, " +
                               "__instance의 상태·지역 변수 필드(<>1__state, <>4__this, <i>5__2 등)를 읽으세요.");
            }
            if (_sawSharedAddress)
            {
                _sb.AppendLine("- ICF(동일 코드 병합): 링커가 기계어가 같은 메서드를 한 주소로 합쳤습니다. Il2CppInterop의 Harmony 패치도 네이티브 주소에 디투어를 걸기 때문에, " +
                               "공유하는 다른 메서드가 호출될 때도 패치가 실행됩니다. __instance 타입이나 인자로 거르거나, 이 메서드를 부르는 쪽(호출자)을 패치하세요.");
            }
            if (_sawLocalFunctionGuess)
            {
                _sb.AppendLine("- ⚠ 로컬 함수 이름은 추정이 거의 틀립니다: Il2CppInterop은 '|'가 든 이름을 Method_Internal_Static_Void_Int32_PDM_0처럼 시그니처 기반 이름으로 바꾸고, " +
                               "_PDM·끝 번호는 생성 시점 분석에 달려 있어 규칙으로 맞출 수 없습니다. 게임 폴더(MelonLoader/Il2CppAssemblies가 있는 곳)로 조회하면 실제 이름이 나옵니다.");
            }
            if (_sawGuess)
            {
                _sb.AppendLine("- '추정' 표시 이름은 규칙(Il2Cpp 네임스페이스 접두사, < > → _)으로 만든 값입니다. 게임 폴더(Il2CppAssemblies)나 같은 게임의 덤프(reference_dir)로 조회하면 확인됩니다.");
            }
            return _sb.ToString().TrimEnd();
        }

        // ─── 이름 ───
        // 우선순위: ① Il2CppAssemblies에서 토큰으로 찾은 실제 이름 ② 같은 게임 레퍼런스 덤프 ③ 규칙 추정

        private string InteropTypeName(Type type)
        {
            var map = _owner.GetInteropMap(type.Assembly);
            if (map != null)
            {
                foreach (var m in SafeMethods(type))
                {
                    if (map.Resolve(Il2CppToken(m)) is { } hit) return hit.TypeName + "  (Il2CppAssemblies에서 확인)";
                }
            }

            string display = Mangle(DisplayName(type));
            if (_interopLookup != null && _interopLookup(display, null).Name is { } found) return found + "  (레퍼런스에서 확인)";
            _sawGuess = true;
            return GuessInteropNamespace(type) + "." + display + "  (추정)";
        }

        private string InteropMemberName(MethodBase m, Type type, string member)
        {
            string display = Mangle(DisplayName(type));
            string mangled = member == ".ctor" ? member : Mangle(member);
            string guess = GuessInteropNamespace(type) + "." + display + "." + mangled;

            var map = _owner.GetInteropMap(type.Assembly);
            if (map != null)
            {
                if (map.Resolve(Il2CppToken(m)) is { } hit)
                {
                    bool renamed = member.Contains('|') || !string.Equals(hit.MethodName, mangled, StringComparison.Ordinal) && member != ".ctor";
                    if (renamed) _sawRenamed = true;
                    return $"{hit.TypeName}.{hit.MethodName}  (Il2CppAssemblies에서 확인{(renamed ? ", 시그니처 기반으로 개명됨" : "")})";
                }
                _sawMissingInInterop = true;
                return guess + "  ✗ Il2CppAssemblies에 없음 → 이름으로 Harmony 패치 불가";
            }

            if (_interopLookup != null && _interopLookup(display, mangled).Name is { } found) return found + "  (레퍼런스에서 확인)";
            if (member.Contains('|'))
            {
                _sawLocalFunctionGuess = true;
                return guess + "  ⚠ 추정 (로컬 함수는 실제로 Method_… 이름으로 바뀜)";
            }
            _sawGuess = true;
            return guess + "  (추정)";
        }

        private static string GuessInteropNamespace(Type type)
        {
            Type outer = type;
            while (outer.IsNested && outer.DeclaringType != null) outer = outer.DeclaringType;
            string ns = outer.Namespace ?? "";
            if (ns.StartsWith("UnityEngine", StringComparison.Ordinal) || ns.StartsWith("Unity.", StringComparison.Ordinal)) return ns;
            return ns.Length == 0 ? "Il2Cpp" : "Il2Cpp" + ns;
        }

        private static string Describe(AddressEntry e) =>
            e.Assembly.StartsWith("Assembly-CSharp", StringComparison.OrdinalIgnoreCase) ? e.Display : $"[{e.Assembly}] {e.Display}";

        // ─── 분류 ───

        private static bool Matches(string compilerName, string? methodFilter) =>
            methodFilter == null || NameEquals(ParentMethodName(compilerName), methodFilter);

        private static bool NameEquals(string? a, string b) =>
            a != null && (string.Equals(a, b, StringComparison.Ordinal) || string.Equals(Mangle(a), Mangle(b), StringComparison.OrdinalIgnoreCase));

        private static bool IsStateMachine(Type t)
        {
            try
            {
                return t.GetInterfaces().Any(i =>
                    i.FullName is "System.Runtime.CompilerServices.IAsyncStateMachine" or "System.Collections.IEnumerator");
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string StateMachineKind(Type t)
        {
            try
            {
                if (t.GetInterfaces().Any(i => i.FullName == "System.Runtime.CompilerServices.IAsyncStateMachine")) return "async 상태 머신";
            }
            catch (Exception) { }
            return "코루틴/이터레이터 상태 머신";
        }

        // [IteratorStateMachine(typeof(<X>d__40))] / [AsyncStateMachine(...)]
        private static Type? FindStateMachine(MethodInfo m)
        {
            IList<CustomAttributeData> data;
            try { data = m.GetCustomAttributesData(); }
            catch (Exception) { return null; }

            foreach (var attr in data)
            {
                string name;
                try { name = attr.AttributeType.Name; }
                catch (Exception) { continue; }
                if (name is not ("IteratorStateMachineAttribute" or "AsyncStateMachineAttribute" or "AsyncIteratorStateMachineAttribute")) continue;
                if (attr.ConstructorArguments.Count == 1 && attr.ConstructorArguments[0].Value is Type sm) return sm;
            }
            return null;
        }

        private static List<MethodBase> SafeMethods(Type t)
        {
            try { return t.GetConstructors(All).Cast<MethodBase>().Concat(t.GetMethods(All)).ToList(); }
            catch (Exception) { return new List<MethodBase>(); }
        }

        private static List<FieldInfo> SafeFields(Type t)
        {
            try { return t.GetFields(All).Where(f => !f.IsLiteral && !f.IsStatic).ToList(); }
            catch (Exception) { return new List<FieldInfo>(); }
        }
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
