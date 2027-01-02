# AGENTS.md — Modding Support Tool

MelonLoader 모드(DLL) 작성용 C# 레퍼런스 생성기(Unity Mono / Il2Cpp). GUI(Avalonia) + CLI + MCP 서버가 단일 구현(`Agent/ModdingToolkit.cs`)을 공유한다.
- **런타임/환경**: .NET 10(`win-x64` 단일 파일 배포), Avalonia `12.2.2` (현재 버전 `0.1.13`), Mono(`*_Data/Managed` → `ilspycmd`), Il2Cpp(`MelonLoader/Il2CppAssemblies` → 내장 `SignatureDumper`, `cpp2il_out` / `IsilDump`). 검증 게임: Muse Dash 6.7.0, STARTRAIL Build `26455233` (현재 설치본 `26945073`, MelonLoader v0.7.3, Cpp2IL `2022.1.0-pre-release.21`), DankaguPL, 2D Neon Cube.
- **출력·범위**: 기본 출력 `Decompiled/<게임이름>/` + `reference.json`. Unreal(`UE4SS`)·네이티브 완전 디컴파일은 범위 밖(REA Ghidra/IDA 몫).

## 항상 지킬 불변식 (Always-On Invariants)

1. **기본 덤프는 `Il2CppInterop`(`Il2Cpp…`) 이름 유지**: 모드 코드와 `generate_harmony_patch` 호환성을 위해 `DummyDll` 원래 이름으로 바꾸지 않는다.
2. **주소(`closures`)·ICF·본문(`isil`)은 기본 덤프에서 분리 & 2단계 에스컬레이션**: 전체 덤프에 RVA/ICF를 붙이면 공용 코드 경고가 수천 줄 생기고, ISIL을 섞으면 C# 스켈레톤 컴파일이 깨진다. `search_reference`는 기본적으로 컴파일러 생성 람다·클로저·상태 머신을 제외한 깔끔한 1차 결과를 반환하며, `read_reference_type`·`generate_harmony_patch`에서 코루틴/람다가 감지되면 에스컬레이션 힌트를 안내한다. 2단계 진입 시 `inspect_closures`(Mono `Managed` IL 요약 + Il2Cpp `DummyDll`/ISIL 요약) → `generate_harmony_patch`(Mono `TargetMethod`+동적 폴백, Il2Cpp 개명·ICF 가드·`MoveNext` `__state`·`NativeHook`)로 이어진다.
   - Cpp2IL 덤프의 시간 제한은 60분이다. 15분이던 때는 큰 Il2Cpp 게임이나 느린 하드에서 정상 작업이 끊길 수 있었다(2026-12-26).
3. **Interop 이름 확인 우선순위**: ① `Il2CppAssemblies` 토큰 매핑(`InteropTokenMap`) ② 같은 게임(`reference.json`의 `GameRoot` 일치) 레퍼런스 ③ 규칙 추정(`⚠ 추정`). 다른 게임 덤프로 교차 확인 금지.
4. **ISIL 판정·탐색 규칙**: `IsilLocator`는 `Assembly-CSharp` 폴더 내 `.txt` 존재로 ISIL을 우선 판정하고, 그 폴더가 없을 때의 보조 판정(루트·하위 폴더 `.txt`)은 게임 루트(`GameLocator.IsGameRoot`)에서는 쓰지 않으며, `IsilDumper`는 출력 폴더가 아니라 `Cpp2IL` 종료 코드로 성공을 판정한다.
5. **결정적 검색·비동기 MCP**: `search-isil`은 PLINQ `AsOrdered().Take(limit+1)`로 결과를 고정하고, `McpServer.RunAsync`는 줄마다 `Task.Run(HandleLineAsync)`로 읽기 루프 차단을 막는다. 외부 프로세스(`IsilDumper`, `DumpService`)의 종료 후 파이프 드레인은 UI 스레드 동기 대기를 피하도록 `Task.Run(() => process.WaitForExit(5000))`로 수행하며, 취소·타임아웃 `Kill` 뒤에도 백그라운드에서 `WaitForExit(3000)`으로 핸들을 정리한다(2026-12-31).
   - `MainViewModel`의 로그 큐는 `MaxPendingLogLines=4,000`·`150ms` 스로틀로 대량 출력 시 메모리·`TextBox` 재레이아웃 지연을 제한하고, `MainWindow`의 자동 스크롤은 `_scrollPending`으로 병합한다. `Dispose()` 및 `ReplaceCts`는 진행 중 `CancellationTokenSource`를 취소만 하고 해제는 소유 작업의 `finally`에 맡긴다. `McpServer`는 `stdout`/`stderr`의 `IOException`·`ObjectDisposedException`(EPIPE)을 삼켜 정상 종료하고, `arguments`가 객체가 아니면 `-32602`로 거절한다. `ClosureInspector.Use`는 참조 카운팅(`CacheEntry`)과 폴더별 `OpLock`으로 병렬 MCP 호출 및 캐시 교체 시 조기 `Dispose`를 막는다.
