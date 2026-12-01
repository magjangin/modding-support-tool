# AGENTS.md — Modding Support Tool 인수인계

MelonLoader 모드(DLL) 작성용 C# 레퍼런스 생성기(Unity Mono/Il2Cpp). GUI(Avalonia) + CLI + MCP 서버가 같은 구현(`Agent/ModdingToolkit.cs`)을 쓴다.
구조·사용법 상세는 [docs/](docs/) (`architecture.md`, `file-structure.md`, `core-logic.md`, `usage.md`).

## ① 검증에 쓴 게임·버전 (도구가 고정하지는 않음)
도구는 특정 게임 버전에 묶이지 않는다. `closures`(2026-11-09) 검증 환경:

| 대상 | 버전 | 입력 |
| :--- | :--- | :--- |
| Muse Dash (PC) | 6.7.0 (Steam 밖 독립 사본 `H:\muse dash hwa`) | MelonLoader v0.7.3, Cpp2IL ISIL 덤프 (`H:\muse dash hwa\IsilDump`) 및 `cpp2il_out` |
| Sixtar Gate STARTRAIL (Steam 1802720) | Build ID 26455233, 고정 안 함(.acf 패치 차단 없음) | MelonLoader v0.7.3 Open-Beta, Cpp2IL 2022.1.0-pre-release.21 `cpp2il_out` |
| DankaguPL | Il2CppDumper 출력 (32비트) | `Il2CppDumperOut/DankaguPL/DummyDll` (git 제외) |
| 2D Neon Cube | Mono | `Managed` 폴더 → DummyDll 아님 오류 경로 확인용 |

게임이 업데이트되면 RVA가 바뀐다. MelonLoader가 다음 실행 때 `cpp2il_out`을 다시 만들므로 `closures`는 다시 조회하면 된다.

## ② 런타임 백엔드와 입력 경로
- **Mono**: `*_Data/Managed` → ilspycmd 전체 디컴파일 + Roslyn 아웃라인.
- **Il2Cpp**: `MelonLoader/Il2CppAssemblies`(Il2CppInterop) → 내장 SignatureDumper 시그니처 스켈레톤(본문 없음).
- **Il2Cpp 주소 조회(`closures`)**: `MelonLoader/Dependencies/Il2CppAssemblyGenerator/Cpp2IL/cpp2il_out`(MelonLoader가 자동 생성) 또는 Il2CppDumper `DummyDll`.
- **Il2Cpp 메서드 본문/로직 분석(`dump-isil`, `isil`, `search-isil`)**: `MelonLoader/Dependencies/Il2CppAssemblyGenerator/Cpp2IL/Cpp2IL.exe`로 전체 ISIL 텍스트 추출 (`IsilDump/`) + `cpp2il_out` 필드 오프셋 테이블 연계.
- 출력 기본 위치: `Decompiled/<게임이름>/` (+ `reference.json` 매니페스트).

