# 시도했다가 버린 것 (Dead Ends), 교훈 및 개선 이력

중복 삽질 방지 및 최적화 맥락 보존용 기록이다.

## 1. 실패한 접근법과 수정된 오해 (Dead Ends)

- **전체 덤프에 RVA·필드 오프셋·ICF 주석 붙이기** (`experiment/dummydll-offsets`, 커밋 `9703453`, 삭제됨):
  - 공용 코드 경고 소음, 원래 이름이라 Interop 이름과 안 맞음 → `closures`로 대체.
- **`MetadataLoadContext`로 메서드마다 속성 읽어 ICF 색인**:
  - STARTRAIL 93개 DLL에서 15.8초 소요 → `System.Reflection.Metadata` 병렬 읽기로 0.6초 단축.
- **기본 C# 스켈레톤 코드에 ISIL 병합 시도**:
  - 기본 덤프는 모드 빌드용이므로 본문이 들어가면 컴파일 불가/노이즈 발생 → 독립된 `isil` / `search-isil` 도구로 분리하여 로직 파악 속도 극대화(`muse dash test` 방식).
- **"로컬 함수는 Interop에 없다"는 판단 (틀렸음)**:
  - `_g__` 문자열이 0건이라 없다고 봤지만, 실제로는 이름에 `|`가 있어 Il2CppInterop이 난독화된 이름으로 보고 `Method_Internal_Static_Void_Int32_PDM_0`처럼 **시그니처 기반 이름으로 바꾼 것**이었다.
  - `_PDM`·끝 번호는 생성 시점 분석에 달려 있어 규칙으로 못 맞춘다 → 토큰 매핑(`InteropTokenMap`)으로 해결.
  - 2026-11-09 11개 게임(`Muse Dash`, `PLATiNA LAB`, `STARTRAIL`, `STARGAZER`, `Transiruby`, `KAMITSUBAKI`, `TurretGirls`, `Food Wagon`, `O2Jam`, `Yasha`, `MiSide`)에서 로컬 함수 968개 전부 이름 확인, 없음 0.
- **로컬 함수 이름 규칙 추정**:
  - 위 이유로 거의 항상 틀린다. `Il2CppAssemblies` 없이 조회하면 `⚠ 추정` 경고를 붙인다.
- **람다(`<X>b__N`) 규칙 추정 및 출력 범위 관찰**:
  - 람다(`<X>b__N`)는 규칙 추정이 거의 맞는다: 같은 11개 게임 람다 16,593개 중 16,590개 일치.
  - 다른 3개는 같은 타입 안 이름 충돌로 Il2CppInterop이 시그니처를 덧붙인 경우(`_GetValue_b__5_0_Private_Void_IValue_0`).
  - 람다는 `<>c`·`<>c__DisplayClass` 말고 소유 타입에 직접 생기는 것(`this`만 캡처)도 약 18%라 출력 범위를 두 가지로 줄이지 않는다. 람다 조회가 실제 모딩에서 얼마나 쓸모 있는지는 아직 판단 전.
- **ISIL 검색을 `Parallel.ForEach` + `ConcurrentBag` + `state.Stop()`으로 limit에서 끊기** (2026-11-15 교체):
  - 먼저 끝난 스레드 순으로 잘려 같은 검색어도 실행마다 결과가 달랐다(`search-isil call --limit 200` 출력 크기 `30,501 ↔ 26,054`). "총 N건"도 실제 총수가 아니었다 → PLINQ `AsOrdered` + `Take(limit+1)`.
- **ISIL 타입 파일을 찾을 때마다 폴더 전체 재귀 탐색** (최대 4회, 1만 5천 파일):
  - 한 번 만든 `IsilFileIndex` 재사용으로 해결.
  - 단 CLI는 매번 새 프로세스라 색인 비용이 커서, 단순 이름은 `Assembly-CSharp` 하위만 먼저 본다(이걸 빼면 `isil StageBattleComponent`가 약 0.25→0.4초로 느려졌다).
- **MCP 도구 처리기를 읽기 루프에서 직접 await**:
  - 주석은 "동시에 처리한다"였지만 처리기가 `Task.FromResult(동기 호출)`이라 실제로는 직렬로 동작했다. 긴 `search_isil`·`inspect_closures` 동안 `ping`·`notifications/cancelled`를 못 받았다 → `Task.Run`.
- **`IsilLocator`가 `Assembly-CSharp` 폴더만 보고 ISIL로 판정**:
  - C# 레퍼런스 덤프 폴더(`Decompiled/Assembly-CSharp/*.cs`)를 ISIL로 오인해 엉뚱한 "타입 없음"을 냈다 → 그 안에 `.txt`가 있어야 ISIL로 판정.
- **`IsilDumper`가 출력 폴더만 보고 성공 판정**:
  - Cpp2IL이 실패해도 예전 덤프가 남아 있으면 성공으로 보고했다 → 종료 코드 먼저 확인.
- **`ClosureInspector` 단일 인스턴스 캐시 교체 병목**:
  - 여러 더미 디렉터리(`DummyDll` / `cpp2il_out` / `IsilDump` 필드 오프셋 등)를 교대로 호출할 때마다 캐시가 파괴·재생성되어 메타데이터를 다시 읽는 병목이 있었다 → `ConcurrentDictionary` 기반 Multi-Cache로 개선.
