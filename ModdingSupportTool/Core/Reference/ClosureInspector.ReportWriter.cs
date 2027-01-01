using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;

namespace ModdingSupportTool.Core.Reference;

public sealed partial class ClosureInspector
{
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

            var shown = SelectMethods(type, methods, stateMachine, methodFilter, header);
            if (shown == null) return;

            string kind = stateMachine ? GetStateMachineKind(type) : GeneratedTypeKind(type.Name);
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

        /// <summary>보여 줄 메서드를 고른다. 필터에 걸리는 것이 없어 타입을 통째로 건너뛸 때는 null.</summary>
        private static List<MethodBase>? SelectMethods(Type type, List<MethodBase> methods, bool stateMachine, string? methodFilter, bool header)
        {
            if (stateMachine)
            {
                // 코루틴/async 본문은 MoveNext에 있다. 나머지(IEnumerator.Reset, get_Current 등)는 훅 대상이 아니다.
                if (!header && !Matches(type.Name, methodFilter)) return null;
                return methods.Where(m => m.Name == "MoveNext").ToList();
            }

            if (header) return methods;
            var shown = methods.Where(m => Matches(m.Name, methodFilter)).ToList();
            // <>c는 메서드에 딸리지 않은 정적 람다 모음이라 필터 없이 볼 때 람다만 보여 준다.
            if (methodFilter == null) shown = shown.Where(m => IsCompilerGeneratedName(m.Name)).ToList();
            return shown.Count == 0 ? null : shown;
        }

        private static string GeneratedTypeKind(string typeName) =>
            typeName.StartsWith("<>c__DisplayClass", StringComparison.Ordinal) ? "클로저(캡처 변수 보관)"
            : typeName == "<>c" || typeName.StartsWith("<>c__", StringComparison.Ordinal) ? "정적 람다 모음"
            : "컴파일러 생성 타입";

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

            if (IsCompilerGeneratedName(m.Name) || IsCompilerGeneratedName(declaring.Name)) WriteGeneratedTarget(m, indent, declaring, name);
            if (m is MethodInfo method && FindStateMachine(method) is { } sm) WriteStateMachineLink(sm, indent);
            if (rva != null && _map.TryGetValue(rva, out var sharing) && sharing.Count > 1) WriteSharedAddress(m, indent, sharing);
        }

        // 람다·클로저·상태 머신은 이름으로 찾기 어려우므로 훅에 쓸 이름과 본문 요약을 함께 적는다.
        private void WriteGeneratedTarget(MethodBase m, string indent, Type declaring, string name)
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

        private void WriteStateMachineLink(Type stateMachine, string indent)
        {
            string body = $"{indent}  → 본문은 {DisplayName(stateMachine)}.MoveNext";
            if (!_owner.IsMono)
            {
                var moveNext = SafeMethods(stateMachine).FirstOrDefault(x => x.Name == "MoveNext");
                body += $"  RVA {(moveNext != null ? GetRva(moveNext) ?? "없음" : "없음")}" +
                        $"  (Interop: {(moveNext != null ? InteropMemberName(moveNext, stateMachine, "MoveNext") : "?")})";
            }
            _sb.AppendLine(body);
            _sawStateMachine = true;
        }

        private void WriteSharedAddress(MethodBase m, string indent, List<AddressEntry> sharing)
        {
            _sawSharedAddress = true;
            if (sharing.Count >= CommonCodeThreshold)
            {
                _sb.AppendLine($"{indent}  ⚠ ICF 공용 코드: {sharing.Count:N0}개 메서드가 이 주소를 공유 (빈 메서드·단순 반환 같은 흔한 기계어). 이 주소의 네이티브 훅은 전부에서 실행됩니다.");
                return;
            }

            string self = m.Module.Assembly.GetName().Name ?? "";
            var peers = sharing.Where(p => !(p.Token == m.MetadataToken && p.Assembly == self)).Select(Describe).Distinct().ToList();
            _sb.AppendLine($"{indent}  ⚠ ICF: {sharing.Count}개 메서드가 같은 기계어 → " + string.Join(", ", peers.Take(PeerListLimit)) +
                           (peers.Count > PeerListLimit ? $" 외 {peers.Count - PeerListLimit}개" : ""));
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
}
