using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
