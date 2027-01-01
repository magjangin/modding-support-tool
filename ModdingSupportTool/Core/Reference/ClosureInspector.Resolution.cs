using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;

namespace ModdingSupportTool.Core.Reference;

public sealed partial class ClosureInspector
{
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
        string wantedMethod = methodQuery.Trim();
        var found = FindClosureMethods(type, wantedMethod);
        if (found.Count == 0)
        {
            return (Array.Empty<ClosureTargetInfo>(), $"'{DisplayFullName(type)}' (및 중첩 클로저)에서 '{wantedMethod}' 메서드를 찾지 못했습니다. 먼저 inspect_closures로 정확한 이름을 확인하세요.");
        }

        var map = IsMono ? new Dictionary<string, List<AddressEntry>>(StringComparer.OrdinalIgnoreCase) : GetAddressMap(ct);
        return (found.Select(f => DescribeTarget(f.Declaring, f.Method, map, interopLookup)).ToList(), null);
    }

    private const BindingFlags AllDeclared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>타입에서 이름이 맞는 메서드를 찾고, 없으면 그 안의 컴파일러 생성 타입(클로저·상태 머신)까지 본다.</summary>
    private List<(Type Declaring, MethodBase Method)> FindClosureMethods(Type type, string wantedMethod)
    {
        var found = MatchingMethods(type, wantedMethod);
        if (found.Count > 0 || IsCompilerGeneratedName(type.Name)) return found;

        // 소유 타입을 넘기고 method로 람다/클로저 메서드명을 넘긴 경우 중첩 컴파일러 생성 타입도 검색한다.
        Type[] nested;
        try { nested = type.GetNestedTypes(AllDeclared); }
        catch (Exception) { nested = Array.Empty<Type>(); }

        foreach (var n in nested.Where(n => IsCompilerGeneratedName(n.Name)))
        {
            found.AddRange(MatchingMethods(n, wantedMethod));
        }
        return found;
    }

    private List<(Type Declaring, MethodBase Method)> MatchingMethods(Type t, string wantedMethod)
    {
        var found = new List<(Type Declaring, MethodBase Method)>();
        MethodInfo[] methods;
        try { methods = t.GetMethods(AllDeclared); }
        catch (Exception) { return found; }

        string mangledWanted = Mangle(wantedMethod);
        foreach (var m in methods)
        {
            bool sameName = string.Equals(m.Name, wantedMethod, StringComparison.Ordinal) ||
                            string.Equals(Mangle(m.Name), mangledWanted, StringComparison.OrdinalIgnoreCase);

            // Il2CppInterop 개명된 이름(Method_Internal_..._PDM_0)으로 직접 지정한 경우도 토큰 매핑으로 찾는다.
            if (sameName || (!IsMono && GetInteropMap(t.Assembly)?.Resolve(Il2CppToken(m)) is { } hit &&
                             string.Equals(hit.MethodName, wantedMethod, StringComparison.OrdinalIgnoreCase)))
            {
                found.Add((t, m));
            }
        }
        return found;
    }

    private ClosureTargetInfo DescribeTarget(
        Type declaring,
        MethodBase m,
        Dictionary<string, List<AddressEntry>> map,
        Func<string, string?, InteropLookup>? interopLookup)
    {
        Type owner = declaring;
        while (owner.IsNested && owner.DeclaringType != null && IsCompilerGeneratedName(owner.Name))
        {
            owner = owner.DeclaringType;
        }

        Type nsHolder = owner;
        while (nsHolder.IsNested && nsHolder.DeclaringType != null) nsHolder = nsHolder.DeclaringType;
        string ownerNs = nsHolder.Namespace ?? "";

        string? rva = IsMono ? null : GetRva(m);
        var (icfCount, icfPeers) = FindSharedAddress(m, rva, map);
        var interop = IsMono ? default : ResolveInteropName(declaring, m, ownerNs, interopLookup);
        bool isSm = IsStateMachineType(declaring);
        string? parentMethod = ParentMethodName(m.Name) ?? ParentMethodName(declaring.Name);

        return new ClosureTargetInfo(
            IsMono,
            declaring.Assembly.GetName().Name ?? "",
            ownerNs,
            DisplayName(owner),
            DisplayFullName(declaring),
            DisplayName(declaring),
            ReferenceEquals(declaring, owner) ? null : StripArity(declaring.Name),
            m.Name,
            string.IsNullOrEmpty(parentMethod) ? null : parentMethod,
            interop.Type,
            interop.Method,
            interop.Missing,
            interop.Renamed,
            m is MethodInfo mi ? FormatType(mi.ReturnType) : "void",
            DescribeParameters(m),
            m.IsStatic,
            isSm,
            isSm ? GetStateMachineKind(declaring) : null,
            rva,
            icfCount,
            icfPeers,
            DescribeInstanceFields(declaring),
            SummarizeBody(m, declaring));
    }

    private static List<(string Name, string Type, string RefKind)> DescribeParameters(MethodBase m)
    {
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
        return parameters;
    }

    private List<(string Name, string Type, string? Offset)> DescribeInstanceFields(Type declaring)
    {
        var fields = new List<(string Name, string Type, string? Offset)>();
        try
        {
            foreach (var f in declaring.GetFields(AllDeclared).Where(f => !f.IsLiteral && !f.IsStatic))
            {
                fields.Add((f.Name, FormatType(f.FieldType), IsMono ? null : GetFieldOffset(f)));
            }
        }
        catch (Exception) { }
        return fields;
    }

    /// <summary>같은 네이티브 주소를 쓰는(ICF로 합쳐진) 다른 메서드를 찾는다. 혼자 쓰면 (0, 빈 목록).</summary>
    private static (int Count, List<string> Peers) FindSharedAddress(MethodBase m, string? rva, Dictionary<string, List<AddressEntry>> map)
    {
        if (rva == null || !map.TryGetValue(rva, out var sharing) || sharing.Count <= 1) return (0, new List<string>());

        string self = m.Module.Assembly.GetName().Name ?? "";
        var peers = sharing.Where(p => !(p.Token == m.MetadataToken && p.Assembly == self))
            .Select(p => p.Assembly.StartsWith("Assembly-CSharp", StringComparison.OrdinalIgnoreCase) ? p.Display : $"[{p.Assembly}] {p.Display}")
            .Distinct()
            .Take(PeerListLimit)
            .ToList();
        return (sharing.Count, peers);
    }

    /// <summary>Il2CppInterop이 붙인 이름을 찾는다. 토큰 대응표 → 조회 함수 → 이름 규칙 추정 순서다.</summary>
    private (string? Type, string? Method, bool Missing, bool Renamed) ResolveInteropName(
        Type declaring, MethodBase m, string ownerNs, Func<string, string?, InteropLookup>? interopLookup)
    {
        string displayMangled = Mangle(DisplayName(declaring));
        string memberMangled = m.Name == ".ctor" ? ".ctor" : Mangle(m.Name);

        if (GetInteropMap(declaring.Assembly) is { } imap)
        {
            if (imap.Resolve(Il2CppToken(m)) is not { } hit) return (null, null, true, false);
            bool renamed = m.Name.Contains('|') || (!string.Equals(hit.MethodName, memberMangled, StringComparison.Ordinal) && m.Name != ".ctor");
            return (hit.TypeName, hit.MethodName, false, renamed);
        }

        if (interopLookup != null && interopLookup(displayMangled, memberMangled).Name is { } full)
        {
            int lastDot = full.LastIndexOf('.');
            return lastDot > 0 ? (full[..lastDot], full[(lastDot + 1)..], false, false) : default;
        }

        string guessNs = ownerNs.StartsWith("UnityEngine", StringComparison.Ordinal) || ownerNs.StartsWith("Unity.", StringComparison.Ordinal)
            ? ownerNs
            : (ownerNs.Length == 0 ? "Il2Cpp" : "Il2Cpp" + ownerNs);
        return (guessNs + "." + displayMangled, memberMangled, false, false);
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

    private static readonly Regex GenericOrArityRegex = new(@"<[^<>]*>|`\d+", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex GenericSegmentRegex = new(@"<[^<>]*>", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex AritySuffixRegex = new(@"`(\d+)$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private List<Type> FindTypes(string query, string? assemblyName)
    {
        // Il2CppInterop 이름(Il2Cpp.Foo, Il2CppRhythmGame.Foo, Foo.__c__DisplayClass2_0)도 원래 이름과 맞도록 식별자 밖 문자를 _로 바꿔 비교한다.
        // 제네릭 표기(ListViewerBase<T>, ListViewerBase`1)는 떼고 비교한다. 비교 키도 arity를 뗀 이름이다.
        string plain = GenericOrArityRegex.Replace(query, "");
        while (plain != (plain = GenericSegmentRegex.Replace(plain, ""))) { }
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
        var tick = AritySuffixRegex.Match(query);
        if (tick.Success && int.TryParse(tick.Groups[1].Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int arity)) wantedArity = arity;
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
        return tick >= 0 && int.TryParse(t.Name[(tick + 1)..], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : 0;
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
}
