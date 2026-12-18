[한국어](../docs/usage.md) · [English](../docs-en/usage.md) · [日本語](../docs-ja/usage.md) · [简体中文](../docs-zh-CN/usage.md)

# 사용법 가이드 (Usage Guide)

`Modding Support Tool`을 쓰는 방법(GUI, 드래그 앤 드롭, CLI, AI 에이전트 연동, 독립 프로젝트 내보내기)을 안내합니다.

> 이 도구는 Unity(Mono/Il2Cpp) 게임에 **MelonLoader로 주입할 모드 DLL**을 만들 때 참고할 레퍼런스를 만듭니다.
> Unreal Engine 게임은 **UE4SS**, Il2Cpp 메서드 본문·네이티브 바이너리 분석은 Cpp2IL / Il2CppDumper + Ghidra·IDA 등을 쓰세요.

---

## 1. GUI

### 실행
- `Publish\ModdingSupportTool.exe`를 인자 없이 실행하거나, 개발 중엔 `dotnet run --project ModdingSupportTool`.

### 순서
1. **입력 경로 지정** — `[폴더 선택]`/`[DLL 파일 선택]` 또는 리듬게임 프리셋 버튼. (이 PC에 없는 프리셋은 비활성화되고, 마우스를 올리면 경로가 보입니다)
2. **엔진 판별 확인** — 입력을 멈추면 잠시 뒤 백그라운드에서 판별해 `Unity IL2CPP`/`Unity Mono` 배지와 근거를 보여 주고, 엔진과 입력 폴더(예: `MelonLoader/Il2CppAssemblies`, `*_Data/Managed`)를 자동으로 맞춥니다.
3. **옵션**
   - SignatureDumper: `Il2CppInterop 내부 멤버도 출력` (기본 꺼짐 — 모드 작성엔 필요 없고 출력이 두 배 가까이 커짐)
   - ilspycmd: 프로젝트 파일(`-p`), 네임스페이스 폴더 분할, **AI 아웃라인 동시 생성**
4. **[덤프 시작]** — 로그 창에 진행 상황이 나오고 끝나면 출력 폴더에 결과와 `reference.json`이 생깁니다.
   - 기본 출력: 저장소 안에서 실행하면 `<저장소>/Decompiled`, 배포본만 있으면 exe 옆 `Decompiled`

### AI 에이전트 연동 영역
- **[🤖 AI 에이전트에 설치]** — 이 PC에서 감지된 Claude Code·Antigravity·Gemini CLI에 스킬을 설치하고 MCP 서버를 등록합니다. 에이전트를 다시 시작하면 적용됩니다.
- **[연동 상태]** — 에이전트별 스킬·MCP 등록 상태를 로그에 출력합니다.
- **MCP 명령** — 다른 MCP 클라이언트에 직접 등록할 때 복사해서 쓰는 명령입니다.

### 상태 표시·단축키·복사
- **판별 배지 색** — `Unity IL2CPP`/`Unity Mono`는 초록, `미감지`·`판별 실패`는 주황으로 바뀌어 수동으로 엔진을 골라야 하는 상황이 바로 보입니다.
- **상태 줄 색** — 진행 중은 파랑, 성공은 초록, 실패는 주황빛 빨강입니다. 덤프·ISIL 덤프가 끝나면 걸린 시간을 함께 보여 줍니다(예: `덤프 완료 (12.3초)`). 소리 알림이 없어도 결과를 색과 문구로 구분할 수 있습니다.
- **단축키** — `Ctrl + Enter` 덤프 시작, `Esc` 작업 중지.
- **[복사]** (MCP 명령 옆) — MCP 서버 실행 명령을 클립보드에 넣습니다. **[로그 복사]** — 전체 로그를 클립보드에 넣습니다(문제 보고·에이전트에 붙여 넣기용).
- **로그 자동 스크롤** — 맨 아래를 보고 있을 때만 새 로그를 따라갑니다. 위로 올려 앞부분을 읽는 동안에는 끌어내리지 않고, 다시 맨 아래로 내리면 따라가기를 재개합니다.
- **끌어다 놓기** — 게임 폴더나 DLL을 창 아무 곳에나 끌어다 놓으면 입력 경로 칸에 들어가고 엔진 판별이 다시 실행됩니다. 덤프 중에는 받지 않고, 이 PC의 폴더·파일이 아니면 상태 줄에 실패로 알립니다.

---

## 2. 드래그 앤 드롭 / 더블 클릭 ([`run_dump.bat`](../run_dump.bat))

