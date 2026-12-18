using System;
using System.Threading.Tasks;
using Avalonia.Input.Platform;

namespace ModdingSupportTool.Services;

public interface IClipboardService
{
    /// <summary>텍스트를 클립보드에 넣는다. 창이 없거나 클립보드를 쓸 수 없으면 false.</summary>
    Task<bool> SetTextAsync(string text);
}

/// <summary>메인 창의 클립보드를 쓰는 기본 구현. 창을 늦게 얻도록 Func로 받는다 (뷰모델이 창보다 먼저 만들어짐).</summary>
public sealed class ClipboardService : IClipboardService
{
    private readonly Func<IClipboard?> _clipboardProvider;

    public ClipboardService(Func<IClipboard?> clipboardProvider)
    {
        _clipboardProvider = clipboardProvider;
    }

    public async Task<bool> SetTextAsync(string text)
    {
        var clipboard = _clipboardProvider();
        if (clipboard == null) return false;
        try
        {
            await clipboard.SetTextAsync(text);
            return true;
        }
        catch (Exception)
        {
            // 다른 프로그램이 클립보드를 잡고 있으면 실패할 수 있다. 호출한 쪽이 상태 줄에 알린다.
            return false;
        }
    }
}
