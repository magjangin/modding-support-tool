using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ModdingSupportTool.Core;
using ModdingSupportTool.Core.Detection;

namespace ModdingSupportTool.Agent;

public static partial class AgentInstaller
{
    // ───────────────────────────── 스킬 파일 출처 ─────────────────────────────

    private const int MaxRedirects = 5;
    private const int MaxRemoteFileBytes = 5 * 1024 * 1024;

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            // 리다이렉트 대상이 사설 IP·내부망으로 우회하지 못하도록 직접 따라가며 매 홉을 검증한다.
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(10)
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"ModdingSupportTool/{AppPaths.Version}");
        return client;
    }

    internal static async Task ValidateRemoteUriAsync(Uri uri, CancellationToken ct)
    {
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new HttpRequestException($"허용되지 않는 URL 스킴입니다: {uri.Scheme}");
        }
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new HttpRequestException("자격 증명(user:pass@)이 포함된 URL은 허용하지 않습니다.");
        }

        string host = uri.DnsSafeHost.TrimEnd('.');
        if (string.IsNullOrWhiteSpace(host))
        {
            throw new HttpRequestException("호스트가 비어 있는 URL입니다.");
        }
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
        {
            throw new HttpRequestException($"로컬 호스트 URL은 허용하지 않습니다: {host}");
        }

        if (IPAddress.TryParse(host, out var literalIp))
        {
            if (IsBlockedIpAddress(literalIp))
            {
                throw new HttpRequestException($"내부·예약 IP 주소는 허용하지 않습니다: {literalIp}");
            }
            return;
        }

        IPAddress[] addresses;
        try
        {
            addresses = await Dns.GetHostAddressesAsync(host, ct);
        }
        catch (SocketException ex)
        {
            throw new HttpRequestException($"호스트 주소를 확인할 수 없습니다: {host} ({ex.Message})", ex);
        }

        if (addresses.Length == 0)
        {
            throw new HttpRequestException($"호스트 주소가 비어 있습니다: {host}");
        }
        foreach (var addr in addresses)
        {
            if (IsBlockedIpAddress(addr))
            {
                throw new HttpRequestException($"내부·예약 IP로 해석되는 호스트는 허용하지 않습니다: {host} ({addr})");
            }
        }
    }

    internal static bool IsBlockedIpAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();

        if (IPAddress.IsLoopback(address)) return true;
        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ||
            address.Equals(IPAddress.Broadcast) || address.Equals(IPAddress.None)) return true;

        byte[] bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork && bytes.Length == 4)
        {
            return bytes[0] switch
            {
                0 => true,                                           // 0.0.0.0/8
                10 => true,                                          // 10.0.0.0/8 (사설)
                100 when bytes[1] is >= 64 and <= 127 => true,       // 100.64.0.0/10 (CGNAT)
                127 => true,                                         // 127.0.0.0/8 (루프백)
                169 when bytes[1] == 254 => true,                    // 169.254.0.0/16 (링크 로컬/메타데이터)
                172 when bytes[1] is >= 16 and <= 31 => true,        // 172.16.0.0/12 (사설)
                192 when bytes[1] == 0 && bytes[2] == 0 => true,     // 192.0.0.0/24
                192 when bytes[1] == 168 => true,                    // 192.168.0.0/16 (사설)
                >= 224 => true,                                      // 멀티캐스트·예약
                _ => false
            };
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6 && bytes.Length == 16)
        {
            if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast || address.IsIPv6Teredo)
                return true;
            // fc00::/7 (Unique Local Address)
            if ((bytes[0] & 0xFE) == 0xFC) return true;
            // :: (미지정)
            if (bytes.All(b => b == 0)) return true;
            return false;
        }

        return true;
    }

    private static async Task<byte[]> DownloadBytesSafelyAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var current))
        {
            throw new HttpRequestException($"잘못된 URL입니다: {url}");
        }

        for (int hop = 0; hop <= MaxRedirects; hop++)
        {
            await ValidateRemoteUriAsync(current, ct);
            using var response = await SharedHttpClient.GetAsync(current, HttpCompletionOption.ResponseHeadersRead, ct);
            int code = (int)response.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308)
            {
                if (hop == MaxRedirects)
                {
                    throw new HttpRequestException($"리다이렉트 횟수({MaxRedirects}회)를 초과했습니다: {url}");
                }
                var location = response.Headers.Location
                    ?? throw new HttpRequestException($"Location 헤더가 없는 리다이렉트 응답({code})입니다: {current}");
                current = location.IsAbsoluteUri ? location : new Uri(current, location);
                continue;
            }

            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is > MaxRemoteFileBytes)
            {
                throw new HttpRequestException($"스킬 파일 크기가 허용 한도({MaxRemoteFileBytes / (1024 * 1024)} MiB)를 초과했습니다: {current}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var ms = new MemoryStream();
            var buffer = new byte[16384];
            int total = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer, ct)) > 0)
            {
                total += read;
                if (total > MaxRemoteFileBytes)
                {
                    throw new HttpRequestException($"스킬 파일 크기가 허용 한도({MaxRemoteFileBytes / (1024 * 1024)} MiB)를 초과했습니다: {current}");
                }
                ms.Write(buffer, 0, read);
            }
            return ms.ToArray();
        }

        throw new HttpRequestException($"리다이렉트 횟수({MaxRedirects}회)를 초과했습니다: {url}");
    }

    internal static bool IsSafeRelativeSkillPath(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.StartsWith('/') || relative.Contains('\\') || relative.Contains(':'))
            return false;

        var segments = relative.Split('/');
        if (segments.Length < 3 || !segments[0].Equals("skills", StringComparison.OrdinalIgnoreCase))
            return false;

        var invalid = Path.GetInvalidFileNameChars();
        for (int i = 1; i < segments.Length; i++)
        {
            string seg = segments[i];
            if (seg.Length == 0 || seg is "." or ".." || seg.EndsWith('.') || seg.EndsWith(' ')) return false;
            if (seg.IndexOfAny(invalid) >= 0) return false;
            int dot = seg.IndexOf('.');
            string stem = (dot >= 0 ? seg[..dot] : seg).TrimEnd('.', ' ');
            if (GameLocator.IsReservedWindowsName(stem)) return false;
        }
        return true;
    }

    /// <summary>key: "skills/&lt;스킬&gt;/..." 상대 경로(슬래시 구분)</summary>
    public static async Task<Dictionary<string, byte[]>> LoadSkillFilesAsync(string? source, Action<string> log, CancellationToken ct)
    {
        var embedded = EmbeddedSkillFiles();
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(source))
        {
            var asm = typeof(AgentInstaller).Assembly;
            foreach (var (relative, resource) in embedded)
            {
                using var stream = asm.GetManifestResourceStream(resource)!;
                using var ms = new MemoryStream();
                await stream.CopyToAsync(ms, ct);
                files[relative] = ms.ToArray();
            }
            return files;
        }

        string resolved = source.Equals("github", StringComparison.OrdinalIgnoreCase) ? GitHubSource : source;
        if (Uri.TryCreate(resolved, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            // 원격 저장소의 최신 스킬 파일을 내려받는다. (파일 목록은 이 exe에 내장된 목록을 기준으로 한다)
            string baseUrl = resolved.TrimEnd('/');
            foreach (var relative in embedded.Select(e => e.Relative))
            {
                string url = baseUrl + "/" + string.Join("/", relative.Split('/').Select(Uri.EscapeDataString));
                files[relative] = await DownloadBytesSafelyAsync(url, ct);
                log($"  다운로드: {url}");
            }
            return files;
        }

        // 로컬 폴더: 저장소의 agent 폴더(skills/가 들어 있는 폴더)나 skills 폴더 자체를 받는다.
        string dir = Path.GetFullPath(resolved);
        string skillsDir = Directory.Exists(Path.Combine(dir, "skills")) ? Path.Combine(dir, "skills") : dir;
        if (!Directory.Exists(skillsDir)) throw new IOException($"스킬 폴더가 없습니다: {skillsDir}");

        foreach (var file in Directory.EnumerateFiles(skillsDir, "*", SearchOption.AllDirectories))
        {
            string relative = "skills/" + Path.GetRelativePath(skillsDir, file).Replace('\\', '/');
            // skills 폴더 바로 아래 파일(README 등)은 스킬이 아니다. 그대로 두면 사용자 스킬 폴더 루트에 파일이 흩어진다.
            if (relative.Count(c => c == '/') < 2) continue;
            if (!IsSafeRelativeSkillPath(relative)) continue;
            if (relative.EndsWith("/" + MarkerFileName, StringComparison.OrdinalIgnoreCase) || relative.EndsWith("/references/local-install.md", StringComparison.OrdinalIgnoreCase)) continue;
            files[relative] = await File.ReadAllBytesAsync(file, ct);
        }
        if (files.Count == 0) throw new IOException($"스킬 파일이 없습니다: {skillsDir}");
        return files;
    }

    private static List<(string Relative, string Resource)> EmbeddedSkillFiles() =>
        typeof(AgentInstaller).Assembly.GetManifestResourceNames()
            .Where(n => n.Replace('\\', '/').StartsWith(ResourcePrefix + "skills/", StringComparison.OrdinalIgnoreCase))
            .Select(n => (n.Replace('\\', '/')[ResourcePrefix.Length..], n))
            .OrderBy(e => e.Item1, StringComparer.Ordinal)
            .ToList();

    private static string SkillNameOf(string relative) => relative.Split('/')[1];

    private static string ToLocalPath(string relative) => relative.Replace('/', Path.DirectorySeparatorChar);

    // ───────────────────────────── JSON 설정 병합 ─────────────────────────────

    private static bool MergeMcpEntry(string file, JsonObject entry, bool dryRun, Action<string> log)
    {
        try
        {
            var root = ReadJsonObject(file);
            var servers = root["mcpServers"] as JsonObject ?? new JsonObject();
            servers[AppPaths.McpServerName] = entry;
            root["mcpServers"] = servers;

            if (dryRun)
            {
                log($"  (미리보기) MCP 등록: {file}");
                return true;
            }

            WriteJsonAtomically(file, root);
            log($"  MCP 등록: {file}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            log($"  [실패] MCP 설정을 갱신하지 못했습니다: {file} ({ex.Message})");
            return false;
        }
    }

    private static bool RemoveMcpEntry(string file, bool dryRun, Action<string> log)
    {
        try
        {
            if (!File.Exists(file)) return true;
            var root = ReadJsonObject(file);
            if (root["mcpServers"] is JsonObject servers && servers.Remove(AppPaths.McpServerName))
            {
                if (!dryRun) WriteJsonAtomically(file, root);
                log($"  MCP 제거: {file}");
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            log($"  [실패] MCP 설정을 갱신하지 못했습니다: {file} ({ex.Message})");
            return false;
        }
    }

    private static bool HasMcpEntry(string file)
    {
        try
        {
            return File.Exists(file) && ReadJsonObject(file)["mcpServers"] is JsonObject servers && servers.ContainsKey(AppPaths.McpServerName);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static JsonObject ReadJsonObject(string file)
    {
        if (!File.Exists(file)) return new JsonObject();
        string text = File.ReadAllText(file);
        if (string.IsNullOrWhiteSpace(text)) return new JsonObject();
        return JsonNode.Parse(text, documentOptions: LenientJson) as JsonObject
               ?? throw new InvalidOperationException("JSON 최상위가 객체가 아닙니다.");
    }

    // 다른 설정은 그대로 두고, 처음 고칠 때 한 번 백업을 남기며, 임시 파일에 쓴 뒤 교체해서 중간에 깨지지 않게 한다.
    private static void WriteJsonAtomically(string file, JsonObject root)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string backup = file + ".mst-backup";
        if (File.Exists(file) && !File.Exists(backup)) File.Copy(file, backup);

        string temp = $"{file}.{Guid.NewGuid():N}.mst-tmp";
        try
        {
            File.WriteAllText(temp, root.ToJsonString(IndentedJson) + Environment.NewLine, new UTF8Encoding(false));
            File.Move(temp, file, overwrite: true);
        }
        catch
        {
            // 쓰기·교체에 실패하면 원본은 그대로이고, 반쯤 쓴 임시 파일만 남으므로 지운다.
            try { File.Delete(temp); } catch (Exception) { /* 지우지 못해도 원래 오류를 알린다 */ }
            throw;
        }
    }

    // ───────────────────────────── 외부 CLI ─────────────────────────────

    public static string? FindExecutable(string name)
    {
        string[] extensions = OperatingSystem.IsWindows() ? new[] { ".exe", ".cmd", ".bat" } : new[] { "" };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var ext in extensions)
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim('"'), name + ext);
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException)
                {
                    // PATH에 잘못된 문자가 든 항목은 건너뛴다.
                }
            }
        }
        return null;
    }

    private static async Task<(int ExitCode, string Output)> RunProcessAsync(string path, IEnumerable<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = path,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        Process? started;
        try
        {
            started = Process.Start(psi);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            // 권한 없음·손상된 실행 파일·지원하지 않는 형식이면 예외가 그대로 GUI/CLI까지 올라가 설치 전체가 멈췄다.
            return (-1, $"프로세스를 시작할 수 없습니다: {path} ({ex.Message})");
        }
        using var process = started;
        if (process == null) return (-1, $"프로세스를 시작할 수 없습니다: {path}");
        process.StandardInput.Close();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* 이미 종료됨 */ }
            await Task.Run(() => { try { process.WaitForExit(3000); } catch { } });
            // 취소된 읽기 태스크가 미관찰 예외로 남지 않게 완료만 관찰한다.
            _ = stdout.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            _ = stderr.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return (-1, ct.IsCancellationRequested ? "작업이 취소되었습니다" : "시간 초과");
        }
        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    private static string QuoteForDisplay(string arg) => arg.Contains(' ') ? $"\"{arg}\"" : arg;
}