- 게임 설치 폴더나 `Assembly-CSharp.dll`을 `run_dump.bat` 위에 끌어다 놓으면 판별 후 `Decompiled/`에 덤프합니다.
- 더블 클릭하면 이 PC에 있는 첫 번째 프리셋 경로로 덤프합니다.
- `run_dump.bat [입력경로] [출력폴더] [타겟DLL목록]`으로도 실행할 수 있습니다.

---

## 3. CLI

```powershell
ModdingSupportTool.exe help
```

### 덤프
```powershell
# 새 형식
ModdingSupportTool.exe dump "H:\muse dash hwa" ".\Decompiled\MuseDash"
ModdingSupportTool.exe dump "D:\Games\MyGame" --engine ilspy --no-outline
ModdingSupportTool.exe dump "D:\Games\Il2CppGame" --keep-interop

# 예전 형식 (그대로 동작)
ModdingSupportTool.exe --cli
ModdingSupportTool.exe "H:\muse dash hwa\MelonLoader\Il2CppAssemblies" ".\MyOutput" "Assembly-CSharp.dll"
ModdingSupportTool.exe -i "H:\steam\steamapps\common\A Short Hike" -o ".\Decompiled" -t "Assembly-CSharp.dll"
ModdingSupportTool.exe --outline ".\Decompiled\Assembly-CSharp" ".\Decompiled_Outline\Assembly-CSharp"
```

### 레퍼런스 조회와 코드 생성 (`--ref <덤프 폴더>`, 생략하면 기본 출력 폴더)
```powershell
ModdingSupportTool.exe detect "H:\muse dash hwa"
ModdingSupportTool.exe refs ".\Decompiled\MuseDash"
ModdingSupportTool.exe search "PlayerController" --ref ".\Decompiled\MuseDash"
ModdingSupportTool.exe search "*Score*" --kind method --ns Il2CppAssets --ref ".\Decompiled\MuseDash"
ModdingSupportTool.exe search "MoveNext" --include-generated --ref ".\Decompiled\MuseDash"
ModdingSupportTool.exe type "AccountCanvas" --member "OnBtnLoginClick" --ref ".\Decompiled\MuseDash"
ModdingSupportTool.exe patch "AccountCanvas" "OnBtnLoginClick" --kind postfix --ref ".\Decompiled\MuseDash"
ModdingSupportTool.exe closures "AccountCanvas" "OnBtnLoginClick" --dummy "H:\muse dash hwa" --ref ".\Decompiled\MuseDash"
ModdingSupportTool.exe template "H:\muse dash hwa" "MyFirstMod" --author "me" --out "D:\Mods\MyFirstMod"
```

### 훅이 안 잡힐 때: 2단계 에스컬레이션과 `closures` (Mono / Il2Cpp)
기본 덤프와 `search`(기본적으로 컴파일러 생성 람다·클로저·상태 머신 제외)만으로 대부분의 Harmony 패치를 만들 수 있습니다. `type`/`patch`에서 코루틴·람다가 감지되어 에스컬레이션 힌트가 뜨거나 아래 상황일 때 `closures`로 분석한 뒤 `patch`에 람다·`MoveNext` 이름을 그대로 넘겨 전용 패치 코드를 생성합니다.

- **Mono**: `*_Data/Managed`에서 람다·클로저·코루틴의 IL 요약(호출·문자열·필드·분기)을 뽑고, `patch`가 `TargetMethod()` + 업데이트 내성 동적 탐색 폴백 코드를 생성합니다.
- **Il2Cpp**:
  - 패치가 엉뚱한 곳에서도 실행된다 → `⚠ ICF`: 링커가 같은 기계어를 한 주소로 합쳤고, Il2CppInterop 패치는 그 네이티브 주소에 걸립니다(`patch`가 ICF 가드 추가).
  - 코루틴/async 메서드를 패치했는데 본문이 안 잡힌다 → `→ 본문은 <X>d__N.MoveNext`와 상태·지역 변수 필드 오프셋(`patch`가 `__state` 추적 템플릿 생성).
  - 람다·로컬 함수를 패치하고 싶다 → Harmony에 쓸 실제 Interop 이름(개명된 `Method_Private_..._0` 포함)과 ISIL 한 줄 요약. Interop에 미노출된 메서드는 `patch`가 `NativeHook` 템플릿을 생성합니다.

`--dummy`에는 게임 폴더를 넣는 것을 권장합니다. MelonLoader가 만든 `MelonLoader/Dependencies/Il2CppAssemblyGenerator/Cpp2IL/cpp2il_out`을 찾고, 옆의 `MelonLoader/Il2CppAssemblies`에서 메서드 토큰으로 실제 Interop 이름을 확정합니다(`Il2CppAssemblies에서 확인`). Il2CppDumper 출력의 `DummyDll` 폴더만 넣으면 이름은 규칙 추정이며, 로컬 함수에는 `⚠ 추정` 경고가 붙습니다(실제 이름과 거의 다름). 이때 같은 게임의 덤프(`--ref`, 생략하면 `reference.json`의 게임 루트가 같은 덤프)가 있으면 람다 이름은 확인됩니다.