## ③ 설계 의도 (코드에 안 드러나는 것)
- **기본 덤프는 Il2CppInterop 이름 그대로 둔다.** 모드 코드·`generate_harmony_patch`가 `Il2Cpp…` 이름을 쓰기 때문. DummyDll(원래 이름)로 기본 덤프를 바꾸지 않는다.
- **주소 정보는 필요할 때만 조회한다(`closures` / `inspect_closures`).** 전체 덤프에 RVA를 붙이면 공용 코드 ICF 경고가 수천 줄 생긴다(STARTRAIL 빈 생성자 `0x449260` ×1398).
- **ISIL 본문 분석은 기본 덤프에 병합하지 않고 독립 서브도구(`dump-isil`, `isil`, `search-isil`)로 분리한다.** C# 모드 코드 생성과 섞으면 노이즈가 심해지지만, `muse dash test` 사례처럼 게임 로직(조건문, 분기, 필드 대입)을 빠르게 판독할 때는 Cpp2IL ISIL 덤프를 검색하는 것이 가장 빠르다. 메서드 본문과 함께 `cpp2il_out` 필드 오프셋(`@0x28 invokeType` 등)을 한 화면에 띄워 ISIL 내 `[rbx+0x28]` 참조를 즉시 해독할 수 있게 했다.
- ICF 경고가 필요한 이유: Il2CppInterop의 Harmony 패치는 네이티브 함수 주소에 디투어를 걸어서, 같은 기계어를 공유하는 메서드가 모두 패치된다. 공유 20곳 이상은 "공용 코드"로 묶고 상대를 나열하지 않는다.
- ICF 색인은 `System.Reflection.Metadata`로 전 어셈블리를 병렬로 읽는다(ICF는 GameAssembly.dll 전체 범위라 mscorlib·UnityEngine과도 겹침). 타입 상세는 MetadataLoadContext로 읽는다.
- DummyDll은 MetadataLoadContext + 단순 이름 리졸버로 연다. 더미 mscorlib 공개 키 토큰이 비어 있어 `PathAssemblyResolver`가 거부하고, 런타임 로드는 명시적 인터페이스 구현 정보가 빠져 상태 머신 타입이 로드 거부된다.
- Interop 이름은 **토큰으로 확정**한다: Il2CppInterop은 각 타입의 정적 생성자에서 `NativeMethodInfoPtr_X = IL2CPP.GetIl2CppMethodByToken(classPtr, 원래토큰)`을 만든다. 더미 메서드의 `[Token]` 값으로 같은 게임의 `MelonLoader/Il2CppAssemblies`를 찾으면 정확한 이름이 나온다(`InteropTokenMap`). 규칙 추정으로는 로컬 함수 이름을 맞출 수 없다(아래 ⑤).
- 이름 확인 우선순위: ① Il2CppAssemblies 토큰 매핑 ② 같은 게임(`reference.json`의 GameRoot 일치) 레퍼런스 덤프 ③ 규칙 추정. 다른 게임 덤프로 확인하면 틀린 "없음"이 나오므로 쓰지 않는다.
- asmdef로 나뉜 게임(PLATiNA LAB, Transiruby)은 `Assembly-CSharp.dll`이 없고, Interop 파일 이름에 `Il2Cpp` 접두사가 붙는다(`Alchemy.dll` → `Il2CppAlchemy.dll`).
- 범위 밖: Unreal(UE4SS), 네이티브 완전 디컴파일. Cpp2IL ISIL 이상으로 완벽한 C 의사코드가 필요한 경우는 REA Ghidra/IDA 몫.

## ④ 핵심 진입점과 파이프라인
- 덤프: `Services/DumpService.RunDumpAsync` → Mono `ilspycmd` / Il2Cpp `Core/BuiltinSignatureDumper` → `Core/Reference/ReferenceIndex`(Roslyn 색인).
- 조회: `ModdingToolkit.Search / ReadType / HarmonyPatch / Closures / InspectIsil / SearchIsil` ← CLI `Cli/CliRunner.cs`, MCP `Agent/Mcp/McpTools.cs`.
- `closures`: `ModdingToolkit.Closures` → `ClosureInspector.FindDummyDirectory` → `ClosureInspector.Use`(폴더별 캐시) → `Inspect`(타입 찾기 → ICF 색인 → `ReportWriter`).
  - 람다 부모 메서드는 이름 규칙으로 찾는다: `<X>b__N_M`, `<X>d__N`, `<X>g__Name|N_M`, 중첩 `<<X>g__…>b__…` → `X`.
  - Interop 이름: `InteropTokenMap`(Il2CppAssemblies .cctor IL에서 토큰 → `NativeMethodInfoPtr_` 필드 → 그 필드를 읽는 메서드). 없을 때만 규칙 추정(식별자 밖 문자 `< >` → `_`, 네임스페이스 앞에 `Il2Cpp`).
- `isil`: `ModdingToolkit.DumpIsilAsync / InspectIsil / SearchIsil` → `Core/Isil/IsilLocator` → `IsilDumper` (Cpp2IL 프로세스 호출, 종료 코드로 성공 판정) / `IsilInspector` (`IsilFileIndex` 파일 색인 + `ClosureInspector.GetFieldOffsets` 필드 오프셋 결합, 결과는 `IsilReport(Text, IsError)`).
  - 검색: `IsilFileIndex.Files`(Assembly-CSharp → firstpass → 루트 → 기타 → UnityEngine*·mscorlib) → `Partitioner`+PLINQ `AsOrdered().Take(limit+1)` → `IsilTextMatcher`(ASCII 검색어는 UTF-8 바이트에서 바로 비교, 맞는 파일만 디코딩).
  - ISIL 폴더 생략 시: 마지막 `dump-isil` 결과 → `reference.json`의 GameRoot → 레퍼런스 폴더 → 작업 폴더.
