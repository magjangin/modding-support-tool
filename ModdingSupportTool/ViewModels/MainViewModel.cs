using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModdingSupportTool.Agent;
using ModdingSupportTool.Core;
using ModdingSupportTool.Core.Detection;
using ModdingSupportTool.Models;
using ModdingSupportTool.Services;

namespace ModdingSupportTool.ViewModels;

/// <summary>프리셋 버튼 하나. 이 PC에 경로가 없으면 버튼을 끈다.</summary>
public sealed class PresetItem
{
    public PresetItem(PathPreset preset, Action<PathPreset> apply)
    {
        Preset = preset;
        Exists = Directory.Exists(preset.Path);
        ApplyCommand = new RelayCommand(() => apply(preset));
    }

    public PathPreset Preset { get; }
    public string DisplayName => Preset.DisplayName;
    public string ToolTip => Exists ? Preset.Path : $"{Preset.Path} (이 PC에 없음)";
    public bool Exists { get; }
    public IRelayCommand ApplyCommand { get; }
}

/// <summary>상태 줄 색을 정하는 결과 종류. 소리 없이도 성공·실패를 한눈에 구분하게 한다.</summary>
public enum StatusKind { Idle, Busy, Success, Failure }

public partial class MainViewModel : ViewModelBase, IDisposable
{
    // 로그 창이 무한히 커지면 TextBox 레이아웃이 느려지므로 마지막 부분만 유지한다.
    private const int MaxLogChars = 200_000;
    private const int MaxPendingLogLines = 4_000;

    private readonly DumpService _dumpService;
    private readonly IFilePickerService _filePickerService;
    private readonly IClipboardService _clipboardService;
    private readonly ConcurrentQueue<string> _pendingLog = new();
    private readonly StringBuilder _logBuffer = new();
    private readonly DispatcherTimer _logTimer;

