using System;
using System.IO;
using System.Linq;
using System.Text;

namespace ModdingSupportTool.Core.Isil;

/// <summary>
/// ISIL 파일에 검색어가 들어 있는지 대소문자 구분 없이 빠르게 거른다.
/// ISIL 덤프는 수백 MB(Muse Dash 343 MB)라 파일마다 UTF-16 문자열로 디코딩하면 그 비용이 검색 시간 대부분을 차지한다.
/// 검색어가 ASCII이면(호출 이름·필드·주소 등 거의 전부) UTF-8 바이트에서 바로 찾고, 맞는 파일만 디코딩한다.
/// </summary>
internal sealed class IsilTextMatcher
{
    private static readonly byte[] Utf8Bom = { 0xEF, 0xBB, 0xBF };

    private readonly byte[]? _primaryAsciiLower;

    public IsilTextMatcher(string query)
    {
        Query = query.Trim();
        Tokens = Query.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

        // 여러 단어 중 가장 긴 단어를 1차 필터용(Primary) 키워드로 삼는다 (가장 희귀하므로 불필요한 디코딩을 최소화)
        string primary = Tokens.OrderByDescending(t => t.Length).FirstOrDefault() ?? Query;
        if (primary.Length > 0 && Ascii.IsValid(primary))
        {
            _primaryAsciiLower = Encoding.ASCII.GetBytes(primary.ToLowerInvariant());
        }
    }

    public string Query { get; }
    public string[] Tokens { get; }

    /// <summary>파일에 검색어가 있으면 내용을, 없으면 null을 돌려준다.</summary>
    public string? ReadIfContains(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (_primaryAsciiLower != null)
        {
            return ContainsAsciiIgnoreCase(bytes, _primaryAsciiLower) ? Decode(bytes) : null;
        }

        string text = Decode(bytes);
        for (int i = 0; i < Tokens.Length; i++)
        {
            if (!text.Contains(Tokens[i], StringComparison.OrdinalIgnoreCase)) return null;
        }
        return text;
    }

    private static string Decode(byte[] bytes)
    {
        int skip = bytes.AsSpan().StartsWith(Utf8Bom) ? Utf8Bom.Length : 0;
        return Encoding.UTF8.GetString(bytes, skip, bytes.Length - skip);
    }

    // 첫 글자(대·소문자 둘 다)를 벡터화된 IndexOfAny로 건너뛰며 찾고, 후보 위치에서만 나머지를 비교한다.
    internal static bool ContainsAsciiIgnoreCase(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needleLower)
    {
        if (needleLower.IsEmpty) return true;
        byte lower = needleLower[0];
        byte upper = lower is >= (byte)'a' and <= (byte)'z' ? (byte)(lower - 32) : lower;

        int position = 0;
        while (haystack.Length - position >= needleLower.Length)
        {
            var rest = haystack[position..];
            int found = lower == upper ? rest.IndexOf(lower) : rest.IndexOfAny(lower, upper);
            if (found < 0) return false;

            position += found;
            if (haystack.Length - position < needleLower.Length) return false;
            if (Ascii.EqualsIgnoreCase(haystack.Slice(position, needleLower.Length), needleLower)) return true;
            position++;
        }
        return false;
    }
}