### 메서드 로직을 읽을 때: `dump-isil` / `isil` / `search-isil` (Il2Cpp)
Il2Cpp 기본 덤프에는 메서드 본문이 없습니다. 분기·계산·필드 대입을 봐야 할 때 MelonLoader가 받아 둔 Cpp2IL로 ISIL 텍스트를 덤프해 읽습니다.

```powershell
ModdingSupportTool.exe dump-isil "H:\muse dash hwa"                                # <게임>/IsilDump 생성 (약 30초)
ModdingSupportTool.exe isil "StageBattleComponent" --isil "H:\muse dash hwa"       # 메서드 목록 + 필드 오프셋
ModdingSupportTool.exe isil "StageBattleComponent" "GameStart" --isil "H:\muse dash hwa"
ModdingSupportTool.exe isil "SpecialSongManager.HideBmsInfo" --isil "H:\muse dash hwa" # 중첩 타입 (파일은 Outer_NestedType_Inner.txt)
ModdingSupportTool.exe search-isil "InvokeHideBms" --type "SpecialSongManager" --isil "H:\muse dash hwa"
```

- `isil`은 필드 오프셋 표(`@0x28 invokeType`)를 함께 보여 주므로 ISIL의 `[rbx+0x28]` 같은 참조를 바로 읽을 수 있습니다. 메서드 이름이 정확히 같은 것이 있으면 그것만, 없으면 시그니처에 그 글자가 든 것을 보여 줍니다.
- `search-isil`은 대소문자를 구분하지 않는 단순 문자열 검색(정규식 아님)입니다. 결과는 게임 코드(Assembly-CSharp) 먼저, 파일·줄 순서로 **항상 같게** 나오고, `--type`이 없으면 UnityEngine*·mscorlib은 건너뜁니다. 기본 30건, `--limit`으로 최대 500건.
- `--isil`을 생략하면 같은 프로세스(MCP)의 마지막 `dump-isil` 결과 → 레퍼런스(`reference.json`)의 게임 루트 순으로 찾습니다.

### 명령 오타와 옵션 값 검사
- 경로도 옵션도 아닌 짧은 단어(예: `serach`)는 예전 덤프 형식으로 넘기지 않고 `알 수 없는 명령`과 가장 가까운 명령(`search`)을 알려 주며 종료 코드 1로 끝납니다.
- `--engine`(CLI)·`engine`(MCP)은 `auto | signature | ilspy`(별칭 `signaturedumper`, `ilspycmd`)만 받습니다. 모르는 값은 예전처럼 조용히 `auto`로 바꾸지 않고 오류로 알립니다.
- `dump-isil`도 `Ctrl + C`로 멈출 수 있고, Cpp2IL 자식 프로세스까지 정리한 뒤 종료 코드 2로 끝납니다.
- 값이 필요한 옵션 바로 뒤에 다른 `--옵션`이 오면 그 옵션을 값으로 먹지 않습니다. 예전에는 `search "MoveNext" --include-generated --ref ".\Decompiled\MuseDash"`에서 `--include-generated`가 `--ref`를 값으로 가져가 경로가 검색어에 섞였습니다. `--include-generated`는 이제 값을 받지 않는 플래그입니다.
- `agent install`의 범위는 `--scope user|project`가 우선이고, 없으면 `--project [폴더]`·`--project-scope`는 프로젝트 범위, `--user`는 사용자 범위입니다. 예전에는 `--project-scope`를 받아 놓고 무시해 사용자 전역에 설치했습니다. `--user`와 `--project`를 함께 주면 종료 코드 1로 알립니다.

### 종료 코드
- `0`: 성공
- `1`: 입력/인자 오류 (경로 없음, 기본 경로 없음, 알 수 없는 옵션 값)
- `2`: 사용자 취소 (`Ctrl + C`)
- `3`: 덤프·도구 실패 (대상 어셈블리를 하나도 못 덤프했거나 일부 실패, `type`/`patch`/`isil`의 타입·멤버를 찾지 못함, ISIL 폴더 없음, Cpp2IL 비정상 종료 등. 검색 결과 0건은 실패가 아님)
  - 예: `ilspycmd` 미설치, Il2Cpp 게임인데 `MelonLoader/Il2CppAssemblies`가 아직 없음

출력이 파이프/파일로 리디렉션되면 그대로 그쪽으로 나갑니다. (에이전트가 실행해도 출력을 받을 수 있음)

---

## 4. AI 에이전트 연동

