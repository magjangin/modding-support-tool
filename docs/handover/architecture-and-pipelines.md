# 설계 의도(Rationale) 및 핵심 파이프라인

## 1. 코드에 안 드러나는 설계 의도

- **기본 덤프는 Il2CppInterop 이름 그대로 둔다**: 모드 코드·`generate_harmony_patch`가 `Il2Cpp…` 이름을 쓰기 때문. `DummyDll`(원래 이름)로 기본 덤프를 바꾸지 않는다.
- **주소 정보는 필요할 때만 조회한다(`closures` / `inspect_closures`)**: 전체 덤프에 RVA를 붙이면 공용 코드 ICF 경고가 수천 줄 생긴다(예: STARTRAIL 빈 생성자 `0x449260` ×1398).
- **ISIL 본문 분석은 기본 덤프에 병합하지 않고 독립 서브도구(`dump-isil`, `isil`, `search-isil`)로 분리한다**: C# 모드 코드 생성과 섞으면 노이즈가 심해지지만, `muse dash test` 사례처럼 게임 로직(조건문, 분기, 필드 대입)을 빠르게 판독할 때는 Cpp2IL ISIL 덤프를 검색하는 것이 가장 빠르다. 메서드 본문과 함께 `cpp2il_out` 필드 오프셋(`@0x28 invokeType` 등)을 한 화면에 띄워 ISIL 내 `[rbx+0x28]` 참조를 즉시 해독할 수 있게 했다.
- **ICF 경고가 필요한 이유**: Il2CppInterop의 Harmony 패치는 네이티브 함수 주소에 디투어를 걸어서, 같은 기계어를 공유하는 메서드가 모두 패치된다. 공유 20곳 이상은 "공용 코드"로 묶고 상대를 나열하지 않는다.
- **ICF 색인 vs 타입 상세 로딩 분리**: ICF 색인은 `System.Reflection.Metadata`로 전 어셈블리를 병렬로 읽는다(ICF는 `GameAssembly.dll` 전체 범위라 `mscorlib`·`UnityEngine`과도 겹침). 타입 상세는 `MetadataLoadContext`로 읽는다.
- **DummyDll 로드 방식**: `MetadataLoadContext` + 단순 이름 리졸버로 연다. 더미 `mscorlib` 공개 키 토큰이 비어 있어 `PathAssemblyResolver`가 거부하고, 런타임 로드는 명시적 인터페이스 구현 정보가 빠져 상태 머신 타입이 로드 거부된다.
- **Interop 이름은 토큰으로 확정한다**: Il2CppInterop은 각 타입의 정적 생성자(`.cctor`)에서 `NativeMethodInfoPtr_X = IL2CPP.GetIl2CppMethodByToken(classPtr, 원래토큰)`을 만든다. 더미 메서드의 `[Token]` 값으로 같은 게임의 `MelonLoader/Il2CppAssemblies`를 찾으면 정확한 이름이 나온다(`InteropTokenMap`). 규칙 추정으로는 로컬 함수 이름을 맞출 수 없다.
- **이름 확인 우선순위**:
  1. `Il2CppAssemblies` 토큰 매핑
  2. 같은 게임(`reference.json`의 `GameRoot` 일치) 레퍼런스 덤프
  3. 규칙 추정
  - 다른 게임 덤프로 확인하면 틀린 "없음"이 나오므로 쓰지 않는다.
- **asmdef 분리 게임**: `PLATiNA LAB`, `Transiruby`처럼 `asmdef`로 나뉜 게임은 `Assembly-CSharp.dll`이 없고, Interop 파일 이름에 `Il2Cpp` 접두사가 붙는다(`Alchemy.dll` → `Il2CppAlchemy.dll`).
- **범위 밖(Out of Scope)**: Unreal(`UE4SS`), 네이티브 완전 디컴파일. Cpp2IL ISIL 이상으로 완벽한 C 의사코드가 필요한 경우는 REA Ghidra/IDA 몫이다.

## 2. 핵심 진입점과 파이프라인

GUI(Avalonia) + CLI + MCP 서버가 모두 동일한 구현(`Agent/ModdingToolkit.cs`)을 사용한다.

- **덤프 파이프라인**:
  - `Services/DumpService.RunDumpAsync` → Mono(`ilspycmd`) / Il2Cpp(`Core/BuiltinSignatureDumper`) → `Core/Reference/ReferenceIndex`(Roslyn 색인).
- **조회 진입점**:
  - `ModdingToolkit.Search` / `ReadType` / `HarmonyPatch` / `Closures` / `InspectIsil` / `SearchIsil` ← CLI `Cli/CliRunner.cs`, MCP `Agent/Mcp/McpTools.cs`.
- **`closures` 파이프라인**:
  - `ModdingToolkit.Closures` → `ClosureInspector.FindDummyDirectory` → `ClosureInspector.Use`(폴더별 캐시) → `Inspect`(타입 찾기 → ICF 색인 → `ReportWriter`).
  - **람다 부모 메서드 찾기 규칙**: `<X>b__N_M`, `<X>d__N`, `<X>g__Name|N_M`, 중첩 `<<X>g__…>b__…` → `X`.
  - **Interop 이름 해석**: `InteropTokenMap`(`Il2CppAssemblies` `.cctor` IL에서 토큰 → `NativeMethodInfoPtr_` 필드 → 그 필드를 읽는 메서드). 없을 때만 규칙 추정(식별자 밖 문자 `< >` → `_`, 네임스페이스 앞에 `Il2Cpp`).
- **`isil` 파이프라인**:
  - `ModdingToolkit.DumpIsilAsync` / `InspectIsil` / `SearchIsil` → `Core/Isil/IsilLocator` → `IsilDumper`(Cpp2IL 프로세스 호출, 종료 코드로 성공 판정) / `IsilInspector`(`IsilFileIndex` 파일 색인 + `ClosureInspector.GetFieldOffsets` 필드 오프셋 결합, 결과는 `IsilReport(Text, IsError)`).
  - **검색 구현**: `IsilFileIndex.Files`(우선순위: `Assembly-CSharp` → `firstpass` → 루트 → 기타 → `UnityEngine*`·`mscorlib`) → `Partitioner` + PLINQ `AsOrdered().Take(limit+1)` → `IsilTextMatcher`(ASCII 검색어는 UTF-8 바이트에서 바로 비교, 맞는 파일만 디코딩).
  - **ISIL 폴더 생략 시 폴백 순서**: 마지막 `dump-isil` 결과 → `reference.json`의 `GameRoot` → 레퍼런스 폴더 → 작업 폴더.
- **MCP 비동기 디스패치**:
  - `McpServer.RunAsync`가 줄마다 `Task.Run(HandleLineAsync)`로 실행한다 — 처리기가 동기라 직접 호출하면 읽기 루프가 막힌다.