6. **GitHub 릴리스 에셋 규칙**: 빌드된 `.dll` 파일 자체를 개별 에셋으로 첨부하며 zip으로 묶지 않는다(2026-12-01).

## 빌드·배포·연동 명령

```bash
# 디버그 빌드
dotnet build ModdingSupportTool/ModdingSupportTool.csproj -c Debug

# 릴리스 패키징 (Publish/ModdingSupportTool.exe + run_dump.bat, 실행 중 락 회피 교체)
publish.bat

# 에이전트 연동 (스킬 agent/skills + MCP 등록; 새 MCP 도구는 에디터 재시작 필요)
ModdingSupportTool.exe agent install

# 도구가 생성한 모드 프로젝트 빌드 및 <게임>/Mods/ 배포 (도구 자체는 배포 안 함)
dotnet build -c Release -p:CopyToMods=true
```
- git 푸시는 `origin`(GitHub)으로 수행한다.

## 문서 라우팅 테이블

| 작업 영역 | 문서 | 포함 내용 |
| :--- | :--- | :--- |
| 아키텍처 개요 | [docs/architecture.md](docs/architecture.md) | GUI·CLI·MCP 계층 구조 및 공통 코어 설계 |
| 파일·폴더 구조 | [docs/file-structure.md](docs/file-structure.md) | 솔루션 디렉터리·모듈별 파일 위치 |
| 핵심 로직 상세 | [docs/core-logic.md](docs/core-logic.md) | 덤프·색인·검색·패치 생성 내부 구현 |
| 사용법 안내 | [docs/usage.md](docs/usage.md) | GUI·CLI·MCP 명령어 및 옵션 사용법 |
| 코드 스니펫 | [docs/code-snippets.md](docs/code-snippets.md) | 주요 API·패치 패턴 예제 |
| 환경·백엔드·배포 | [docs/handover/environments-and-backends.md](docs/handover/environments-and-backends.md) | 검증 게임·버전(Build ID)·입력 경로·Unity 6/Cpp2IL·배포·GitHub 릴리스 |
| 설계 의도·파이프라인 | [docs/handover/architecture-and-pipelines.md](docs/handover/architecture-and-pipelines.md) | ICF/`MetadataLoadContext`/토큰 매핑 근거, `closures`·`isil`·MCP 흐름 |
| Dead Ends·최적화 | [docs/handover/dead-ends-and-optimizations.md](docs/handover/dead-ends-and-optimizations.md) | 폐기된 시도, 로컬 함수 968건 실측 교훈, 캐시·Zero-Alloc 최적화 이력 |

## 화면 모양 (2026-12-23)

- `Styles/Hwa.axaml`은 도구 31곳이 함께 쓰는 공통 모양이다(버튼·탭 크기, 카드, 순서 번호, 빈 목록 안내). **이 저장소에서만 고치지 말 것.** 이 도구에만 필요한 모양은 `App.axaml`이나 화면 파일에 둔다. 강조색과 바탕색은 `App.axaml`의 `FluentTheme.Palettes`에 있다.
- 빈 목록에는 다음에 할 일을 적는다(`StackPanel Classes="empty"`). 목록 항목 수 바인딩은 `IsVisible="{Binding !#목록이름.ItemCount}"`.
- 화면 확인은 Avalonia.Headless로 실제 앱을 창 없이 띄워 그림으로 뽑아서 했다(어두운 테마). 마우스로 직접 눌러 보는 실기는 하지 않았다.