### 설치 (명령 한 번)
```powershell
ModdingSupportTool.exe agent install                                   # 감지된 에이전트 전부, 사용자 전역
ModdingSupportTool.exe agent install --client claude                   # claude | antigravity | gemini | all (쉼표로 여러 개)
ModdingSupportTool.exe agent install --scope project --project "D:\Mods\MyMod"
ModdingSupportTool.exe agent install --source github                   # GitHub 최신 스킬 MD를 내려받아 설치
ModdingSupportTool.exe agent install --source "https://example.com/agent"   # 같은 구조의 다른 URL
ModdingSupportTool.exe agent install --source ".\agent"                # 로컬 폴더(빌드 없이 스킬 수정 시험)
ModdingSupportTool.exe agent install --no-mcp                          # 스킬만
ModdingSupportTool.exe agent install --dry-run                         # 미리보기
ModdingSupportTool.exe agent status
ModdingSupportTool.exe agent uninstall --client claude
```

| 에이전트 | 사용자 스킬 | 프로젝트 스킬 | MCP 등록 |
| :--- | :--- | :--- | :--- |
| Claude Code | `~/.claude/skills/melonloader-mod-reference` | `.claude/skills/...` | `claude mcp add --scope user` / `.mcp.json` |
| Antigravity | `~/.gemini/config/skills/...` | `.agents/skills/...` | `~/.gemini/config/mcp_config.json` (전역만) |
| Gemini CLI 등 | `~/.agents/skills/...` | `.agents/skills/...` | `gemini mcp add --scope user` / `.gemini/settings.json` |

- 설치되는 파일: `SKILL.md`, `references/{workflow,scope,harmony-patterns,il2cpp-interop,project-setup}.md`, 설치 시 생성되는 `references/local-install.md`(exe 경로·CLI 대체 명령)
- 이미 같은 이름의 스킬이 있는데 이 도구가 설치한 것이 아니면 건드리지 않습니다(`--force`로 덮어쓰기).
- JSON 설정은 다른 항목을 그대로 두고 `modding-support-tool` 항목만 바꾸며, 처음 고칠 때 `*.mst-backup`을 남깁니다.
- **MCP에 등록되는 exe 경로**는 지금 실행 중인 exe입니다. `bin\Debug`가 아니라 `publish.bat`으로 만든 `Publish\ModdingSupportTool.exe`에서 설치하세요. (exe를 옮겼다면 다시 `agent install`)

### 플러그인으로 설치 (스킬만)
```text
/plugin marketplace add magjangin/modding-support-tool          # Claude Code
/plugin install modding-support-tool@modding-support-tool
agy plugin install <저장소>/agent                                # Antigravity
gemini skills install https://github.com/magjangin/modding-support-tool --path agent/skills/melonloader-mod-reference
```

### 에이전트에게 이렇게 말해 보세요
- "H:\muse dash hwa 게임이 Il2Cpp인지 확인하고 MelonLoader 레퍼런스를 덤프해 줘"
- "레퍼런스에서 노트 판정 메서드를 찾아서 Harmony Postfix로 판정 결과를 로그에 찍는 모드를 만들어 줘"
- "이 게임용 MelonLoader 모드 프로젝트를 만들고 빌드까지 해 줘 (Mods 복사는 묻고 해)"

에이전트는 스킬(`melonloader-mod-reference`)에 따라 판별 → 덤프 → 검색 → 패치/템플릿 → 빌드 순서로 진행하고, Unreal 게임이면 UE4SS를 안내합니다.

---

## 5. 독립 실행형 SignatureDumper 내보내기

모드 프로젝트와 분리된 가벼운 콘솔 도구가 필요할 때 씁니다.

1. GUI 오른쪽 위 `[📦 SignatureDumper 소스 내보내기]`를 누르고 빈 폴더를 고릅니다.
2. 생성 파일:
   - `SignatureDumper.csproj` (`net472;net8.0`)
   - `Program.cs` (진입점)
   - `SignatureDumper.cs` — **앱에 내장된 덤퍼 코어와 같은 파일**
   - `README.md`
3. 실행:
   ```powershell
   dotnet run --framework net8.0 -- "<어셈블리폴더>" ".\Decompiled" "Assembly-CSharp.dll" [--keep-interop]
   ```
   - Il2Cpp(MelonLoader `Il2CppAssemblies`)는 **net8.0**으로 실행하세요. net472 빌드는 .NET 6 대상인 Il2CppInterop 어셈블리를 읽을 수 없어 원인을 알려 주고 실패(종료 코드 3)합니다. net472는 Mono 게임용입니다.
   - 종료 코드: `0` 성공, `1` 인자 없음/입력 폴더 없음, `3` 덤프 실패
