---
name: melonloader-mod-reference
description: >-
  Unity 게임(Mono/Il2Cpp)에 MelonLoader로 주입할 모드 DLL을 만들 때 쓰는 레퍼런스 워크플로. Modding Support Tool
  (MCP 서버 modding-support-tool 또는 ModdingSupportTool.exe CLI)로 게임 어셈블리를 C# 레퍼런스로 덤프하고, 타입·메서드를
  검색해 실제 시그니처로 Harmony 패치와 모드 프로젝트(.csproj)를 만든다. Use when the user wants to make or fix a MelonLoader
  mod, hook/patch a Unity game method, find a class or method in Assembly-CSharp, or asks about Il2Cpp/Mono game internals
  for modding. Unreal Engine 게임(UE4SS)이나 네이티브 바이너리 리버싱에는 쓰지 않는다.
---

[한국어](../../../agent/skills/melonloader-mod-reference/SKILL.md) · [English](../../../agent-en/skills/melonloader-mod-reference/SKILL.md) · [日本語](../../../agent-ja/skills/melonloader-mod-reference/SKILL.md) · [简体中文](../../../agent-zh-CN/skills/melonloader-mod-reference/SKILL.md)

# MelonLoader 모드 레퍼런스 워크플로

Modding Support Tool은 **MelonLoader에 주입할 모드 DLL을 만들 때 참고할 C# 레퍼런스**를 만든다.
게임 코드를 직접 바꾸는 도구가 아니고, 에이전트가 "어떤 클래스의 어떤 메서드를 어떤 시그니처로 패치할지"를
추측하지 않고 확인하게 해 주는 도구다.

## 범위 먼저 확인

- 대상: Unity 게임 + MelonLoader. Mono(`*_Data/Managed/Assembly-CSharp.dll`)와 Il2Cpp(`GameAssembly.dll`) 모두.
- 범위 밖이면 이 스킬을 멈추고 알맞은 도구를 안내한다. 자세한 표: [references/scope.md](references/scope.md)
  - Unreal Engine 게임 → **UE4SS** (Lua/C++ 모드, SDK 헤더 덤프)
  - Il2Cpp 메서드 본문(실제 로직), 네이티브 바이너리 → Cpp2IL / Il2CppDumper + Ghidra·IDA
  - 런타임 메모리 값 → Cheat Engine, 에셋 → AssetRipper / UABEA

## 도구 사용 방식

MCP 도구(`modding-support-tool` 서버)가 보이면 그것을 쓴다. 안 보이면 같은 기능의 CLI를 쓴다.
실행 파일 경로는 [references/local-install.md](references/local-install.md)(설치 시 생성)에 있다. 그 파일이 없으면
사용자에게 `ModdingSupportTool.exe` 위치를 묻거나, 사용자가 `ModdingSupportTool.exe agent install`을 실행하게 한다.

| 단계 | MCP 도구 | CLI |
| :--- | :--- | :--- |
| 백엔드 판별 | `detect_unity_backend(path)` | `detect <경로>` |
| 레퍼런스 덤프 | `dump_game_reference(game_path)` | `dump <게임폴더> --out <출력>` |
| 개요 | `describe_reference()` | `refs --ref <출력>` |
| 검색 | `search_reference(query, kind)` | `search <이름> --kind method --ref <출력>` |
| 선언/본문 읽기 | `read_reference_type(type, member)` | `type <타입> --member <멤버> --ref <출력>` |
| Harmony 패치 | `generate_harmony_patch(type, method)` | `patch <타입> <메서드> --ref <출력>` |
| 람다·클로저·코루틴 분석 (Mono/Il2Cpp) | `inspect_closures(type, method)` | `closures <타입> <메서드> --dummy <게임폴더>` |
| ISIL 본문 덤프 (Il2Cpp 로직) | `dump_game_isil(game_path)` | `dump-isil <게임폴더> [-o <출력>]` |
| 메서드 ISIL·오프셋 읽기 | `inspect_isil_method(type, method)` | `isil <타입> [메서드] [--isil <게임폴더>]` |
| ISIL 전역 검색 (대소문자 무시·정규식 아님) | `search_isil(query, type_filter)` | `search-isil <검색어> [--type <타입>] [--limit N]` |
| 모드 프로젝트 | `generate_melon_mod_project(game_path, mod_name, output_dir)` | `template <게임폴더> <모드이름> --out <폴더>` |

CLI 명령 예와 출력 해석: [references/workflow.md](references/workflow.md)

## 절차

1. **판별** — `detect_unity_backend`로 백엔드, MelonLoader 설치 여부, Il2CppAssemblies 생성 여부를 본다.
   - MelonLoader가 없거나 Il2Cpp인데 `MelonLoader/Il2CppAssemblies`가 없으면: 사용자에게 MelonLoader를 설치하고
     게임을 한 번 실행해 달라고 한다. 그 전에는 덤프할 수 없다.
