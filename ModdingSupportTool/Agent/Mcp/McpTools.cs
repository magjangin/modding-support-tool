using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace ModdingSupportTool.Agent.Mcp;

public sealed record McpCallContext(CancellationToken CancellationToken, Action<string>? Progress);

/// <summary>도구 입력 스키마의 속성 하나. Default·Minimum·Maximum은 JSON Schema에 그대로 실려 클라이언트(모델)가 값의 범위를 미리 알 수 있게 한다.</summary>
public sealed record McpProperty(string Name, string Type, string Description, bool Required = false, string[]? Enum = null,
    object? Default = null, int? Minimum = null, int? Maximum = null);

public sealed class McpTool
{
    public required string Name { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public required IReadOnlyList<McpProperty> Properties { get; init; }
    public bool ReadOnly { get; init; }
    /// <summary>파일을 덮어쓰거나 이전 출력 폴더를 지울 수 있으면 true (ReadOnly가 아닐 때만 의미 있음)</summary>
    public bool Destructive { get; init; }
    public required Func<McpArguments, McpCallContext, Task<ToolResult>> Handler { get; init; }

    /// <summary>
    /// 정의에 없는 인자 이름이나 고를 수 없는 값이면 알릴 문구, 없으면 null.
    /// 조용히 무시하면 reference_dir를 잘못 적었을 때 마지막 덤프(다른 게임일 수 있다)의 시그니처를 답하게 된다.
    /// </summary>
    public string? FindArgumentError(JsonObject arguments)
    {
        foreach (var (name, value) in arguments)
        {
            var property = Properties.FirstOrDefault(p => p.Name == name);
            if (property == null)
                return $"알 수 없는 인자입니다: {name} (쓸 수 있는 인자: {string.Join(", ", Properties.Select(p => p.Name))})";
            if (property.Enum == null || value == null) continue;
            string text = value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>().Trim() : value.ToJsonString();
            if (text.Length > 0 && !property.Enum.Contains(text, StringComparer.OrdinalIgnoreCase))
                return $"{name} 인자는 {string.Join(", ", property.Enum)} 가운데 하나여야 합니다.";
        }
        return null;
    }

    public JsonObject ToJson()
    {
        var properties = new JsonObject();
        foreach (var p in Properties)
        {
            var schema = new JsonObject { ["type"] = p.Type, ["description"] = p.Description };
            if (p.Enum != null) schema["enum"] = new JsonArray(p.Enum.Select(e => (JsonNode)e).ToArray());
            if (p.Default != null)
            {
                schema["default"] = p.Default switch
                {
                    bool b => JsonValue.Create(b),
                    int i => JsonValue.Create(i),
                    string text => JsonValue.Create(text),
                    _ => throw new InvalidOperationException($"지원하지 않는 기본값 형식: {p.Name}={p.Default}")
                };
            }
            if (p.Minimum != null) schema["minimum"] = p.Minimum.Value;
            if (p.Maximum != null) schema["maximum"] = p.Maximum.Value;
            properties[p.Name] = schema;
        }

        return new JsonObject
        {
            ["name"] = Name,
            ["title"] = Title,
            ["description"] = Description,
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = properties,
                ["required"] = new JsonArray(Properties.Where(p => p.Required).Select(p => (JsonNode)p.Name).ToArray())
            },
            ["annotations"] = new JsonObject
            {
                ["title"] = Title,
                ["readOnlyHint"] = ReadOnly,
                // MCP 기본값은 destructiveHint=true라, 읽기 전용이 아닌 도구도 실제로 덮어쓰는지 명시한다.
                ["destructiveHint"] = !ReadOnly && Destructive,
                // 같은 인자로 다시 불러도 결과(파일·응답)가 같다. 클라이언트가 재시도 여부를 판단할 때 쓴다.
                ["idempotentHint"] = true,
                ["openWorldHint"] = false
            }
        };
    }
}

/// <summary>tools/call의 arguments를 타입별로 꺼낸다. (클라이언트가 숫자·불리언을 문자열로 보내도 받아 준다)</summary>
public sealed class McpArguments
{
    private readonly JsonObject _args;

    public McpArguments(JsonObject args) => _args = args;

    public string? String(string name)
    {
        var node = _args[name];
        if (node == null) return null;
        return node.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : node.ToJsonString();
    }

    public string Required(string name) =>
        String(name) is { Length: > 0 } value ? value : throw new McpException(-32602, $"필수 인자 누락: {name}");