- MCP: `McpServer.RunAsync`가 줄마다 `Task.Run(HandleLineAsync)` — 처리기가 동기라 직접 호출하면 읽기 루프가 막힌다(아래 ⑤).

## ⑤ 시도했다가 버린 것 (Dead Ends) 및 교훈
- **전체 덤프에 RVA·필드 오프셋·ICF 주석 붙이기** (`experiment/dummydll-offsets`, 커밋 9703453, 삭제됨): 공용 코드 경고 소음, 원래 이름이라 Interop 이름과 안 맞음. → `closures`로 대체.
- **MetadataLoadContext로 메서드마다 속성 읽어 ICF 색인**: STARTRAIL 93개 DLL에서 15.8초. → System.Reflection.Metadata 병렬로 0.6초.
- **기본 C# 스켈레톤 코드에 ISIL 병합 시도**: 기본 덤프는 모드 빌드용이므로 본문이 들어가면 컴파일 불가/노이즈 발생. → 독립된 `isil` / `search-isil` 도구로 분리하여 로직 파악 속도 극대화 (`muse dash test` 방식).
- **"로컬 함수는 Interop에 없다"는 판단 (틀렸음)**: `_g__` 문자열이 0건이라 없다고 봤지만, 실제로는 이름에 `|`가 있어 Il2CppInterop이 난독화된 이름으로 보고 `Method_Internal_Static_Void_Int32_PDM_0`처럼 **시그니처 기반 이름으로 바꾼 것**이었다. `_PDM`·끝 번호는 생성 시점 분석에 달려 있어 규칙으로 못 맞춘다 → 토큰 매핑으로 해결. 2026-11-09 11개 게임(Muse Dash, PLATiNA LAB, STARTRAIL, STARGAZER, Transiruby, KAMITSUBAKI, TurretGirls, Food Wagon, O2Jam, Yasha, MiSide)에서 로컬 함수 968개 전부 이름 확인, 없음 0.
- **로컬 함수 이름 규칙 추정**: 위 이유로 거의 항상 틀린다. Il2CppAssemblies 없이 조회하면 `⚠ 추정` 경고를 붙인다.
- 참고로 람다(`<X>b__N`)는 규칙 추정이 거의 맞는다: 같은 11개 게임 람다 16,593개 중 16,590개 일치. 다른 3개는 같은 타입 안 이름 충돌로 Il2CppInterop이 시그니처를 덧붙인 경우(`_GetValue_b__5_0_Private_Void_IValue_0`). 람다는 `<>c`·`<>c__DisplayClass` 말고 소유 타입에 직접 생기는 것(`this`만 캡처)도 약 18%라 출력 범위를 두 가지로 줄이지 않는다. 람다 조회가 실제 모딩에서 얼마나 쓸모 있는지는 아직 판단 전.
- **ISIL 검색을 `Parallel.ForEach` + `ConcurrentBag` + `state.Stop()`으로 limit에서 끊기** (2026-11-15 교체): 먼저 끝난 스레드 순으로 잘려 같은 검색어도 실행마다 결과가 달랐다(`search-isil call --limit 200` 출력 크기 30,501 ↔ 26,054). "총 N건"도 실제 총수가 아니었다. → PLINQ `AsOrdered` + `Take(limit+1)`.
- **ISIL 타입 파일을 찾을 때마다 폴더 전체 재귀 탐색** (최대 4회, 1만 5천 파일): → 한 번 만든 `IsilFileIndex` 재사용. 단 CLI는 매번 새 프로세스라 색인 비용이 커서, 단순 이름은 `Assembly-CSharp` 하위만 먼저 본다(이걸 빼면 `isil StageBattleComponent`가 약 0.25→0.4초로 느려졌다).
- **MCP 도구 처리기를 읽기 루프에서 직접 await** (주석은 "동시에 처리한다"였지만 처리기가 `Task.FromResult(동기 호출)`이라 실제로는 직렬): 긴 `search_isil`·`inspect_closures` 동안 `ping`·`notifications/cancelled`를 못 받았다. → `Task.Run`.
- **`IsilLocator`가 `Assembly-CSharp` 폴더만 보고 ISIL로 판정**: C# 레퍼런스 덤프 폴더(`Decompiled/Assembly-CSharp/*.cs`)를 ISIL로 오인해 엉뚱한 "타입 없음"을 냈다. → 그 안에 `.txt`가 있어야 ISIL.
- **`IsilDumper`가 출력 폴더만 보고 성공 판정**: Cpp2IL이 실패해도 예전 덤프가 남아 있으면 성공으로 보고했다. → 종료 코드 먼저.
- **`ClosureInspector` 단일 인스턴스 캐시 교체 병목**: 여러 더미 디렉터리(`DummyDll` / `cpp2il_out` / `IsilDump` 필드 오프셋 등)를 교대로 호출할 때마다 캐시가 파괴·재생성되어 메타데이터를 다시 읽는 병목이 있었다. → `ConcurrentDictionary` 기반 Multi-Cache로 개선.
- **ISIL 검색 시 `StringReader.ReadLine` GC 할당 병목**: 수십만 줄의 텍스트를 읽을 때 매 줄마다 문자열 인스턴스가 힙에 할당되어 GC 일시정지가 발생했다. → `text.AsSpan().EnumerateLines()`와 Span 비교를 적용하여 매칭되지 않는 99.9% 줄에 대해 힙 할당 0(Zero-Allocation) 달성.
- **MelonLoader 최신 버전 및 Unity 6 / 다양한 Cpp2IL 경로 대응(업데이트 내성)**: `MelonLoader/Dependencies/Cpp2IL/Cpp2IL.exe`, `Dependencies/Cpp2IL/cpp2il_out`, Unity 6의 `data.unity3d`, `UnityCrashHandler64.exe` 등 감지 패턴을 확장하여 모드로더나 엔진 버전 업 시 경로 미탐지 오류를 원천 차단.
- **제네릭 제약 조건(`where T : class, new()`, 상속 제약) 복원**: 기존 스켈레톤 덤프에서 누락되던 타입 및 메서드의 제네릭 제약조건을 `GenericParameterAttributes` 및 `GetGenericParameterConstraints` 리플렉션 분석으로 완벽 복원하여, 모드 컴파일 시 타입 불일치 오류를 사전 차단.
- **ISIL 다중 키워드(AND) 검색 지원**: `search-isil` 검색 시 공백으로 구분된 여러 단어(예: `call StageBattleComponent`)에 대해 가장 희귀한 핵심 단어로 1차 바이트 필터링 후 라인 단위 전체 토큰 AND 매칭을 수행하도록 개선하여 로직 추적 생산성 극대화.
- **GUI Cpp2IL ISIL 덤프 연동**: CLI/MCP에만 있던 ISIL 덤프 트리거를 GUI의 실행 제어 영역에 버튼으로 정식 탑재하여 원클릭 ISIL 디스어셈블리 덤프 지원.
- **`publish.bat` 락 회피 배포**: 백그라운드 MCP 프로세스가 활성 상태일 때도 `move /y`와 `ModdingSupportTool.old.exe` 교체 기법으로 에디터 재시작 없이 무중단 배포 지원.

