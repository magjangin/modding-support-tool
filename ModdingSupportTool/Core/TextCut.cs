namespace ModdingSupportTool.Core;

/// <summary>
/// 긴 출력(레퍼런스 소스·ISIL·클로저 보고서)을 글자 수 한도로 자를 때 쓴다.
/// 단순히 text[..max]로 자르면 이모지·보충 평면 문자의 서로게이트 쌍이 반으로 갈려 JSON 직렬화 시 U+FFFD가 섞이므로,
/// 자르는 위치가 상위 서로게이트 바로 뒤면 한 글자 앞에서 자른다.
/// </summary>
internal static class TextCut
{
    /// <summary>text가 max자보다 길면 서로게이트 쌍을 깨지 않는 위치에서 자른 앞부분을, 아니면 text 그대로를 돌려준다.</summary>
    public static string Head(string text, int max)
    {
        if (max <= 0 || text.Length <= max) return text;
        int cut = max;
        if (char.IsHighSurrogate(text[cut - 1])) cut--;
        return text[..cut];
    }
}
