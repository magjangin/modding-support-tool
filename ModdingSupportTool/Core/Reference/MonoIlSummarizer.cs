using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;

namespace ModdingSupportTool.Core.Reference;

public sealed record MethodBodySummary(
    IReadOnlyList<string> Calls,
    IReadOnlyList<string> Strings,
    IReadOnlyList<string> Fields,
    int SwitchBranches)
{
    public bool IsEmpty => Calls.Count == 0 && Strings.Count == 0 && Fields.Count == 0 && SwitchBranches == 0;

    public string FormatOneLine()
    {
        var parts = new List<string>();
        if (SwitchBranches > 0) parts.Add($"상태 분기 {SwitchBranches}개");
        if (Calls.Count > 0) parts.Add("호출: " + string.Join(", ", Calls));
        if (Strings.Count > 0) parts.Add("문자열: " + string.Join(", ", Strings.Select(s => $"\"{s}\"")));
        if (Fields.Count > 0) parts.Add("필드: " + string.Join(", ", Fields));
        return string.Join(" | ", parts);
    }
}

/// <summary>
/// Mono 어셈블리(*.dll)의 메서드 IL 바이트코드를 메타데이터로 직접 읽어
/// 호출 메서드(call/callvirt), 문자열 리터럴(ldstr), 필드 접근(ldfld/stfld), switch 분기 수를 빠르게 요약한다.
/// 람다가 여러 개일 때 어느 람다가 원하는 콜백인지 1초 만에 판별하는 데 쓴다.
/// </summary>
internal sealed class MonoIlSummarizer
{
    private const int MaxCalls = 7;
    private const int MaxStrings = 4;
    private const int MaxFields = 6;

    // 노이즈가 큰 기본 BCL/컴파일러 호출은 요약에서 뺀다.
    private static readonly HashSet<string> IgnoredCallOwners = new(StringComparer.Ordinal)
    {
        "Object", "ValueType", "Enum", "Type", "Array", "String",
        "AsyncTaskMethodBuilder", "AsyncVoidMethodBuilder", "AsyncUniTaskMethodBuilder",
        "AsyncUniTaskVoidMethodBuilder", "TaskAwaiter", "UniTaskAwaiter"
    };

    private readonly ImmutableArray<byte> _image;

    private MonoIlSummarizer(ImmutableArray<byte> image) => _image = image;

    public static MonoIlSummarizer? TryOpen(string assemblyPath)
    {
        if (!File.Exists(assemblyPath)) return null;
        try
        {
            return new MonoIlSummarizer(ImmutableArray.Create(File.ReadAllBytes(assemblyPath)));
        }
        catch (Exception)
        {
            return null;
        }
    }