    private int _pendingCount;
    private int _droppedLogLines;
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _detectCts;
    private Task _detectTask = Task.CompletedTask;
    private DumpPlan? _lastPlan;
    private bool _suppressDetection;
    private bool _disposed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSignatureDumperSelected))]
    [NotifyPropertyChangedFor(nameof(IsIlSpySelected))]
    private DumpEngineType _selectedEngine = DumpEngineType.SignatureDumper;

    [ObservableProperty]
    private string _inputPath = string.Empty;

    [ObservableProperty]
    private string _outputPath = AppPaths.DefaultOutputDirectory;

    [ObservableProperty]
    private string _targetAssemblies = DumpService.DefaultTargets;

    [ObservableProperty]
    private bool _ilSpyCreateProject = true;

    [ObservableProperty]
    private bool _ilSpyNestedDirectories = true;

    [ObservableProperty]
    private bool _generateAiOutline = true;

    [ObservableProperty]
    private bool _includeInteropMembers;

    [ObservableProperty]
    private bool _hasOutlineFolder;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBackendKnown))]
    private UnityBackend _detectedBackend = UnityBackend.Unknown;

    [ObservableProperty]
    private string _detectedBackendText = "미감지";

    [ObservableProperty]
    private string _detectionReasonText = string.Empty;

    [ObservableProperty]
    private bool _isAutoDetectEnabled = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartDumpCommand))]
    [NotifyCanExecuteChangedFor(nameof(StartIsilDumpCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelDumpCommand))]
    [NotifyCanExecuteChangedFor(nameof(InstallAgentCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusMessage = "준비 완료";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStatusSuccess))]
    [NotifyPropertyChangedFor(nameof(IsStatusFailure))]
    private StatusKind _statusKind = StatusKind.Idle;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CopyLogCommand))]
    private string _logOutput = string.Empty;

    /// <summary>판별 배지 색 전환용. 미감지·판별 실패면 false(주황), Mono/IL2CPP면 true(초록).</summary>
    public bool IsBackendKnown => DetectedBackend != UnityBackend.Unknown;

    public bool IsStatusSuccess => StatusKind == StatusKind.Success;
    public bool IsStatusFailure => StatusKind == StatusKind.Failure;

    public IReadOnlyList<PresetItem> Presets { get; }

    public string McpCommandText => $"\"{AppPaths.ExecutablePath}\" mcp";

    public bool IsSignatureDumperSelected
    {
        get => SelectedEngine == DumpEngineType.SignatureDumper;
        set
        {
            if (value && SelectedEngine != DumpEngineType.SignatureDumper)
            {
                SelectedEngine = DumpEngineType.SignatureDumper;
            }
        }
    }

    public bool IsIlSpySelected
    {
        get => SelectedEngine == DumpEngineType.IlSpyCmd;
        set
        {
            if (value && SelectedEngine != DumpEngineType.IlSpyCmd)
            {
                SelectedEngine = DumpEngineType.IlSpyCmd;
            }
        }
    }

    public MainViewModel() : this(new DumpService(), new FilePickerService(GetStorageProvider), new ClipboardService(GetClipboard))
    {
    }

    public MainViewModel(DumpService dumpService, IFilePickerService filePickerService, IClipboardService? clipboardService = null)
    {
        _dumpService = dumpService;
        _filePickerService = filePickerService;
        _clipboardService = clipboardService ?? new ClipboardService(GetClipboard);

        _logTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _logTimer.Tick += (_, _) => FlushLog();
        _logTimer.Start();

        Presets = PresetService.Presets.Select(p => new PresetItem(p, preset => InputPath = preset.Path)).ToList();
        InputPath = PresetService.ResolveInitialPath();
        RefreshHasOutlineFolder();
    }

    partial void OnInputPathChanged(string value)
    {
        if (_suppressDetection || _disposed) return;
        _detectTask = DetectBackendAsync(value, debounce: true);
    }

    partial void OnOutputPathChanged(string value) => RefreshHasOutlineFolder();

    public void RefreshHasOutlineFolder()
    {
        string outlineDir = DumpService.GetOutlineDirectory(OutputPath);
        HasOutlineFolder = !string.IsNullOrWhiteSpace(outlineDir) && Directory.Exists(outlineDir);
    }

    private static void ReplaceCts(ref CancellationTokenSource? slot, CancellationTokenSource next)
    {
        var prev = Interlocked.Exchange(ref slot, next);
        if (prev != null)
        {
            // 이전 작업이 아직 토큰을 참조 중일 수 있으므로 여기서는 취소만 하고, 해제는 소유한 finally에 맡긴다.
            try { prev.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    // 경로를 입력하는 동안 키 입력마다 폴더를 뒤지지 않도록 잠깐 기다렸다가, UI 스레드 밖에서 판별한다.
    // 새 입력이 오면 이전 판별은 취소한다.
    private async Task DetectBackendAsync(string path, bool debounce)
    {
        var cts = new CancellationTokenSource();
        ReplaceCts(ref _detectCts, cts);

        try
        {
            if (_disposed) return;

            if (string.IsNullOrWhiteSpace(path))
            {
                _lastPlan = null;
                DetectedBackend = UnityBackend.Unknown;
                DetectedBackendText = "경로 미입력";
                DetectionReasonText = string.Empty;
                return;
            }

            if (debounce) await Task.Delay(300, cts.Token);
            DetectedBackendText = "판별 중...";
            var plan = await Task.Run(() => DumpService.Plan(path, null, cts.Token), cts.Token);
            if (!cts.IsCancellationRequested && !_disposed) ApplyDetection(plan);
        }
        catch (OperationCanceledException)
        {
            // 더 새로운 입력이 들어와서 이 판별은 버린다.
        }
        catch (ObjectDisposedException)
        {
            // 종료 또는 재입력으로 토큰이 정리됨.
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                DetectedBackend = UnityBackend.Unknown;
                DetectedBackendText = "판별 실패";
                DetectionReasonText = ex.Message;
            }
        }
        finally
        {
            Interlocked.CompareExchange(ref _detectCts, null, cts);
            cts.Dispose();
        }
    }

    private void ApplyDetection(DumpPlan plan)
    {
        _lastPlan = plan;
        var result = plan.Detection;
        DetectedBackend = result.Backend;
        DetectionReasonText = result.Reason;
        DetectedBackendText = result.Backend switch
        {
            UnityBackend.Il2Cpp => "Unity IL2CPP",
            UnityBackend.Mono => "Unity Mono",
            _ => "미감지 (비Unity / 수동 선택 필요)"
        };

        if (result.Backend == UnityBackend.Unknown || !IsAutoDetectEnabled) return;

        SelectedEngine = plan.Engine;
        string label = result.Backend == UnityBackend.Il2Cpp ? "IL2CPP" : "Mono";
        if (plan.InputPathAdjusted)
        {
            AppendLog($"[엔진 자동 감지] {label} 감지 ({result.Reason}) -> {DumpService.EngineDisplayName(plan.Engine)} 자동 선택됨 & 어셈블리 경로 설정: {plan.InputPath}");
            _suppressDetection = true;
            try { InputPath = plan.InputPath; }
            finally { _suppressDetection = false; }
        }
        else
        {
            AppendLog($"[엔진 자동 감지] {label} 감지 ({result.Reason}) -> {DumpService.EngineDisplayName(plan.Engine)} 선택됨");
        }
    }

    private static IStorageProvider? GetStorageProvider()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            return desktop.MainWindow?.StorageProvider;
        }
        return null;
    }

    private static IClipboard? GetClipboard()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            return desktop.MainWindow?.Clipboard;
        }
        return null;
    }

    private void SetStatus(string message, StatusKind kind)
    {
        StatusMessage = message;
        StatusKind = kind;
    }

    private static string FormatElapsed(TimeSpan elapsed) =>
        elapsed.TotalMinutes >= 1 ? $"{(int)elapsed.TotalMinutes}분 {elapsed.Seconds}초" : $"{elapsed.TotalSeconds:F1}초";

    [RelayCommand]
    private async Task SelectInputFolderAsync()
    {
        var folder = await _filePickerService.PickFolderAsync(InputPath);
        if (!string.IsNullOrWhiteSpace(folder))
        {
            InputPath = folder;
        }
    }

    [RelayCommand]
    private async Task SelectInputFileAsync()
    {
        var file = await _filePickerService.PickFileAsync("대상 어셈블리 DLL 선택", new[] { "*.dll" });
        if (!string.IsNullOrWhiteSpace(file))
        {
            InputPath = file;
        }
    }

    [RelayCommand]
    private async Task SelectOutputFolderAsync()
    {
        var folder = await _filePickerService.PickFolderAsync(OutputPath);
        if (!string.IsNullOrWhiteSpace(folder))
        {
            OutputPath = folder;
        }
    }

    [RelayCommand]
    private void TriggerAutoDetect()
    {
        _detectTask = DetectBackendAsync(InputPath, debounce: false);
    }

    private bool CanStartDump() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanStartDump))]
    private async Task StartDumpAsync()
    {
        IsBusy = true;
        SetStatus("덤프 작업 진행 중...", StatusKind.Busy);
        var cts = new CancellationTokenSource();
        ReplaceCts(ref _cts, cts);
        var watch = Stopwatch.StartNew();

        AppendLog($"[{DateTime.Now:HH:mm:ss}] 덤프 작업을 시작합니다...");

        try
        {
            // 경로를 막 바꿨다면 판별이 끝나야 엔진·입력 폴더가 맞는다. 판별을 기다리는 동안 눌린 중지도 반영한다.
            await _detectTask.WaitAsync(cts.Token);

            var request = new DumpRequest
            {
                Engine = SelectedEngine,
                InputPath = InputPath,
                OutputDirectory = OutputPath,
                TargetAssemblyNames = TargetAssemblies,
                IlSpyCreateProject = IlSpyCreateProject,
                IlSpyNestedDirectories = IlSpyNestedDirectories,
                GenerateAiOutline = GenerateAiOutline,
                IncludeInteropMembers = IncludeInteropMembers,
                Backend = _lastPlan?.Detection.Backend ?? UnityBackend.Unknown,
                Game = _lastPlan?.Game
            };

            // 필드(_cts)가 아니라 이 작업의 토큰을 쓴다. 창을 닫으면 Dispose가 필드를 비워 NullReferenceException이 났다.
            var result = await _dumpService.RunDumpAsync(request, AppendLog, cts.Token);
            SetStatus(result.IsSuccess ? $"덤프 완료 ({FormatElapsed(watch.Elapsed)})" : "덤프 실패 (로그 확인)",
                result.IsSuccess ? StatusKind.Success : StatusKind.Failure);
            RefreshHasOutlineFolder();
        }
        catch (OperationCanceledException)
        {
            SetStatus("작업 취소됨", StatusKind.Idle);
            AppendLog("[알림] 작업이 취소되었습니다.");
        }
        catch (Exception ex)
        {
            SetStatus("덤프 실패", StatusKind.Failure);
            AppendLog($"[오류 발생] {ex.Message}");
        }
        finally
        {
            IsBusy = false;
            if (ReferenceEquals(Interlocked.CompareExchange(ref _cts, null, cts), cts))
            {
                cts.Dispose();
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanStartDump))]
    private async Task StartIsilDumpAsync()
    {
        if (string.IsNullOrWhiteSpace(InputPath))
        {
            AppendLog("[경고] 먼저 게임 폴더나 어셈블리 경로를 지정하세요.");
            SetStatus("게임 폴더나 어셈블리 경로를 먼저 지정하세요", StatusKind.Failure);
            return;
        }

        IsBusy = true;
        SetStatus("ISIL 덤프 진행 중...", StatusKind.Busy);
        var cts = new CancellationTokenSource();
        ReplaceCts(ref _cts, cts);

        AppendLog($"[{DateTime.Now:HH:mm:ss}] Cpp2IL ISIL 덤프를 시작합니다...");

        try
        {
            await _detectTask.WaitAsync(cts.Token);
            string effectiveGame = _lastPlan?.Game?.Root ?? (Directory.Exists(InputPath) ? InputPath : Path.GetDirectoryName(InputPath) ?? InputPath);
            string isilOut = Path.Combine(effectiveGame, "IsilDump");

            var result = await Core.Isil.IsilDumper.RunDumpAsync(effectiveGame, isilOut, AppendLog, cts.Token);
            SetStatus(result.Success ? $"ISIL 덤프 완료 ({FormatElapsed(result.Elapsed)})" : "ISIL 덤프 실패 (로그 확인)",
                result.Success ? StatusKind.Success : StatusKind.Failure);
            if (result.Success)
            {
                AppendLog($"[완료] ISIL 덤프 성공: {result.OutputDirectory} (파일 {result.FileCount:N0}개, {result.Elapsed.TotalSeconds:F1}초)");
                AppendLog("이제 CLI('isil', 'search-isil') 또는 MCP('inspect_isil_method', 'search_isil')로 메서드 본문/로직을 조회할 수 있습니다.");
            }
            else
            {
                AppendLog($"[실패] {result.Problem}");
            }
        }
        catch (OperationCanceledException)
        {
            SetStatus("작업 취소됨", StatusKind.Idle);
            AppendLog("[알림] ISIL 덤프 작업이 취소되었습니다.");
        }
        catch (Exception ex)
        {
            SetStatus("ISIL 덤프 실패", StatusKind.Failure);
            AppendLog($"[오류 발생] {ex.Message}");
        }
        finally
        {
            IsBusy = false;
            if (ReferenceEquals(Interlocked.CompareExchange(ref _cts, null, cts), cts))
            {
                cts.Dispose();
            }
        }
    }

    private bool CanCancelDump() => IsBusy;

    [RelayCommand(CanExecute = nameof(CanCancelDump))]
    private void CancelDump()
    {
        var cts = Volatile.Read(ref _cts);
        if (cts == null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    [RelayCommand]
    private void ClearLog()
    {
        while (_pendingLog.TryDequeue(out _)) { Interlocked.Decrement(ref _pendingCount); }
        Interlocked.Exchange(ref _droppedLogLines, 0);
        _logBuffer.Clear();
        LogOutput = string.Empty;
    }

    [RelayCommand]
    private void OpenOutputFolder()
    {
        OpenFolderInExplorer(OutputPath);
    }

    [RelayCommand]
    private void OpenOutlineFolder()
    {
        OpenFolderInExplorer(DumpService.GetOutlineDirectory(OutputPath));
    }

    [RelayCommand]
    private async Task ExportSignatureDumperAsync()
    {
        AppendLog("[내보내기] SignatureDumper 소스 프로젝트를 내보낼 대상 폴더를 선택하세요...");

        var targetFolder = await _filePickerService.PickFolderAsync();
        if (string.IsNullOrWhiteSpace(targetFolder))
        {
            AppendLog("[내보내기 취소] 폴더가 선택되지 않았습니다.");
            return;
        }

        try
        {
            await SignatureDumperExporter.ExportToDirectoryAsync(targetFolder);
            AppendLog($"[내보내기 성공] SignatureDumper 프로젝트가 다음 경로에 생성되었습니다:\n  {targetFolder}");
            foreach (var file in SignatureDumperExporter.ExportedFiles) AppendLog($"  - {file}");

            SetStatus("SignatureDumper 소스 내보내기 완료", StatusKind.Success);
            OpenFolderInExplorer(targetFolder);
        }
        catch (Exception ex)
        {
            AppendLog($"[내보내기 실패] {ex.Message}");
            SetStatus("내보내기 실패", StatusKind.Failure);
        }
    }

    // ───────────────────────────── AI 에이전트 연동 ─────────────────────────────

    [RelayCommand(CanExecute = nameof(CanStartDump))]
    private async Task InstallAgentAsync()
    {
        IsBusy = true;
        SetStatus("AI 에이전트 연동 설치 중...", StatusKind.Busy);
        var cts = new CancellationTokenSource();
        ReplaceCts(ref _cts, cts);
        try
        {
            // 이 PC에서 감지된 에이전트(Claude Code, Antigravity, Gemini CLI)에 스킬 설치 + MCP 등록
            bool ok = await Task.Run(() => AgentInstaller.InstallAsync(new AgentInstallOptions { UserScope = true, RegisterMcp = true }, AppendLog, cts.Token), cts.Token);
            SetStatus(ok ? "AI 에이전트 연동 완료 (에이전트 재시작 필요)" : "AI 에이전트 연동 일부 실패 (로그 확인)",
                ok ? StatusKind.Success : StatusKind.Failure);
        }
        catch (OperationCanceledException)
        {
            SetStatus("작업 취소됨", StatusKind.Idle);
            AppendLog("[알림] AI 에이전트 연동 설치가 취소되었습니다.");
        }
        catch (Exception ex)
        {
            AppendLog($"[에이전트 설치 오류] {ex.Message}");
            SetStatus("AI 에이전트 연동 실패", StatusKind.Failure);
        }
        finally
        {
            IsBusy = false;
            Interlocked.CompareExchange(ref _cts, null, cts);
            cts.Dispose();
        }
    }

    // 상태 조회는 PATH·홈 폴더를 훑으므로 UI 스레드 밖에서 돌린다. (네트워크 드라이브가 PATH에 있으면 창이 멈췄다)
    [RelayCommand]
    private async Task ShowAgentStatusAsync()
    {
        try
        {
            await Task.Run(() => AgentInstaller.PrintStatus(new AgentInstallOptions(), AppendLog));
            AppendLog($"MCP 서버 명령: {McpCommandText}");
        }
        catch (Exception ex)
        {
            AppendLog($"[연동 상태 조회 실패] {ex.Message}");
        }
    }

    /// <summary>
    /// 창에 끌어다 놓은 폴더·파일을 입력 경로로 쓴다. 작업 중에는 바꾸지 않는다(진행 중인 덤프의 입력이 화면과 달라지지 않게).
    /// 경로가 바뀌면 OnInputPathChanged가 판별을 다시 돌린다.
    /// </summary>
    public bool AcceptDroppedPath(string? path)
    {
        if (IsBusy)
        {
            SetStatus("작업 중에는 입력 경로를 바꿀 수 없습니다", StatusKind.Failure);
            return false;
        }

        if (string.IsNullOrWhiteSpace(path) || (!Directory.Exists(path) && !File.Exists(path)))
        {
            SetStatus("이 PC의 폴더나 DLL 파일만 끌어다 놓을 수 있습니다", StatusKind.Failure);
            return false;
        }

        InputPath = path;
        AppendLog($"[입력 경로] 끌어다 놓은 경로로 바꿨습니다: {path}");
        SetStatus($"입력 경로: {Path.GetFileName(path.TrimEnd('\\', '/'))}", StatusKind.Idle);
        return true;
    }

    [RelayCommand]
    private async Task CopyMcpCommandAsync()
    {
        bool ok = await _clipboardService.SetTextAsync(McpCommandText);
        SetStatus(ok ? "MCP 명령을 클립보드에 복사했습니다" : "클립보드에 복사하지 못했습니다", ok ? StatusKind.Success : StatusKind.Failure);
    }

    private bool CanCopyLog() => !string.IsNullOrEmpty(LogOutput);

    [RelayCommand(CanExecute = nameof(CanCopyLog))]
    private async Task CopyLogAsync()
    {
        FlushLog();
        bool ok = await _clipboardService.SetTextAsync(LogOutput);
        SetStatus(ok ? "로그를 클립보드에 복사했습니다" : "클립보드에 복사하지 못했습니다", ok ? StatusKind.Success : StatusKind.Failure);
    }

    private void OpenFolderInExplorer(string path)
    {
        if (Directory.Exists(path))
        {
            try
            {
                using var _ = Process.Start(new ProcessStartInfo
                {
                    FileName = path,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                AppendLog($"[폴더 열기 실패] {ex.Message}");
            }
        }
        else
        {
            AppendLog($"[경고] 대상 폴더가 존재하지 않습니다: {path}");
        }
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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _logTimer.Stop();

        // 진행 중인 작업이 아직 CTS.Token을 참조 중일 수 있으므로 여기서는 취소만 요청한다.
        // CTS 해제는 각 작업의 finally 블록이 안전하게 수행한다.
        var detectCts = Volatile.Read(ref _detectCts);
        if (detectCts != null)
        {
            try { detectCts.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        var dumpCts = Volatile.Read(ref _cts);
        if (dumpCts != null)
        {
            try { dumpCts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }
}
