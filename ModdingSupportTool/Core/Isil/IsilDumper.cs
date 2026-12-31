using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ModdingSupportTool.Core.Detection;

namespace ModdingSupportTool.Core.Isil;

public sealed record IsilDumpResult(
    bool Success,
    string OutputDirectory,
    string? Problem = null,
    int FileCount = 0,
    TimeSpan Elapsed = default);

public static class IsilDumper
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(60); // 큰 게임을 HDD에 풀면 파일 수만 개를 쓰느라 오래 걸린다

    public static async Task<IsilDumpResult> RunDumpAsync(
        string gamePath,
        string? outputDir = null,
        Action<string>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();

        string? cpp2ilExe = IsilLocator.FindCpp2IlExe(gamePath);
        if (cpp2ilExe == null || !File.Exists(cpp2ilExe))
        {
            return new IsilDumpResult(
                false,
                outputDir ?? "",
                $"Cpp2IL.exe를 찾을 수 없습니다.\n" +
                $"게임 폴더({gamePath}) 내의 MelonLoader/Dependencies/Il2CppAssemblyGenerator/Cpp2IL/Cpp2IL.exe 가 있는지 확인하거나, " +
                $"MelonLoader로 게임을 최소 1회 실행하여 Cpp2IL 종속성을 내려받게 해주세요.");
        }

        var game = GameLocator.Find(gamePath);
        string effectiveGameRoot = game?.Root ?? (Directory.Exists(gamePath) ? gamePath : Path.GetDirectoryName(gamePath) ?? gamePath);

        if (string.IsNullOrWhiteSpace(outputDir))
        {
            outputDir = Path.Combine(effectiveGameRoot, "IsilDump");
        }

        try
        {
            Directory.CreateDirectory(outputDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new IsilDumpResult(false, outputDir, $"출력 폴더를 만들 수 없습니다: {outputDir} ({ex.Message})");
        }

        progress?.Invoke($"[IsilDumper] Cpp2IL 실행 준비: {cpp2ilExe}");
        progress?.Invoke($"[IsilDumper] 대상 게임: {effectiveGameRoot}");
        progress?.Invoke($"[IsilDumper] 출력 폴더: {outputDir}");

        var psi = new ProcessStartInfo
        {
            FileName = cpp2ilExe,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // Cpp2IL은 .NET 앱이라 UTF-8로 쓴다. 기본(시스템 코드 페이지)으로 읽으면 한글 게임 경로가 깨진다.
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(cpp2ilExe) ?? effectiveGameRoot
        };
        psi.ArgumentList.Add("--game-path");
        psi.ArgumentList.Add(effectiveGameRoot);
        psi.ArgumentList.Add("--output-as");
        psi.ArgumentList.Add("isil");
        psi.ArgumentList.Add("--output-to");
        psi.ArgumentList.Add(outputDir);

        using var process = new Process { StartInfo = psi };

        process.OutputDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                progress?.Invoke($"[Cpp2IL] {e.Data}");
            }
        };

        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                progress?.Invoke($"[Cpp2IL:ERR] {e.Data}");
            }
        };

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(DefaultTimeout);

        try
        {
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            await process.WaitForExitAsync(timeoutCts.Token);
            // 비동기 stdout/stderr 콜백이 남은 버퍼를 모두 비울 때까지 백그라운드에서 제한 시간 내 대기한다.
            await Task.Run(() => { try { process.WaitForExit(5000); } catch { } });
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception) { /* 이미 종료됨 */ }
            await Task.Run(() => { try { process.WaitForExit(3000); } catch { } });
            string reason = ct.IsCancellationRequested
                ? "사용자에 의해 Cpp2IL 덤프 작업이 취소되었습니다."
                : $"Cpp2IL 덤프 작업이 제한 시간({DefaultTimeout.TotalMinutes:0}분)을 초과해 종료되었습니다.";
            return new IsilDumpResult(false, outputDir, reason, Elapsed: sw.Elapsed);
        }
        catch (Exception ex)
        {
            return new IsilDumpResult(false, outputDir, $"Cpp2IL 프로세스 실행 실패: {ex.Message}");
        }

        sw.Stop();

        // 종료 코드를 먼저 본다. 실패했는데 예전 덤프가 폴더에 남아 있으면 성공으로 잘못 보고하던 문제를 막는다.
        if (process.ExitCode != 0)
        {
            return new IsilDumpResult(false, outputDir, $"Cpp2IL 종료 코드: {process.ExitCode} (위 [Cpp2IL] 로그를 확인하세요)", Elapsed: sw.Elapsed);
        }

        if (!IsilLocator.LooksLikeIsilDirectory(outputDir, out var resolvedDir))
        {
            return new IsilDumpResult(false, outputDir, "Cpp2IL은 정상 종료했지만 덤프된 ISIL .txt 파일을 찾지 못했습니다.", Elapsed: sw.Elapsed);
        }

        IsilFileIndex.Invalidate(resolvedDir);
        int fileCount = 0;
        try
        {
            fileCount = IsilFileIndex.Get(resolvedDir).Files.Count;
        }
        catch (Exception)
        {
            // 파일 수는 보고용이라 세지 못해도 덤프 자체는 성공이다.
        }

        return new IsilDumpResult(true, resolvedDir, FileCount: fileCount, Elapsed: sw.Elapsed);
    }
}
