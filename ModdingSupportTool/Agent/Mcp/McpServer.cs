using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ModdingSupportTool.Core;

namespace ModdingSupportTool.Agent.Mcp;

/// <summary>
/// stdio 전송(줄 단위 JSON-RPC 2.0)으로 동작하는 최소 MCP 서버.
/// Claude Code, Antigravity, Gemini CLI 등 MCP 클라이언트가 이 exe를 "ModdingSupportTool.exe mcp"로 띄워 도구를 호출한다.
/// </summary>
public sealed class McpServer : IDisposable
{
    private static readonly string[] SupportedProtocolVersions = { "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05" };

    private static readonly JsonSerializerOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private const string Instructions =
        "Unity(Mono/Il2Cpp) 게임용 MelonLoader 모드 DLL을 만들 때 쓰는 C# 레퍼런스 도구입니다.\n" +
        "순서: detect_unity_backend → dump_game_reference → search_reference / read_reference_type → generate_harmony_patch → generate_melon_mod_project.\n" +
        "덤프 폴더 전체를 직접 읽지 말고 search_reference로 필요한 선언만 찾으세요(토큰 절약).\n" +
        "Il2Cpp에서 훅이 안 잡히면 inspect_closures(람다·코루틴 RVA·ICF·Interop 이름), 메서드 로직(분기·필드 대입)은 dump_game_isil → search_isil / inspect_isil_method.\n" +
        "범위 밖: Unreal Engine은 UE4SS, 네이티브 완전 디컴파일(C 의사코드)은 Ghidra/IDA 같은 다른 도구를 쓰세요.";

    private readonly Stream _input;
    private readonly Stream _output;
    private readonly TextWriter _log;
    private readonly ModdingToolkit _toolkit;
    private readonly IReadOnlyList<McpTool> _tools;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _inflight = new();
    private volatile bool _disposed;

    public McpServer(Stream input, Stream output, TextWriter log, ModdingToolkit toolkit)
    {
        _input = input;
        _output = output;
        // 요청을 스레드 풀에서 병렬로 처리하므로, 여러 처리기가 동시에 로그를 써도 줄이 섞이거나 StreamWriter 내부 버퍼가 깨지지 않게 동기화한다.
        _log = TextWriter.Synchronized(log);
        _toolkit = toolkit;
        _tools = McpTools.Create(toolkit);
    }

    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        SafeLog($"[mcp] {AppPaths.McpServerName} {AppPaths.Version} 시작 (stdio)");
        using var reader = new StreamReader(_input, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var pending = new List<Task>();

        try
        {
            while (!ct.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(ct);
                if (line == null) break; // 클라이언트가 stdin을 닫으면 종료
                if (string.IsNullOrWhiteSpace(line)) continue;

                // 긴 작업 중에도 ping/cancel을 받을 수 있게 스레드 풀에서 처리한다.
                // (대부분의 도구 처리기는 동기 코드라, 그냥 호출하면 끝날 때까지 이 읽기 루프가 멈춰 취소 알림도 못 받았다)
                pending.RemoveAll(t => t.IsCompleted);
                pending.Add(Task.Run(() => HandleLineSafeAsync(line, ct), CancellationToken.None));
            }
        }
        catch (OperationCanceledException)
        {
            // 정상 종료 요청
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // 파이프가 닫혔거나 종료됨
        }

        if (pending.Count > 0)
        {
            await Task.WhenAll(pending);
        }
        SafeLog("[mcp] 종료");
        return 0;
    }

    private void SafeLog(string message)
    {
        try { _log.WriteLine(message); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }

    private async Task HandleLineSafeAsync(string line, CancellationToken ct)
    {
        try
        {
            await HandleLineAsync(line, ct);
        }
        catch (Exception ex)
        {
            SafeLog($"[mcp:ERR] 요청 처리 중 예외: {ex.Message}");
        }
    }

    private async Task HandleLineAsync(string line, CancellationToken ct)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(line);
        }
        catch (JsonException ex)
        {
            await SendAsync(ErrorResponse(null, -32700, $"Parse error: {ex.Message}"));
            return;
        }