    public MethodBodySummary? Summarize(int metadataToken)
    {
        try
        {
            using var pe = new PEReader(_image);
            if (!pe.HasMetadata) return null;
            var md = pe.GetMetadataReader();
            var handle = MetadataTokens.EntityHandle(metadataToken);
            if (handle.Kind != HandleKind.MethodDefinition) return null;

            var method = md.GetMethodDefinition((MethodDefinitionHandle)handle);
            if (method.RelativeVirtualAddress == 0) return null;

            var summary = SummarizeBody(pe, md, method);
            return summary.IsEmpty ? null : summary;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static MethodBodySummary SummarizeBody(PEReader pe, MetadataReader md, MethodDefinition method)
    {
        var calls = new UniqueList(MaxCalls);
        var strings = new UniqueList(MaxStrings);
        var fields = new UniqueList(MaxFields);
        int maxSwitchBranches = 0;

        foreach (var (op, operand) in IlInstructions.Read(pe, method))
        {
            if (op == OpCodes.Switch.Value)
            {
                maxSwitchBranches = Math.Max(maxSwitchBranches, operand);
            }
            else if (op == OpCodes.Call.Value || op == OpCodes.Callvirt.Value || op == OpCodes.Newobj.Value)
            {
                if (!calls.IsFull && TryResolveCall(md, operand, out string callName)) calls.Add(callName);
            }
            else if (op == OpCodes.Ldstr.Value)
            {
                if (!strings.IsFull && TryResolveUserString(md, operand, out string literal)) strings.Add(literal);
            }
            else if (op == OpCodes.Ldfld.Value || op == OpCodes.Stfld.Value || op == OpCodes.Ldsfld.Value || op == OpCodes.Stsfld.Value)
            {
                if (!fields.IsFull && TryResolveField(md, operand, out string fieldName)) fields.Add(fieldName);
            }
        }

        return new MethodBodySummary(calls.Items, strings.Items, fields.Items, maxSwitchBranches);
    }

    private static bool TryResolveCall(MetadataReader md, int token, out string name)
    {
        name = "";
        try
        {
            var handle = MetadataTokens.EntityHandle(token);
            string owner = "";
            string method = "";

            if (handle.Kind == HandleKind.MethodSpecification)
            {
                handle = md.GetMethodSpecification((MethodSpecificationHandle)handle).Method;
            }

            if (handle.Kind == HandleKind.MethodDefinition)
            {
                var def = md.GetMethodDefinition((MethodDefinitionHandle)handle);
                method = md.GetString(def.Name);
                var decl = def.GetDeclaringType();
                if (!decl.IsNil) owner = StripArity(md.GetString(md.GetTypeDefinition(decl).Name));
            }
            else if (handle.Kind == HandleKind.MemberReference)
            {
                var mr = md.GetMemberReference((MemberReferenceHandle)handle);
                method = md.GetString(mr.Name);
                owner = ResolveParentTypeName(md, mr.Parent);
            }
            else
            {
                return false;
            }

            if (string.IsNullOrEmpty(method)) return false;
            if (method == ".ctor" && IgnoredCallOwners.Contains(owner)) return false;
            if (IgnoredCallOwners.Contains(owner) && (method is "GetAwaiter" or "get_IsCompleted" or "GetResult" or "SetResult" or "SetException" or "AwaitUnsafeOnCompleted" or "Start" or "Create"))
            {
                return false;
            }
            if (owner.StartsWith("<>", StringComparison.Ordinal) && method == ".ctor") return false;

            name = owner.Length > 0 ? $"{owner}.{method}" : method;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool TryResolveField(MetadataReader md, int token, out string name)
    {
        name = "";
        try
        {
            var handle = MetadataTokens.EntityHandle(token);
            string field = handle.Kind switch
            {
                HandleKind.FieldDefinition => md.GetString(md.GetFieldDefinition((FieldDefinitionHandle)handle).Name),
                HandleKind.MemberReference => md.GetString(md.GetMemberReference((MemberReferenceHandle)handle).Name),
                _ => ""
            };
            if (string.IsNullOrEmpty(field)) return false;
            // 상태 머신 내부 보일러플레이트 필드는 생략 (실제 캡처 변수·게임 필드만 남김)
            if (field is "<>1__state" or "<>2__current" or "<>t__builder" or "<>u__1" or "<>u__2") return false;
            name = field;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool TryResolveUserString(MetadataReader md, int token, out string value)
    {
        value = "";
        try
        {
            var handle = MetadataTokens.UserStringHandle(token & 0x00FFFFFF);
            string s = md.GetUserString(handle);
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.Replace("\r", "\\r").Replace("\n", "\\n").Trim();
            if (s.Length > 40) s = TextCut.Head(s, 40) + "…";
            value = s;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string ResolveParentTypeName(MetadataReader md, EntityHandle parent) => parent.Kind switch
    {
        HandleKind.TypeDefinition => StripArity(md.GetString(md.GetTypeDefinition((TypeDefinitionHandle)parent).Name)),
        HandleKind.TypeReference => StripArity(md.GetString(md.GetTypeReference((TypeReferenceHandle)parent).Name)),
        HandleKind.TypeSpecification => "",
        _ => ""
    };

    private static string StripArity(string name)
    {
        int tick = name.IndexOf('`');
        return tick >= 0 ? name[..tick] : name;
    }

}
