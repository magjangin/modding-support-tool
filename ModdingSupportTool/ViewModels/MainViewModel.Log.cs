using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;

namespace ModdingSupportTool.ViewModels;

public partial class MainViewModel
{
    [RelayCommand]
    private void ClearLog()
    {
        while (_pendingLog.TryDequeue(out _)) { Interlocked.Decrement(ref _pendingCount); }
        Interlocked.Exchange(ref _droppedLogLines, 0);
        _logBuffer.Clear();
        LogOutput = string.Empty;
    }

    private bool CanCopyLog() => !string.IsNullOrEmpty(LogOutput);

    [RelayCommand(CanExecute = nameof(CanCopyLog))]
    private async Task CopyLogAsync()
    {
        FlushLog();
        bool ok = await _clipboardService.SetTextAsync(LogOutput);
        SetStatus(ok ? "로그를 클립보드에 복사했습니다" : "클립보드에 복사하지 못했습니다", ok ? StatusKind.Success : StatusKind.Failure);
    }

    // 어느 스레드에서 불러도 된다. 실제 화면 반영은 FlushLog가 150ms마다 모아서 한 번에 한다.
    // 고속 출력으로 큐가 과도하게 쌓이면 오래된 줄을 버려 메모리 급증을 막는다.
    private void AppendLog(string message)
    {
        if (_disposed) return;
        _pendingLog.Enqueue(message);
        if (Interlocked.Increment(ref _pendingCount) > MaxPendingLogLines && _pendingLog.TryDequeue(out _))
        {
            Interlocked.Decrement(ref _pendingCount);
            Interlocked.Increment(ref _droppedLogLines);
        }
    }

    private void FlushLog()
    {
        if (_disposed || (_pendingLog.IsEmpty && Volatile.Read(ref _droppedLogLines) == 0)) return;

        int dropped = Interlocked.Exchange(ref _droppedLogLines, 0);
        if (dropped > 0)
        {
            if (_logBuffer.Length > 0) _logBuffer.Append('\n');
            _logBuffer.Append($"[... 고속 출력으로 이전 로그 {dropped:N0}줄 생략됨 ...]");
        }

        int drained = 0;
        while (_pendingLog.TryDequeue(out var line))
        {
            Interlocked.Decrement(ref _pendingCount);
            if (_logBuffer.Length > 0) _logBuffer.Append('\n');
            _logBuffer.Append(line);
            drained++;

            if (_logBuffer.Length > MaxLogChars * 2)
            {
                TrimLogBuffer();
            }
        }

        if (dropped == 0 && drained == 0) return;

        if (_logBuffer.Length > MaxLogChars)
        {
            TrimLogBuffer();
        }

        LogOutput = _logBuffer.ToString();
    }

    private void TrimLogBuffer()
    {
        int cut = _logBuffer.Length - MaxLogChars;
        if (cut <= 0) return;
        int searchEnd = Math.Min(_logBuffer.Length, cut + 4096);
        int newlineOffset = -1;
        for (int i = cut; i < searchEnd; i++)
        {
            if (_logBuffer[i] == '\n')
            {
                newlineOffset = i;
                break;
            }
        }
        _logBuffer.Remove(0, newlineOffset >= 0 ? newlineOffset + 1 : cut);
    }
}