2. **덤프** — `dump_game_reference(game_path=<게임 루트>)`. 결과 폴더가 이후 호출의 기본 레퍼런스가 된다.
   - Il2Cpp: 시그니처 스켈레톤만 있다(메서드 본문 없음). Mono: 전체 소스 + 본문을 뺀 `_Outline`.
3. **1차 탐색 (깔끔한 기본 덤프 우선)** — 덤프 폴더를 통째로 읽거나 grep 하지 말고 `search_reference`로 좁힌다.
   - `search_reference`는 기본적으로 컴파일러 생성 람다·클로저·상태 머신을 제외한 깔끔한 결과만 돌려준다. **처음부터 람다를 뒤지지 말고 일반 메서드 진입점부터 찾는다.**
   - 진입점 후보: 싱글턴(`Instance`), `*Manager`/`*Controller`, `MonoBehaviour`의 `Awake/Start/Update`,
     UI 핸들러(`OnBtn*Click`), 이벤트(`On*`).
   - 타입 전체 시그니처는 `read_reference_type(type)`, 특정 메서드 로직(Mono)은 `read_reference_type(type, member)`.
4. **프로젝트** — `generate_melon_mod_project(game_path, mod_name, output_dir)`로 `.csproj`와 `Core.cs`를 만든다.
   참조 경로·TargetFramework·`MelonGame` 값은 게임 폴더에서 읽어 채워진다. 설명: [references/project-setup.md](references/project-setup.md)
5. **1차 패치 시도 → 필요 시 2차 람다·클로저 에스컬레이션** — 먼저 일반 메서드에 대해 `generate_harmony_patch(type, method)`로 깔끔한 패치를 시도한다.
   패턴과 함정: [references/harmony-patterns.md](references/harmony-patterns.md)
   - Il2Cpp라면 반드시 [references/il2cpp-interop.md](references/il2cpp-interop.md)를 읽는다 (캐스팅, 컬렉션, 델리게이트, 컴포넌트 주입).
   - **에스컬레이션 규칙 (중요)**: 일반 메서드 패치로 원하는 지점이 안 잡히거나(코루틴/async 본문, 버튼·DOTween·UniTask·LINQ 콜백 람다, 로컬 함수, ICF 공유 주소 등), `read_reference_type`/`generate_harmony_patch`가 `[람다·클로저 에스컬레이션 힌트]`를 표시해 람다/클로저 후킹이 답이라고 판단되면:
     1. 먼저 사용자에게 **"일반 메서드 패치만으로는 원하는 지점이 안 잡혀서 람다/클로저/코루틴 후킹이 답입니다. `inspect_closures`로 분석해서 람다 패치로 진행하겠습니다."**라고 안내한다.
     2. `inspect_closures(type, method)`를 호출해 Mono/Il2Cpp 람다·동작 요약(IL/ISIL)·캡처 필드·ICF·실제 Interop 개명 이름(`Method_Internal_..._0`)을 확인한다.
     3. 확인한 람다·클로저·`MoveNext` 이름을 `generate_harmony_patch(type, method)`에 그대로 넘겨 전용 패치 코드(Mono `TargetMethod` + 업데이트 내성 동적 폴백 / Il2Cpp 개명 이름·ICF 가드·`MoveNext` `__state` / Il2Cpp 미노출 시 `NativeHook`)를 생성한다.
6. **빌드** — 모드 프로젝트 폴더에서 `dotnet build -c Release`. 모르는 타입 오류가 나면 `search_reference`로
   네임스페이스를 찾아 `using`을 고친다.
7. **배포/검증** — 게임 `Mods` 폴더 복사(`-p:CopyToMods=true`)나 게임 실행은 **사용자 확인 후** 한다.
   로드 여부는 `<게임>/MelonLoader/Latest.log`에서 모드 이름과 예외를 확인한다.

## 규칙

- 레퍼런스에 없는 클래스·메서드 이름을 지어내지 않는다. 쓰기 전에 `search_reference`로 확인한다.
- Il2Cpp 덤프의 네임스페이스(`Il2Cpp`, `Il2CppAssets.*` 등)와 타입 이름은 레퍼런스에 나온 그대로 쓴다.
- 게임 파일(`*_Data`, `GameAssembly.dll` 등)은 수정하지 않는다. 모드는 `Mods` 폴더의 DLL로만 배포한다.
- 디컴파일한 게임 코드를 모드 소스에 통째로 복사해 배포하지 않는다. 필요한 부분만 패치로 바꾼다.
