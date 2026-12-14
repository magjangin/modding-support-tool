# 검증 환경, 런타임 백엔드 및 빌드·배포 상세

## 1. 검증에 쓴 게임·버전 (도구가 고정하지는 않음)

도구는 특정 게임 버전에 묶이지 않는다. 아래는 `closures`(2026-11-09) 검증에 사용한 환경이다.

| 대상 | 버전 | 입력 |
| :--- | :--- | :--- |
| Muse Dash (PC) | 6.7.0 (Steam 밖 독립 사본 `H:\muse dash hwa`) | MelonLoader v0.7.3, Cpp2IL ISIL 덤프 (`H:\muse dash hwa\IsilDump`) 및 `cpp2il_out` |
| Sixtar Gate STARTRAIL (Steam 1802720) | Build ID 26455233 (현재 설치본 26945073), 고정 안 함(`.acf` 패치 차단 없음) | MelonLoader v0.7.3 Open-Beta, Cpp2IL `2022.1.0-pre-release.21` `cpp2il_out` |
| DankaguPL | Il2CppDumper 출력 (32비트) | `Il2CppDumperOut/DankaguPL/DummyDll` (git 제외) |
| 2D Neon Cube | Mono | `Managed` 폴더 → DummyDll 아님 오류 경로 확인용 |

- 게임이 업데이트되면 RVA가 바뀐다. MelonLoader가 다음 실행 때 `cpp2il_out`을 다시 만들므로 `closures`는 다시 조회하면 된다.

## 2. 런타임 백엔드와 입력 경로

- **Mono**: `*_Data/Managed` → `ilspycmd` 전체 디컴파일 + Roslyn 아웃라인.
- **Il2Cpp**: `MelonLoader/Il2CppAssemblies`(Il2CppInterop) → 내장 `SignatureDumper` 시그니처 스켈레톤(본문 없음).
- **Il2Cpp 주소 조회(`closures`)**: `MelonLoader/Dependencies/Il2CppAssemblyGenerator/Cpp2IL/cpp2il_out`(MelonLoader가 자동 생성) 또는 Il2CppDumper `DummyDll`.
- **Il2Cpp 메서드 본문/로직 분석(`dump-isil`, `isil`, `search-isil`)**: `MelonLoader/Dependencies/Il2CppAssemblyGenerator/Cpp2IL/Cpp2IL.exe`로 전체 ISIL 텍스트 추출(`IsilDump/`) + `cpp2il_out` 필드 오프셋 테이블 연계.
- **MelonLoader 최신 버전 및 Unity 6 / 다양한 Cpp2IL 경로 대응(업데이트 내성)**:
  - `MelonLoader/Dependencies/Cpp2IL/Cpp2IL.exe`
  - `Dependencies/Cpp2IL/cpp2il_out`
  - Unity 6의 `data.unity3d`, `UnityCrashHandler64.exe` 등 감지 패턴 확장으로 모드로더/엔진 버전 업 시 경로 미탐지 오류를 차단한다.
- **출력 기본 위치**: `Decompiled/<게임이름>/` (+ `reference.json` 매니페스트).

## 3. 빌드·배포 및 릴리스 규칙

- **디버그 빌드**:
  ```bash
  dotnet build ModdingSupportTool/ModdingSupportTool.csproj -c Debug
  ```
- **릴리스 패키징**: `publish.bat` → `Publish/ModdingSupportTool.exe` (단일 파일, `win-x64`, .NET 10 런타임 필요) + `run_dump.bat`.
  - **락 회피 무중단 배포**: 백그라운드 MCP 프로세스가 활성 상태여도 `move /y`와 `ModdingSupportTool.old.exe` 교체 기법으로 에디터 재시작 없이 배포한다.
  - **MCP 업데이트 반영**: 새로 추가된 MCP 도구 목록(`dump_game_isil`, `inspect_isil_method`, `search_isil` 등)을 에이전트에 반영하려면 Antigravity 또는 Claude Code를 재시작한다.
- **도구/모드 배포 구분**: 이 도구 자체는 게임 `Mods/`에 배포하지 않는다. 도구가 만든 모드 프로젝트는 `dotnet build -c Release` 후 `<게임>/Mods/`에 DLL을 넣는다(`-p:CopyToMods=true`).
- **에이전트 연동**: `ModdingSupportTool.exe agent install` (스킬 `agent/skills` + MCP 등록).
- **Git 원격 푸시**: git 푸시는 `origin`(GitHub)으로 한다.
- **GitHub 릴리스 배포 규칙** (2026-12-01 사용자 지시):
  - GitHub 릴리스에 배포할 때는 빌드된 `.dll` 파일 자체를 릴리스 에셋으로 올린다. zip으로 묶어 올리지 않는다.
  - 여러 DLL이 필요하면 각 `.dll`을 개별 에셋으로 첨부한다.