    public bool Bool(string name, bool fallback)
    {
        var node = _args[name];
        if (node == null) return fallback;
        return node.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(node.GetValue<string>(), out var b) ? b : fallback,
            _ => fallback
        };
    }

    public int Int(string name, int fallback)
    {
        var node = _args[name];
        if (node == null) return fallback;
        return node.GetValueKind() switch
        {
            JsonValueKind.Number => node.GetValue<double>() is var d && double.IsFinite(d) ? (int)Math.Clamp(d, int.MinValue, int.MaxValue) : fallback,
            JsonValueKind.String => int.TryParse(node.GetValue<string>(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : fallback,
            _ => fallback
        };
    }
}

internal static class McpTools
{
    private const string RefDirDescription = "레퍼런스(덤프) 폴더. 생략하면 마지막 덤프 폴더 또는 기본 출력 폴더를 씁니다.";

    public static IReadOnlyList<McpTool> Create(ModdingToolkit toolkit) => new List<McpTool>
    {
        new()
        {
            Name = "detect_unity_backend",
            Title = "Unity 백엔드 판별",
            Description = "게임 폴더/DLL이 Unity Mono인지 Il2Cpp인지, MelonLoader와 Il2CppAssemblies가 준비됐는지, 덤프에 쓸 입력 폴더와 엔진을 알려 줍니다. " +
                          "Unity가 아니면(Unreal 등) UE4SS 같은 다른 도구를 안내합니다. 모딩 작업의 첫 단계로 호출하세요.",
            ReadOnly = true,
            Properties = new[] { new McpProperty("path", "string", "게임 설치 폴더, *_Data, Managed, MelonLoader/Il2CppAssemblies 또는 DLL 경로", Required: true) },
            Handler = (a, _) => Task.FromResult(toolkit.Detect(a.Required("path")))
        },
        new()
        {
            Name = "dump_game_reference",
            Title = "게임 레퍼런스 덤프",
            Destructive = true, // 같은 출력 폴더의 이전 모듈 덤프를 지우고 다시 쓴다
            Description = "게임 어셈블리(Assembly-CSharp 등)를 C# 레퍼런스로 덤프합니다. Il2Cpp는 MelonLoader가 만든 Il2CppAssemblies에서 시그니처 스켈레톤을, " +
                          "Mono는 ilspycmd로 전체 소스 + 본문을 뺀 AI 아웃라인을 만듭니다. 출력 폴더와 색인 요약을 돌려주며 이후 도구의 기본 레퍼런스가 됩니다.",
            Properties = new[]
            {
                new McpProperty("game_path", "string", "게임 설치 폴더 또는 어셈블리 폴더/DLL", Required: true),
                new McpProperty("output_dir", "string", "출력 폴더. 생략하면 Decompiled/<게임이름>"),
                new McpProperty("targets", "string", "쉼표로 구분한 대상 DLL (기본: Assembly-CSharp.dll, Assembly-CSharp-firstpass.dll)"),
                new McpProperty("engine", "string", "auto(백엔드에 맞춤) | signature(내장 시그니처 덤퍼) | ilspy(ilspycmd 전체 디컴파일)", Enum: new[] { "auto", "signature", "ilspy" }, Default: "auto"),
                new McpProperty("include_interop_members", "boolean", "Il2CppInterop 내부 포인터 멤버(NativeFieldInfoPtr_ 등)도 포함 (기본 false, 모드 작성엔 불필요)", Default: false),
                new McpProperty("outline", "boolean", "Mono(ilspy) 덤프 시 AI 아웃라인도 생성 (기본 true)", Default: true)
            },
            Handler = (a, ctx) => toolkit.DumpAsync(new DumpArguments
            {
                GamePath = a.Required("game_path"),
                OutputDirectory = a.String("output_dir"),
                Targets = a.String("targets"),
                Engine = a.String("engine"),
                IncludeInteropMembers = a.Bool("include_interop_members", false),
                Outline = a.Bool("outline", true)
            }, ctx.Progress, ctx.CancellationToken)
        },
        new()
        {
            Name = "describe_reference",
            Title = "레퍼런스 개요",
            Description = "레퍼런스 폴더의 게임·백엔드·모듈 정보와 타입이 많은 네임스페이스 목록을 보여 줍니다. 어디서부터 찾을지 감을 잡을 때 쓰세요.",
            ReadOnly = true,
            Properties = new[] { new McpProperty("reference_dir", "string", RefDirDescription) },
            Handler = (a, _) => Task.FromResult(toolkit.DescribeReference(a.String("reference_dir")))
        },
        new()
        {
            Name = "search_reference",
            Title = "레퍼런스 검색",
            Description = "덤프된 레퍼런스에서 타입·메서드·프로퍼티·필드를 이름으로 찾아 한 줄 시그니처와 파일:줄을 돌려줍니다. " +
                          "기본적으로 컴파일러 생성 람다·클로저·상태 머신을 제외한 깔끔한 1차 탐색 결과를 반환합니다(제외 건수가 있으면 하단에 안내). " +
                          "'Type.Member' 형태, 공백으로 구분한 여러 단어(모두 포함), '*'/'?' 와일드카드를 지원합니다.",
            ReadOnly = true,
            Properties = new[]
            {
                new McpProperty("query", "string", "찾을 이름 (예: PlayerController, TakeDamage, AccountCanvas.OnBtnLoginClick, *Score*)", Required: true),
                new McpProperty("kind", "string", "결과 종류 필터 (member = 메서드·프로퍼티·필드 전부)", Enum: new[] { "all", "type", "member", "method", "property", "field" }, Default: "all"),
                new McpProperty("namespace", "string", "이 네임스페이스로 시작하는 타입만"),
                new McpProperty("limit", "integer", "최대 결과 수 (기본 30, 최대 200)", Default: 30, Minimum: 1, Maximum: 200),
                new McpProperty("include_generated", "boolean", "컴파일러 생성 람다·클로저·상태 머신도 결과에 포함 (기본 false, 1차 깔끔한 탐색 우선)", Default: false),
                new McpProperty("reference_dir", "string", RefDirDescription)
            },
            Handler = (a, _) => Task.FromResult(toolkit.Search(a.Required("query"), a.String("reference_dir"), a.String("kind"), a.String("namespace"), a.Int("limit", 30), a.Bool("include_generated", false)))
        },
        new()
        {
            Name = "read_reference_type",
            Title = "타입/멤버 선언 읽기",
            Description = "타입 하나의 선언(필드·프로퍼티·메서드 시그니처)을 돌려줍니다. 기본은 본문을 뺀 아웃라인이고, member를 주면 그 멤버만 " +
                          "(Mono는 메서드 본문까지) 돌려줍니다. 큰 클래스의 로직을 볼 때는 member로 범위를 좁히세요.",
            ReadOnly = true,
            Properties = new[]
            {
                new McpProperty("type", "string", "타입 이름 (단순 이름, Outer.Inner, 또는 네임스페이스 포함 전체 이름)", Required: true),
                new McpProperty("member", "string", "메서드/프로퍼티/필드 이름 (생성자는 .ctor)"),
                new McpProperty("include_bodies", "boolean", "타입 전체를 메서드 본문까지 읽기 (Mono 전체 소스가 있을 때만, 기본 false)", Default: false),
                new McpProperty("max_chars", "integer", "최대 글자 수 (기본 40000)", Default: 40000, Minimum: 1),
                new McpProperty("reference_dir", "string", RefDirDescription)
            },
            Handler = (a, _) => Task.FromResult(toolkit.ReadType(a.Required("type"), a.String("reference_dir"), a.String("member"), a.Bool("include_bodies", false), a.Int("max_chars", 40000)))
        },
        new()
        {
            Name = "generate_harmony_patch",
            Title = "Harmony 패치 생성",
            Description = "레퍼런스의 실제 시그니처(파라미터 이름·타입·ref/out·static·오버로드)로 MelonLoader 모드용 HarmonyX Prefix/Postfix 패치 클래스를 만듭니다. " +
                          "먼저 일반 메서드·프로퍼티·생성자 패치를 시도하고, 람다·클로저·코루틴(MoveNext)·로컬 함수로 전환한 경우에는 해당 이름을 그대로 넘기면 " +
                          "Mono(TargetMethod + 업데이트 내성 동적 폴백), Il2Cpp(Interop 개명 이름·ICF 가드·MoveNext __state), Il2Cpp 미노출 시 NativeHook 템플릿까지 자동 생성합니다.",
            ReadOnly = true,
            Properties = new[]
            {
                new McpProperty("type", "string", "대상 타입 이름 (람다/클로저는 소유 타입 또는 중첩 클로저 타입 이름)", Required: true),
                new McpProperty("method", "string", "대상 메서드/프로퍼티/람다 이름 (생성자는 .ctor, 코루틴은 MoveNext)", Required: true),
                new McpProperty("patch", "string", "만들 패치 종류", Enum: new[] { "both", "prefix", "postfix" }, Default: "both"),
                new McpProperty("dummy_path", "string", "람다/클로저 패치 생성 시 게임 폴더(Mono Managed / Il2Cpp cpp2il_out) 또는 DummyDll 폴더. 생략하면 레퍼런스의 게임 루트"),
                new McpProperty("reference_dir", "string", RefDirDescription)
            },
            Handler = (a, _) => Task.FromResult(toolkit.HarmonyPatch(a.Required("type"), a.Required("method"), a.String("reference_dir"), a.String("patch"), a.String("dummy_path")))
        },
        new()
        {
            Name = "inspect_closures",
            Title = "람다·클로저·코루틴 분석 (Mono/Il2Cpp)",
            Description = "1단계(깔끔한 기본 레퍼런스) 일반 메서드 패치로 원하는 지점이 안 잡힐 때, 사용자에게 람다·클로저·코루틴 후킹으로 전환하겠다고 안내한 뒤 쓰세요. " +
                          "Il2Cpp(DummyDll/cpp2il_out + IsilDump 요약)와 Mono(*_Data/Managed + IL 호출/문자열/필드 요약) 모두 지원합니다. " +
                          "메서드에 딸린 람다(<X>b__N)·클로저(DisplayClass)·코루틴/async 상태 머신(MoveNext)·로컬 함수를 찾아 동작 요약, 캡처 필드, " +
                          "Il2Cpp RVA·ICF 공유 주소·Interop 실제 개명 이름(Method_Internal_..._0), Mono Harmony TargetMethod 경로를 돌려줍니다.",
            ReadOnly = true,
            Properties = new[]
            {
                new McpProperty("type", "string", "소유 타입 이름 (원래 이름, Il2Cpp.Foo 같은 Interop 이름, 또는 'Type.Method')", Required: true),
                new McpProperty("method", "string", "원래 메서드 이름. 주면 그 메서드에서 생긴 것만 (생략하면 타입 전체)"),
                new McpProperty("dummy_path", "string", "게임 폴더(Il2Cpp cpp2il_out 또는 Mono Managed 자동 탐색) 또는 DummyDll/Managed 폴더. 생략하면 레퍼런스의 게임 루트"),
                new McpProperty("assembly", "string", "타입이 있는 어셈블리 (기본: Assembly-CSharp 우선, 없으면 전체)"),
                new McpProperty("max_chars", "integer", "최대 글자 수 (기본 40000)", Default: 40000, Minimum: 1),
                new McpProperty("reference_dir", "string", RefDirDescription + " Interop 이름 확인에 씁니다.")
            },
            Handler = (a, ctx) => Task.FromResult(toolkit.Closures(a.Required("type"), a.String("method"), a.String("dummy_path"), a.String("reference_dir"),
                a.String("assembly"), a.Int("max_chars", 40000), ctx.CancellationToken))
        },
        new()
        {
            Name = "generate_melon_mod_project",
            Title = "MelonLoader 모드 프로젝트 생성",
            Destructive = true, // overwrite=true면 기존 .csproj/Core.cs를 덮어쓴다
            Description = "게임 폴더를 보고 실제 MelonLoader/게임 어셈블리 경로를 참조하는 모드 프로젝트(.csproj + Core.cs, MelonInfo/MelonGame 포함)를 만듭니다. " +
                          "output_dir를 주면 파일로 쓰고, 생략하면 내용을 돌려줍니다. Il2Cpp는 net6.0, Mono는 MelonLoader 폴더에 맞춰 net472/net35.",
            Properties = new[]
            {
                new McpProperty("game_path", "string", "게임 설치 폴더 (하위 폴더를 넣어도 루트를 찾음)", Required: true),
                new McpProperty("mod_name", "string", "모드 이름 (어셈블리/네임스페이스 이름으로도 사용)", Required: true),
                new McpProperty("author", "string", "MelonInfo 작성자"),
                new McpProperty("output_dir", "string", "파일을 쓸 폴더 (생략하면 내용만 반환)"),
                new McpProperty("overwrite", "boolean", "이미 있는 파일 덮어쓰기 (기본 false). false면 파일이 하나라도 있으면 아무것도 쓰지 않고 실패합니다.", Default: false)
            },
            Handler = (a, _) => Task.FromResult(toolkit.ModTemplate(a.Required("game_path"), a.Required("mod_name"), a.String("author"), a.String("output_dir"), a.Bool("overwrite", false)))
        },
        new()
        {
            Name = "dump_game_isil",
            Title = "Cpp2IL ISIL 본문 덤프",
            Destructive = true, // 출력 폴더의 기존 ISIL 파일을 Cpp2IL이 덮어쓴다
            Description = "게임의 Cpp2IL(MelonLoader Il2Cpp 종속성)을 실행하여 게임 전체 어셈블리의 메서드 본문(ISIL 및 디스어셈블리)을 텍스트 파일들로 덤프합니다. " +
                          "메서드 내부 로직(분기, 계산, 필드 대입)을 파악할 때 사용하세요. (약 30초 소요, IsilDump 폴더 생성)",
            Properties = new[]
            {
                new McpProperty("game_path", "string", "게임 설치 폴더 또는 MelonLoader 폴더", Required: true),
                new McpProperty("output_dir", "string", "덤프 출력 폴더 (생략 시 <게임>/IsilDump)")
            },
            Handler = (a, ctx) => toolkit.DumpIsilAsync(a.Required("game_path"), a.String("output_dir"), ctx.Progress, ctx.CancellationToken)
        },
        new()
        {
            Name = "inspect_isil_method",
            Title = "메서드 ISIL 본문 및 필드 오프셋 조회",
            Description = "Cpp2IL ISIL 덤프에서 특정 타입 또는 메서드의 본문(ISIL 코드 및 디스어셈블리)을 읽습니다. " +
                          "cpp2il_out 더미 DLL이 감지되면 클래스의 실제 필드 오프셋(예: @0x28 invokeType) 테이블을 함께 보여주어 " +
                          "ISIL 내 레지스터/오프셋 참조([rbx+0x28])를 바로 해독할 수 있습니다. 메서드명을 생략하면 클래스 내 메서드 목록을 요약합니다.",
            ReadOnly = true,
            Properties = new[]
            {
                new McpProperty("type", "string", "타입 이름 (예: SpecialSongManager, DBConfigHideMusic)", Required: true),
                new McpProperty("method", "string", "메서드 이름 (생략 시 타입 내 정의된 메서드 목록 요약)"),
                new McpProperty("isil_path", "string", "ISIL 덤프 폴더 또는 게임 경로 (생략 시 마지막 ISIL 덤프 → 레퍼런스의 게임 루트 순으로 탐색)"),
                new McpProperty("dummy_path", "string", "더미 DLL(cpp2il_out) 폴더 또는 게임 경로 (필드 오프셋 조회용)"),
                new McpProperty("max_chars", "integer", "최대 글자 수 (기본 40000)", Default: 40000, Minimum: 1)
            },
            Handler = (a, _) => Task.FromResult(toolkit.InspectIsil(a.Required("type"), a.String("method"), a.String("isil_path"), a.String("dummy_path"), a.Int("max_chars", 40000)))
        },
        new()
        {
            Name = "search_isil",
            Title = "ISIL 덤프 전역 검색",
            Description = "덤프된 ISIL 파일 전체에서 문자열, 호출(Call), 필드, 상수 등을 대소문자 구분 없이 검색합니다(정규식 아님). " +
                          "특정 함수가 어디서 호출되는지, 특정 문자열이나 매직 넘버가 어디서 쓰이는지 찾습니다. " +
                          "결과는 게임 코드(Assembly-CSharp) 먼저, 파일·줄 순서로 항상 같게 나오며 type_filter가 없으면 UnityEngine*·mscorlib은 건너뜁니다.",
            ReadOnly = true,
            Properties = new[]
            {
                new McpProperty("query", "string", "검색할 문자열/패턴 (예: InvokeHideBms, m_RecordChangedValue, 0x182EF7BD4)", Required: true),
                new McpProperty("type_filter", "string", "검색할 타입/클래스 필터 (예: SpecialSongManager)"),
                new McpProperty("isil_path", "string", "ISIL 덤프 폴더 또는 게임 경로 (생략 시 마지막 ISIL 덤프 → 레퍼런스의 게임 루트 순으로 탐색)"),
                new McpProperty("limit", "integer", "최대 검색 결과 수 (기본 30, 최대 500)", Default: 30, Minimum: 1, Maximum: 500)
            },
            Handler = (a, ctx) => Task.FromResult(toolkit.SearchIsil(a.Required("query"), a.String("isil_path"), a.String("type_filter"), a.Int("limit", 30), ctx.CancellationToken))
        }
    };
}