        if (node is JsonArray batch)
        {
            // JSON-RPC 2.0: 빈 배치와 객체가 아닌 항목은 각각 Invalid Request로 답한다. (예전에는 조용히 버려 클라이언트가 응답을 기다렸다)
            if (batch.Count == 0)
            {
                await SendAsync(ErrorResponse(null, -32600, "Invalid Request: 빈 배치"));
                return;
            }

            foreach (var item in batch)
            {
                if (item is JsonObject obj) await HandleMessageAsync(obj, ct);
                else await SendAsync(ErrorResponse(null, -32600, "Invalid Request: 배치 항목은 객체여야 합니다"));
            }
        }
        else if (node is JsonObject message)
        {
            await HandleMessageAsync(message, ct);
        }
        else
        {
            await SendAsync(ErrorResponse(null, -32600, "Invalid Request"));
        }
    }

    private async Task HandleMessageAsync(JsonObject message, CancellationToken ct)
    {
        JsonNode? id = message["id"]?.DeepClone();
        bool isNotification = !message.ContainsKey("id");
        if (message["method"] is not JsonValue methodValue || !methodValue.TryGetValue<string>(out var method))
        {
            // method가 없으면 클라이언트 응답(이 서버는 요청을 보내지 않음), 문자열이 아니면 잘못된 요청
            if (message.ContainsKey("method") && !isNotification) await SendAsync(ErrorResponse(id, -32600, "Invalid Request"));
            return;
        }

        var parameters = message["params"] as JsonObject ?? new JsonObject();

        try
        {
            JsonNode? result;
            switch (method)
            {
                case "initialize":
                    result = Initialize(parameters);
                    break;
                case "ping":
                    result = new JsonObject();
                    break;
                case "tools/list":
                    result = new JsonObject { ["tools"] = new JsonArray(_tools.Select(t => (JsonNode)t.ToJson()).ToArray()) };
                    break;
                case "tools/call":
                    result = await CallToolAsync(parameters, id, ct);
                    break;
                case "resources/list":
                    result = new JsonObject { ["resources"] = new JsonArray() };
                    break;
                case "resources/templates/list":
                    result = new JsonObject { ["resourceTemplates"] = new JsonArray() };
                    break;
                case "prompts/list":
                    result = new JsonObject { ["prompts"] = new JsonArray() };
                    break;
                case "notifications/cancelled":
                    string? requestId = parameters["requestId"]?.ToJsonString();
                    if (requestId != null && _inflight.TryGetValue(requestId, out var cts))
                    {
                        // 요청이 막 끝나 CTS가 정리된 직후라면 취소할 대상이 없다.
                        try { cts.Cancel(); } catch (ObjectDisposedException) { }
                    }
                    return;
                default:
                    if (method.StartsWith("notifications/", StringComparison.Ordinal) || isNotification) return;
                    await SendAsync(ErrorResponse(id, -32601, $"Method not found: {method}"));
                    return;
            }

            if (!isNotification) await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result });
        }
        catch (McpException ex)
        {
            if (!isNotification) await SendAsync(ErrorResponse(id, ex.Code, ex.Message));
        }
        catch (Exception ex)
        {
            SafeLog($"[mcp] {method} 처리 중 오류: {ex}");
            if (!isNotification) await SendAsync(ErrorResponse(id, -32603, ex.Message));
        }
    }

    private static JsonObject Initialize(JsonObject parameters)
    {
        // 문자열이 아닌 protocolVersion은 "모르는 버전"으로 보고 최신 버전으로 협상한다. (예전에는 InvalidOperationException → -32603)
        string? requested = TryGetString(parameters["protocolVersion"]);
        string version = requested != null && SupportedProtocolVersions.Contains(requested) ? requested : SupportedProtocolVersions[0];

        return new JsonObject
        {
            ["protocolVersion"] = version,
            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = AppPaths.McpServerName,
                ["title"] = "Modding Support Tool (MelonLoader 레퍼런스)",
                ["version"] = AppPaths.Version
            },
            ["instructions"] = Instructions
        };
    }

    private async Task<JsonObject> CallToolAsync(JsonObject parameters, JsonNode? id, CancellationToken ct)
    {
        if (parameters["name"] is null) throw new McpException(-32602, "Invalid params: tools/call에 name이 없습니다.");
        string name = TryGetString(parameters["name"]) ?? throw new McpException(-32602, "Invalid params: tools/call의 name은 문자열이어야 합니다.");
        var tool = _tools.FirstOrDefault(t => t.Name == name)
                   ?? throw new McpException(-32602, $"Unknown tool: {name} (사용 가능: {string.Join(", ", _tools.Select(t => t.Name))})");
        JsonObject arguments;
        if (parameters["arguments"] is null)
        {
            arguments = new JsonObject();
        }
        else if (parameters["arguments"] is JsonObject argObj)
        {
            arguments = argObj;
        }
        else
        {
            throw new McpException(-32602, "Invalid params: tools/call의 arguments는 객체여야 합니다.");
        }
        JsonNode? progressToken = parameters["_meta"]?["progressToken"]?.DeepClone();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        string? key = id?.ToJsonString();
        // 같은 id로 요청이 겹치면 나중 요청이 취소 대상이 된다. 먼저 끝난 요청이 나중 요청의 항목을 지우지 않도록 자기 CTS일 때만 지운다.
        if (key != null) _inflight[key] = cts;

        var watch = Stopwatch.StartNew();
        try
        {
            var progress = progressToken != null ? new ProgressReporter(this, progressToken) : null;
            var context = new McpCallContext(cts.Token, progress != null ? progress.Report : null);
            ToolResult result;
            try
            {
                result = tool.FindArgumentError(arguments) is { } error
                    ? ToolResult.Fail($"{tool.Name}: {error}")
                    : await tool.Handler(new McpArguments(arguments), context);
            }
            catch (OperationCanceledException)
            {
                result = ToolResult.Fail("작업이 취소되었습니다.");
            }
            catch (McpException ex) when (ex.Code == -32602)
            {
                // 필수 인자 누락 같은 입력 검증 오류는 프로토콜 오류가 아니라 도구 실행 오류(isError)로 돌려준다.
                // (MCP 2025-11-25: 모델이 메시지를 보고 인자를 고쳐 다시 호출할 수 있게)
                result = ToolResult.Fail($"{tool.Name}: {ex.Message}");
            }
            catch (Exception ex)
            {
                result = ToolResult.Fail($"{tool.Name} 실행 중 오류: {ex.Message}");
            }
            finally
            {
                // 응답을 보낸 뒤에는 그 요청의 progress 알림을 더 보내지 않는다. (MCP: 완료 후 progress 금지)
                progress?.Complete();
            }

            SafeLog($"[mcp] {tool.Name} {(result.IsError ? "실패" : "완료")} ({watch.ElapsedMilliseconds}ms)");
            return new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result.Text }),
                ["isError"] = result.IsError
            };
        }
        finally
        {
            if (key != null) _inflight.TryRemove(new KeyValuePair<string, CancellationTokenSource>(key, cts));
        }
    }

    // 긴 덤프 동안 클라이언트에 진행 상황을 보낸다. (초당 몇 번으로 제한, 도구가 끝난 뒤에는 보내지 않음)
    private sealed class ProgressReporter
    {
        private readonly McpServer _server;
        private readonly JsonNode _token;
        private int _count;
        private long _lastSent = long.MinValue / 2;
        private volatile bool _completed;

        public ProgressReporter(McpServer server, JsonNode token)
        {
            _server = server;
            _token = token;
        }

        public void Complete() => _completed = true;

        public void Report(string line)
        {
            if (_completed) return;
            int n = Interlocked.Increment(ref _count);
            long now = Environment.TickCount64;
            long last = Interlocked.Read(ref _lastSent);
            if (now - last < 300) return;
            // 여러 스레드(stdout/stderr 콜백)가 동시에 들어와도 한 번만 보낸다.
            if (Interlocked.CompareExchange(ref _lastSent, now, last) != last) return;

            _ = _server.TrySendAsync(new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["method"] = "notifications/progress",
                ["params"] = new JsonObject
                {
                    ["progressToken"] = _token.DeepClone(),
                    ["progress"] = n,
                    ["message"] = TextCut.Head(line, 200)
                }
            });
        }
    }

    private static string? TryGetString(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static JsonObject ErrorResponse(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message }
    };

    // 알림처럼 결과를 기다리지 않는 전송용. 종료 중(Dispose 이후)이나 파이프가 닫힌 뒤의 예외를 삼켜 관찰되지 않은 작업 예외를 막는다.
    private async Task TrySendAsync(JsonObject message)
    {
        try
        {
            await SendAsync(message);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or IOException)
        {
            // 클라이언트가 이미 떠났다.
        }
    }

    private async Task SendAsync(JsonObject message)
    {
        if (_disposed) return;
        byte[] bytes = Encoding.UTF8.GetBytes(message.ToJsonString(JsonOptions) + "\n");
        bool locked = false;
        try
        {
            await _writeLock.WaitAsync();
            locked = true;
            if (_disposed) return;
            await _output.WriteAsync(bytes);
            await _output.FlushAsync();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or IOException)
        {
            // 클라이언트 stdout 파이프가 닫혔거나(EPIPE) 서버가 종료 중이다.
        }
        finally
        {
            if (locked && !_disposed)
            {
                try { _writeLock.Release(); }
                catch (ObjectDisposedException) { }
            }
        }
    }

    /// <summary>"ModdingSupportTool.exe mcp [--ref 폴더]" 진입점. stdout은 프로토콜 전용이라 다른 출력은 stderr로 돌린다.</summary>
    public static async Task<int> RunStdioAsync(string? referenceDirectory)
    {
        using var stdin = Console.OpenStandardInput();
        using var stdout = Console.OpenStandardOutput();
        using var stderr = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true };
        Console.SetOut(stderr);
        Console.SetError(stderr);

        var toolkit = new ModdingToolkit { DefaultReferenceDirectory = referenceDirectory };
        using var server = new McpServer(stdin, stdout, stderr, toolkit);
        return await server.RunAsync();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _writeLock.Dispose();
    }
}

public sealed class McpException : Exception
{
    public McpException(int code, string message) : base(message) => Code = code;
    public int Code { get; }
}
