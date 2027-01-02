using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using ModdingSupportTool.Agent;
using ModdingSupportTool.Core;
using ModdingSupportTool.Core.Detection;
using ModdingSupportTool.Services;

namespace ModdingSupportTool.ViewModels;

public partial class MainViewModel
{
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

    [RelayCommand]
    private async Task CopyMcpCommandAsync()
    {
        bool ok = await _clipboardService.SetTextAsync(McpCommandText);
        SetStatus(ok ? "MCP 명령을 클립보드에 복사했습니다" : "클립보드에 복사하지 못했습니다", ok ? StatusKind.Success : StatusKind.Failure);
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
}
