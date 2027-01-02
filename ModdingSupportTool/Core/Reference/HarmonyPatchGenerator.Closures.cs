using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ModdingSupportTool.Core.Reference;

public static partial class HarmonyPatchGenerator
{
    // ───────────────────────────── 람다·클로저·코루틴 패치 생성 ─────────────────────────────

    /// <summary>
    /// ClosureInspector가 찾은 람다·클로저·코루틴(MoveNext)·로컬 함수에 대해
    /// Mono(TargetMethod + 업데이트 내성 폴백 + Traverse), Il2Cpp(Interop 개명 이름 / MoveNext __state / ICF 가드),
    /// Il2Cpp 미노출 시 MelonLoader NativeHook 템플릿을 생성한다.
    /// </summary>
    public static PatchGenerationResult GenerateForClosure(IReadOnlyList<ClosureTargetInfo> targets, PatchKind kind)
    {
        if (targets.Count == 0)
        {
            return new PatchGenerationResult(null, "패치할 람다·클로저 대상이 없습니다.", Array.Empty<string>());
        }

        bool isMono = targets[0].IsMono;
        bool hasNativeHook = targets.Any(t => !t.IsMono && t.MissingInInterop);
        var notes = new List<string>();
        var usings = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var t in targets)
        {
            if (isMono && t.OwnerNamespace.Length > 0) usings.Add(t.OwnerNamespace);
            if (!isMono && t.InteropTypeName != null)
            {
                int dot = t.InteropTypeName.LastIndexOf('.');
                if (dot > 0)
                {
                    // Il2Cpp.Foo.__c__DisplayClass → 네임스페이스 부분 추출 (OwnerDisplayName 앞까지)
                    string ns = ExtractInteropNamespace(t.InteropTypeName, t.OwnerDisplayName);
                    if (ns.Length > 0) usings.Add(ns);
                }
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Linq;");
        sb.AppendLine("using System.Reflection;");
        if (hasNativeHook)
        {
            sb.AppendLine("using System.Runtime.InteropServices;");
            sb.AppendLine("using MelonLoader.NativeUtils;");
        }
        sb.AppendLine("using HarmonyLib;");
        foreach (var u in usings)
        {
            if (u is not ("System" or "System.Linq" or "System.Reflection" or "HarmonyLib"))
            {
                sb.Append("using ").Append(u).AppendLine(";");
            }
        }
        sb.AppendLine();
        sb.AppendLine("namespace YourMod");
        sb.AppendLine("{");

        for (int i = 0; i < targets.Count; i++)
        {
            if (i > 0) sb.AppendLine();
            string suffix = targets.Count > 1 ? "_" + (i + 1) : "";
            var t = targets[i];
            if (t.IsMono)
            {
                RenderMonoClosurePatch(sb, t, kind, suffix, notes);
            }
            else if (t.MissingInInterop)
            {
                RenderIl2CppNativeHook(sb, t, suffix, notes);
            }
            else
            {
                RenderIl2CppClosurePatch(sb, t, kind, suffix, notes);
            }
        }

        sb.AppendLine("}");

        if (isMono)
        {
            notes.Add("Mono 람다/클로저는 '<>' 컴파일러 생성 이름이라 TargetMethod() + AccessTools로 대상을 찾습니다.");
            notes.Add("게임 업데이트로 컴파일러 번호(DisplayClassN, b__M)가 바뀌어도 동작하도록 부모 메서드 접두사+파라미터 수 기반 폴백을 포함했습니다.");
        }
        else if (hasNativeHook)
        {
            notes.Add("Il2CppAssemblies에 없는 메서드는 Harmony 대신 MelonLoader.NativeUtils.NativeHook<T> + RVA로 네이티브 후킹합니다.");
            notes.Add("NativeHook은 게임 업데이트 시 RVA가 바뀌므로, 가능하면 호출자(원래 메서드) Harmony 패치를 먼저 검토하세요.");
        }
        else
        {
            notes.Add("Il2Cpp: Il2CppInterop이 노출한 실제 이름(개명된 Method_... 포함)으로 [HarmonyPatch]를 연결합니다.");
        }

        return new PatchGenerationResult(sb.ToString(), null, notes.Distinct().ToList());
    }

    private static void RenderMonoClosurePatch(StringBuilder sb, ClosureTargetInfo t, PatchKind kind, string suffix, List<string> notes)
    {
        string className = Sanitize($"{t.OwnerDisplayName}_{t.OriginalMethodName}_Patch{suffix}");
        string paramListText = string.Join(", ", t.Parameters.Select(p => $"{(p.RefKind.Length > 0 ? p.RefKind + " " : "")}{p.Type} {p.Name}"));

        sb.AppendLine($"    // 대상(Mono): {t.DeclaringFullName}.{t.OriginalMethodName}({paramListText})");
        if (t.ParentMethodName != null) sb.AppendLine($"    // 원래 메서드: {t.OwnerDisplayName}.{t.ParentMethodName}()");
        if (t.BodySummary is { IsEmpty: false } summary) sb.AppendLine($"    // IL 요약: {summary.FormatOneLine()}");
        if (t.CapturedFields.Count > 0)
        {
            sb.AppendLine("    // 캡처/상태 필드: " + string.Join(", ", t.CapturedFields.Take(10).Select(f => $"{f.Type} {f.Name}")));
        }

        sb.AppendLine("    [HarmonyPatch]");
        sb.AppendLine($"    internal static class {className}");
        sb.AppendLine("    {");
        sb.AppendLine("        private static MethodBase TargetMethod()");
        sb.AppendLine("        {");
        sb.AppendLine($"            var owner = typeof({t.OwnerDisplayName});");

        string paramTypesExpr = t.Parameters.Count > 0
            ? "new Type[] { " + string.Join(", ", t.Parameters.Select(p => $"typeof({StripNullable(p.Type)})" + (p.RefKind is "ref" or "out" ? ".MakeByRefType()" : ""))) + " }"
            : "Type.EmptyTypes";

        if (t.NestedTypeName != null)
        {
            sb.AppendLine($"            var nested = AccessTools.Inner(owner, \"{EscapeString(t.NestedTypeName)}\");");
            sb.AppendLine($"            var exact = nested != null ? AccessTools.Method(nested, \"{EscapeString(t.OriginalMethodName)}\", {paramTypesExpr}) : null;");
            sb.AppendLine("            if (exact != null) return exact;");
            sb.AppendLine();
            // 업데이트 내성 동적 폴백
            string matchPrefix = t.IsStateMachine && t.ParentMethodName != null
                ? $"<{EscapeString(t.ParentMethodName)}>d__"
                : t.ParentMethodName != null
                    ? $"<{EscapeString(t.ParentMethodName)}>"
                    : "<>c";
            sb.AppendLine("            // 게임 업데이트로 컴파일러 번호가 밀렸을 때를 대비한 동적 탐색 폴백");
            if (t.IsStateMachine)
            {
                sb.AppendLine($"            var smType = owner.GetNestedTypes(AccessTools.all).FirstOrDefault(x => x.Name.StartsWith(\"{matchPrefix}\", StringComparison.Ordinal));");
                sb.AppendLine("            return smType != null ? AccessTools.Method(smType, \"MoveNext\") : null;");
            }
            else
            {
                sb.AppendLine("            return owner.GetNestedTypes(AccessTools.all)");
                sb.AppendLine("                .Where(x => x.Name.StartsWith(\"<>c\", StringComparison.Ordinal))");
                sb.AppendLine("                .SelectMany(x => x.GetMethods(AccessTools.allDeclared))");
                sb.AppendLine($"                .FirstOrDefault(m => m.Name.StartsWith(\"{matchPrefix}\", StringComparison.Ordinal) && m.GetParameters().Length == {t.Parameters.Count});");
            }
        }
        else
        {
            sb.AppendLine($"            var exact = AccessTools.Method(owner, \"{EscapeString(t.OriginalMethodName)}\", {paramTypesExpr});");
            sb.AppendLine("            if (exact != null) return exact;");
            sb.AppendLine();
            string matchPrefix = t.ParentMethodName != null ? $"<{EscapeString(t.ParentMethodName)}>" : "<";
            sb.AppendLine("            // 게임 업데이트로 람다/로컬 함수 번호가 밀렸을 때를 대비한 동적 탐색 폴백");
            sb.AppendLine("            return owner.GetMethods(AccessTools.allDeclared)");
            sb.AppendLine($"                .FirstOrDefault(m => m.Name.StartsWith(\"{matchPrefix}\", StringComparison.Ordinal) && m.GetParameters().Length == {t.Parameters.Count});");
        }

        sb.AppendLine("        }");
        sb.AppendLine();

        string instanceType = t.NestedTypeName != null ? "object" : t.OwnerDisplayName;
        RenderClosureHooks(sb, t, kind, instanceType, isIl2Cpp: false, notes);
        sb.AppendLine("    }");
    }

    private static void RenderIl2CppClosurePatch(StringBuilder sb, ClosureTargetInfo t, PatchKind kind, string suffix, List<string> notes)
    {
        string interopType = t.InteropTypeName ?? t.DeclaringFullName;
        string interopMethod = t.InteropMethodName ?? ClosureInspector.Mangle(t.OriginalMethodName);
        string className = Sanitize($"{t.OwnerDisplayName}_{interopMethod}_Patch{suffix}");
        string paramListText = string.Join(", ", t.Parameters.Select(p => $"{(p.RefKind.Length > 0 ? p.RefKind + " " : "")}{p.Type} {p.Name}"));

        sb.AppendLine($"    // 대상(Il2Cpp): {t.DeclaringFullName}.{t.OriginalMethodName}({paramListText})  RVA {t.Rva ?? "없음"}");
        if (t.RenamedInInterop) sb.AppendLine($"    // Interop 개명됨: {interopType}.{interopMethod}");
        if (t.BodySummary is { IsEmpty: false } summary) sb.AppendLine($"    // ISIL 요약: {summary.FormatOneLine()}");
        if (t.CapturedFields.Count > 0)
        {
            sb.AppendLine("    // 캡처/상태 필드: " + string.Join(", ", t.CapturedFields.Take(10).Select(f =>
                $"{f.Type} {ClosureInspector.Mangle(f.Name)}" + (f.Offset != null ? $" @{f.Offset}" : ""))));
        }
        if (t.IcfSharingCount > 1)
        {
            sb.AppendLine($"    // ⚠ ICF 경고: {t.IcfSharingCount}개 메서드가 같은 네이티브 주소({t.Rva})를 공유합니다!" +
                          (t.IcfPeers.Count > 0 ? " (" + string.Join(", ", t.IcfPeers.Take(3)) + ")" : ""));
            notes.Add($"ICF 경고: {interopMethod}는 {t.IcfSharingCount}개 메서드와 네이티브 주소를 공유합니다. Prefix/Postfix 안에서 __instance 타입이나 호출 문맥을 반드시 필터링하세요.");
        }

        string patchAttr = interopMethod == ".ctor"
            ? $"[HarmonyPatch(typeof({interopType}), MethodType.Constructor)]"
            : $"[HarmonyPatch(typeof({interopType}), \"{EscapeString(interopMethod)}\")]";
        sb.AppendLine($"    {patchAttr}");
        sb.AppendLine($"    internal static class {className}");
        sb.AppendLine("    {");
        RenderClosureHooks(sb, t, kind, interopType, isIl2Cpp: true, notes);
        sb.AppendLine("    }");
    }

    private static void RenderClosureHooks(StringBuilder sb, ClosureTargetInfo t, PatchKind kind, string instanceType, bool isIl2Cpp, List<string> notes)
    {
        var injected = new List<string>();
        if (!t.IsStatic) injected.Add($"{instanceType} __instance");
        injected.AddRange(t.Parameters.Select(p => (p.RefKind.Length > 0 ? "ref " : "") + $"{StripParams(p.Type)} {p.Name}"));

        bool returnsValue = t.ReturnType != "void";
        bool wantPrefix = kind.HasFlag(PatchKind.Prefix) || t.IsStateMachine;
        bool wantPostfix = kind.HasFlag(PatchKind.Postfix) || t.IsStateMachine;

        if (wantPrefix)
        {
            var prefixArgs = new List<string>(injected);
            if (t.IsStateMachine) prefixArgs.Add("out int __state");
            if (returnsValue) prefixArgs.Add($"ref {t.ReturnType} __result");

            sb.AppendLine($"        private static bool Prefix({string.Join(", ", prefixArgs)})");
            sb.AppendLine("        {");
            if (t.IcfSharingCount > 1 && !t.IsStatic)
            {
                sb.AppendLine($"            // ⚠ ICF 공유 주소 가드: 다른 메서드에서 호출됐을 때 실행되지 않도록 __instance 확인");
                sb.AppendLine("            if (__instance == null) return true;");
            }
            if (t.IsStateMachine)
            {
                if (isIl2Cpp)
                {
                    sb.AppendLine("            // 진입 전 코루틴/async 상태 번호 저장 (0=최초 진입, 1..N=yield/await 재개)");
                    sb.AppendLine("            __state = __instance.__1__state;");
                }
                else
                {
                    sb.AppendLine("            // 진입 전 코루틴/async 상태 번호 저장 (0=최초 진입, 1..N=yield/await 재개)");
                    sb.AppendLine("            __state = Traverse.Create(__instance).Field(\"<>1__state\").GetValue<int>();");
                }
            }
            AppendCapturedFieldHint(sb, t, isIl2Cpp);
            sb.AppendLine("            return true;");
            sb.AppendLine("        }");
        }

        if (wantPostfix)
        {
            if (wantPrefix) sb.AppendLine();
            var postfixArgs = new List<string>(injected);
            if (t.IsStateMachine) postfixArgs.Add("int __state");
            if (returnsValue) postfixArgs.Add($"ref {t.ReturnType} __result");

            sb.AppendLine($"        private static void Postfix({string.Join(", ", postfixArgs)})");
            sb.AppendLine("        {");
            if (t.IsStateMachine)
            {
                sb.AppendLine("            // __state == 0 : 첫 실행 직후, __state == 1..N : 각 yield/await 이후, __result == false : 코루틴 종료");
            }
            AppendCapturedFieldHint(sb, t, isIl2Cpp);
            sb.AppendLine("        }");
        }

        if (t.IsStateMachine)
        {
            notes.Add("상태 머신(MoveNext)은 Prefix에서 진입 전 <>1__state를 __state로 저장하고, Postfix에서 특정 상태 완료 직후를 잡는 패턴이 안전합니다.");
        }
    }

    private static void AppendCapturedFieldHint(StringBuilder sb, ClosureTargetInfo t, bool isIl2Cpp)
    {
        if (t.IsStatic || t.CapturedFields.Count == 0) return;
        var sample = t.CapturedFields[0];
        foreach (var f in t.CapturedFields)
        {
            if (f.Name.Contains("this", StringComparison.OrdinalIgnoreCase))
            {
                sample = f;
                break;
            }
        }
        if (isIl2Cpp)
        {
            string mangled = ClosureInspector.Mangle(sample.Name);
            sb.AppendLine($"            // 예: var val = __instance.{mangled};");
        }
        else if (t.NestedTypeName != null)
        {
            sb.AppendLine($"            // 예: var val = Traverse.Create(__instance).Field(\"{EscapeString(sample.Name)}\").GetValue<{sample.Type}>();");
        }
    }

    private static void RenderIl2CppNativeHook(StringBuilder sb, ClosureTargetInfo t, string suffix, List<string> notes)
    {
        string className = Sanitize($"{t.OwnerDisplayName}_{t.OriginalMethodName}_NativeHook{suffix}");
        string rvaHex = t.Rva ?? "0x0 /* RVA 확인 필요 */";
        string nativeRet = t.ReturnType == "void" ? "void" : IsPrimitiveNative(t.ReturnType) ? t.ReturnType : "IntPtr";

        var nativeParams = new List<string>();
        if (!t.IsStatic) nativeParams.Add("IntPtr instance");
        foreach (var p in t.Parameters)
        {
            string pt = IsPrimitiveNative(p.Type) ? p.Type : "IntPtr";
            nativeParams.Add($"{pt} {p.Name}");
        }
        nativeParams.Add("IntPtr methodInfo");
        string argNames = string.Join(", ", nativeParams.Select(p => p.Split(' ').Last()));

        sb.AppendLine($"    // ✗ Il2CppAssemblies 미노출 대상 → 네이티브 훅 템플릿: {t.DeclaringFullName}.{t.OriginalMethodName}");
        sb.AppendLine($"    // RVA: {rvaHex}  (GameAssembly.dll 베이스 + RVA)");
        if (t.BodySummary is { IsEmpty: false } summary) sb.AppendLine($"    // ISIL 요약: {summary.FormatOneLine()}");
        if (t.IcfSharingCount > 1)
        {
            sb.AppendLine($"    // ⚠ ICF 경고: {t.IcfSharingCount}개 메서드가 이 RVA를 공유합니다! 네이티브 훅이 다른 메서드에서도 호출됩니다.");
        }
        sb.AppendLine($"    internal static unsafe class {className}");
        sb.AppendLine("    {");
        sb.AppendLine("        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]");
        sb.AppendLine($"        private delegate {nativeRet} HookDelegate({string.Join(", ", nativeParams)});");
        sb.AppendLine();
        sb.AppendLine("        private static NativeHook<HookDelegate>? _hook;");
        sb.AppendLine("        private static HookDelegate? _pinnedDetour;");
        sb.AppendLine();
        sb.AppendLine("        public static void Attach()");
        sb.AppendLine("        {");
        sb.AppendLine("            IntPtr gameAssembly = NativeLibrary.Load(\"GameAssembly.dll\");");
        sb.AppendLine($"            IntPtr target = IntPtr.Add(gameAssembly, {rvaHex});");
        sb.AppendLine("            _pinnedDetour = Detour;");
        sb.AppendLine("            _hook = new NativeHook<HookDelegate>(target, Marshal.GetFunctionPointerForDelegate(_pinnedDetour));");
        sb.AppendLine("            _hook.Attach();");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine($"        private static {nativeRet} Detour({string.Join(", ", nativeParams)})");
        sb.AppendLine("        {");
        sb.AppendLine("            // TODO: 필요한 로직 추가");
        sb.AppendLine(nativeRet == "void"
            ? $"            _hook!.Trampoline({argNames});"
            : $"            return _hook!.Trampoline({argNames});");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
    }

    private static bool IsPrimitiveNative(string type) =>
        type is "bool" or "byte" or "sbyte" or "short" or "ushort" or "int" or "uint" or "long" or "ulong" or "float" or "double" or "IntPtr";

    private static string ExtractInteropNamespace(string interopFullName, string ownerDisplayName)
    {
        int idx = interopFullName.IndexOf("." + ownerDisplayName, StringComparison.Ordinal);
        return idx > 0 ? interopFullName[..idx] : "";
    }

    private static string EscapeString(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