## ⑥ 빌드와 배포
```bash
dotnet build ModdingSupportTool/ModdingSupportTool.csproj -c Debug
```
- 릴리스: `publish.bat` → `Publish/ModdingSupportTool.exe` (단일 파일, win-x64, .NET 10 런타임 필요) + `run_dump.bat`.
  - **MCP 업데이트 안내**: `publish.bat`에 실행 중 파일 락 자동 우회(Rename) 메커니즘이 적용되어 에디터가 켜져 있어도 배포가 가능하지만, 새로 추가된 MCP 도구 목록(`dump_game_isil`, `inspect_isil_method`, `search_isil` 등)을 에이전트에 반영하려면 Antigravity나 Claude Code를 껐다 켜주면 된다.
- 이 도구 자체는 게임 `Mods/`에 배포하지 않는다. 도구가 만든 모드 프로젝트는 `dotnet build -c Release` 후 `<게임>/Mods/`에 DLL을 넣는다(`-p:CopyToMods=true`).
- 에이전트 연동: `ModdingSupportTool.exe agent install` (스킬 `agent/skills` + MCP 등록).
- git 푸시는 `origin`(GitHub)으로 한다.

## GitHub 릴리스 배포 규칙

- **GitHub 릴리스에 배포할 때는 빌드된 `.dll` 파일 자체를 릴리스 에셋으로 올린다.** zip으로 묶어 올리지 않는다.
- 여러 DLL이 필요하면 각 `.dll`을 개별 에셋으로 첨부한다. (2026-12-01 사용자 지시)
