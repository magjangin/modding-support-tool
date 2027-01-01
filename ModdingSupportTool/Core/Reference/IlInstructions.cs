using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace ModdingSupportTool.Core.Reference;

/// <summary>메서드 본문의 IL을 명령 단위로 읽는다. 토큰 매핑과 본문 요약이 함께 쓴다.</summary>
internal static class IlInstructions
{
    private static readonly Dictionary<ushort, OperandType> OperandTypes = BuildOperandTable();

    /// <summary>
    /// (명령, 인자)를 차례로 돌려준다. 인자는 토큰·4바이트 값이면 그 값, switch면 갈래 수, 나머지는 0이다.
    /// 본문을 열 수 없거나 모르는 명령을 만나면 거기서 끝낸다.
    /// </summary>
    public static IEnumerable<(ushort Op, int Operand)> Read(PEReader pe, MethodDefinition method)
    {
        BlobReader il;
        try { il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILReader(); }
        catch (Exception) { yield break; }

        while (il.RemainingBytes > 0)
        {
            ushort op = il.ReadByte();
            if (op == 0xFE)
            {
                if (il.RemainingBytes == 0) yield break;
                op = (ushort)(0xFE00 | il.ReadByte());
            }
            if (!OperandTypes.TryGetValue(op, out var operandType)) yield break;
            yield return (op, ReadOperand(ref il, operandType));
        }
    }

    private static int ReadOperand(ref BlobReader il, OperandType type)
    {
        switch (type)
        {
            case OperandType.InlineNone:
                return 0;
            case OperandType.ShortInlineBrTarget:
            case OperandType.ShortInlineI:
            case OperandType.ShortInlineVar:
                il.ReadByte();
                return 0;
            case OperandType.InlineVar:
                il.ReadUInt16();
                return 0;
            case OperandType.InlineI8:
            case OperandType.InlineR:
                il.ReadInt64();
                return 0;
            case OperandType.InlineSwitch:
                int count = il.ReadInt32();
                for (int i = 0; i < count && il.RemainingBytes >= 4; i++) il.ReadInt32();
                return count;
            default:
                return il.ReadInt32(); // 4바이트: 정수·분기·토큰·float32
        }
    }

    private static Dictionary<ushort, OperandType> BuildOperandTable()
    {
        var table = new Dictionary<ushort, OperandType>();
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is OpCode code) table[(ushort)code.Value] = code.OperandType;
        }
        return table;
    }
}

/// <summary>처음 나온 순서를 지키며 겹치지 않게, 정한 개수까지만 모은다.</summary>
internal sealed class UniqueList(int limit)
{
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    public List<string> Items { get; } = new();
    public bool IsFull => Items.Count >= limit;

    public void Add(string item)
    {
        if (_seen.Add(item)) Items.Add(item);
    }
}