- **ISIL 검색 시 `StringReader.ReadLine` GC 할당 병목**:
  - 수십만 줄의 텍스트를 읽을 때 매 줄마다 문자열 인스턴스가 힙에 할당되어 GC 일시정지가 발생했다 → `text.AsSpan().EnumerateLines()`와 `Span` 비교를 적용하여 매칭되지 않는 99.9% 줄에 대해 힙 할당 0(Zero-Allocation) 달성.
- **덤프가 이벤트를 모두 `public event`로 적던 것 (v0.1.11)**:
  - 비공개·정적 이벤트도 공개 이벤트로 보여, 그대로 쓰면 컴파일이 안 되거나 인스턴스에서 찾게 됐다 → `DescribeEvent`가 `add` 접근자의 접근 수준과 `static`을 적는다.
- **`closures`의 "같은 주소" 목록 순서가 실행마다 바뀌던 것 (v0.1.11)**:
  - 병렬로 모은 순서를 그대로 내보냈다 → 파일 경로로 정렬하고 `Assembly-CSharp`을 먼저 둔다(`ClosureInspector.AddressIndex.cs`).
- **네임스페이스가 있는 람다·코루틴의 ISIL을 못 찾던 것 (v0.1.12)**:
  - Cpp2IL은 `Game/Play/Guide_NestedType___c.txt`처럼 네임스페이스는 폴더로, 중첩은 `_NestedType_`으로 적는데 모든 점을 `_NestedType_`으로 바꿔 찾았다. `closures`의 ISIL 요약이 네임스페이스 없는 타입에서만 나왔고, `isil Ns.Outer.Bar`는 이름 끝이 같은 `Scrollbar`를 보여 줬다 → 네임스페이스가 끝날 수 있는 자리마다 폴더와 파일 이름을 함께 맞춰 본다(`FindNamespacedNestedTypeFile`).
- **`ClosureInspector.Use` 동시 호출 및 캐시 교체 시 조기 `Dispose` (v0.1.13)**:
  - 병렬 MCP 요청(`Task.Run`)이 같은 게임 폴더로 들어올 때 `MetadataLoadContext`·내부 `Dictionary`가 비동기 충돌하거나, 폴더 타임스탬프 변경 시 다른 스레드가 쓰는 인스턴스를 즉시 `Dispose()`할 수 있었다 → 참조 카운팅 `CacheEntry`와 폴더별 `OpLock`으로 직렬화·지연 해제.
  - 같은 버전에서 `McpServer` 비객체 `arguments` `-32602` 거절, `HarmonyPatchGenerator` Il2Cpp 클로저 `.ctor`의 `MethodType.Constructor` 표기, `IsilLocator`의 `asmdef` 네임스페이스 하위 `.txt` 깊이 제한 탐색, `IsilInspector.Search` 네임스페이스 포함 `type_filter`, `AgentInstaller.RunProcessAsync` 종료 후 `WaitForExit(3000)`·고유 임시 파일명, `MainViewModel` `ReplaceCts` 취소 전용 교체 및 `MainViewModel`/`.Operations`/`.Log` 분할을 반영했다.

## 2. 기능·배포 개선 사항

- **MelonLoader 최신 버전 및 Unity 6 / 다양한 Cpp2IL 경로 대응(업데이트 내성)**:
  - `MelonLoader/Dependencies/Cpp2IL/Cpp2IL.exe`, `Dependencies/Cpp2IL/cpp2il_out`, Unity 6의 `data.unity3d`, `UnityCrashHandler64.exe` 등 감지 패턴 확장.
- **제네릭 제약 조건(`where T : class, new()`, 상속 제약) 복원**:
  - 기존 스켈레톤 덤프에서 누락되던 타입 및 메서드의 제네릭 제약조건을 `GenericParameterAttributes` 및 `GetGenericParameterConstraints` 리플렉션 분석으로 완벽 복원하여, 모드 컴파일 시 타입 불일치 오류를 사전 차단.
- **ISIL 다중 키워드(AND) 검색 지원**:
  - `search-isil` 검색 시 공백으로 구분된 여러 단어(예: `call StageBattleComponent`)에 대해 가장 희귀한 핵심 단어로 1차 바이트 필터링 후 라인 단위 전체 토큰 AND 매칭을 수행하도록 개선.
- **GUI Cpp2IL ISIL 덤프 연동**:
  - CLI/MCP에만 있던 ISIL 덤프 트리거를 GUI의 실행 제어 영역에 버튼으로 정식 탑재하여 원클릭 ISIL 디스어셈블리 덤프 지원.
- **모르는 인자를 무시하지 말 것 (v0.1.9)**: `reference_dir`를 `referenceDir`로 적으면 예전에는 조용히 무시하고 마지막 덤프 폴더를 검색해, 다른 게임의 시그니처를 답할 수 있었다. `McpTool.FindArgumentError`가 정의에 없는 이름과 `enum`에 없는 값을 실행 전에 거절한다.
- **`publish.bat` 락 회피 배포**:
  - 백그라운드 MCP 프로세스가 활성 상태일 때도 `move /y`와 `ModdingSupportTool.old.exe` 교체 기법으로 에디터 재시작 없이 무중단 배포 지원.
