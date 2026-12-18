[한국어](../../../../agent/skills/melonloader-mod-reference/references/il2cpp-interop.md) · [English](../../../../agent-en/skills/melonloader-mod-reference/references/il2cpp-interop.md) · [日本語](../../../../agent-ja/skills/melonloader-mod-reference/references/il2cpp-interop.md) · [简体中文](../../../../agent-zh-CN/skills/melonloader-mod-reference/references/il2cpp-interop.md)

> This is a translation of the Korean document.

# Il2Cpp Game Modding Notes (MelonLoader 0.6+ / Il2CppInterop)

In Il2Cpp games, C# code is compiled to native (`GameAssembly.dll`). On first launch, MelonLoader generates
**proxy (dummy) assemblies** in `MelonLoader/Il2CppAssemblies`, and mods interact with native objects through these proxies.
Therefore, this tool's Il2Cpp reference has **signatures only and no method bodies**. If you need to inspect logic, use tools like Cpp2IL/Ghidra.

## Naming Rules

- MelonLoader 0.6+ prepends `Il2Cpp` to game namespaces. Types that had no namespace go into the `Il2Cpp` namespace.
  Example: original `Assets.Scripts.UI.PnlMain` → `Il2CppAssets.Scripts.UI.PnlMain`; original global `GameManager` → `Il2Cpp.GameManager`
- BCL equivalents live in `Il2CppSystem.*` (e.g., `Il2CppSystem.Collections.Generic.List<T>`, `Il2CppSystem.Object`).
- `UnityEngine.*` names stay unchanged (`UnityEngine.GameObject`).
- **Use the exact names shown in the reference.** The dump qualifies colliding names like `System`/`Il2CppSystem`.

## Casting

```csharp
using Il2CppInterop.Runtime.InteropTypes;   // Il2CppObjectBase

// C# as / is / (T) casts do not understand the proxy type hierarchy → TryCast / Cast
var enemy = component.TryCast<Il2Cpp.Enemy>();   // null on failure
if (enemy != null) { /* ... */ }
var boss = obj.Cast<Il2Cpp.Boss>();             // throws on failure
```

## Strings & Collections

- `string` parameters and return values are converted automatically.
- `Il2CppSystem.Collections.Generic.List<T>` / `Dictionary<K,V>` use `Count`, indexers, `Add`, and `ContainsKey`.
  `System.Linq` does not work directly, so iterate with a `for` loop.

```csharp
var notes = chart.notes;                       // Il2CppSystem.Collections.Generic.List<NoteData>
for (int i = 0; i < notes.Count; i++)
{
    var note = notes[i];
}
```

- Arrays appear as `Il2CppReferenceArray<T>` (reference types) / `Il2CppStructArray<T>` (value types), etc. Use `Length` and indexers.

## Delegates & Events

```csharp
using Il2CppInterop.Runtime;   // DelegateSupport

// Managed delegate → Il2Cpp delegate
button.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityEngine.Events.UnityAction>(new System.Action(OnClick)));
// Often implicit conversion from System.Action also works:
button.onClick.AddListener((System.Action)OnClick);
```

## Attaching a Custom MonoBehaviour

```csharp
using System;
using MelonLoader;
using UnityEngine;

[RegisterTypeInIl2Cpp]                       // Registers with Il2Cpp domain via MelonLoader (or ClassInjector.RegisterTypeInIl2Cpp<T>())
public class ScoreOverlay : MonoBehaviour
{
    public ScoreOverlay(IntPtr ptr) : base(ptr) { }   // Required constructor when Il2Cpp instantiates the object

    private void Update() { }
}

// Usage
var go = new GameObject("ScoreOverlay");
UnityEngine.Object.DontDestroyOnLoad(go);
go.AddComponent<ScoreOverlay>();
```

- Fields on injected classes are invisible on the Il2Cpp side (not shown in inspector or serialized); use them only in managed code.

## Coroutines

```csharp
using System.Collections;
MelonCoroutines.Start(Blink());

private IEnumerator Blink()
{
    yield return new WaitForSeconds(1f);   // UnityEngine.WaitForSeconds
}
```

## Finding Objects

```csharp
var manager = UnityEngine.Object.FindObjectOfType<Il2Cpp.GameManager>();
var all = Resources.FindObjectsOfTypeAll<Il2Cpp.Enemy>();
var go = GameObject.Find("Canvas/PnlMain");
```

- If a singleton (`Instance` static property) exists, it is the cheapest → `search_reference "Instance" --kind property`.

## Caveats

- Il2Cpp objects are managed by the native GC. For long-lived managed references, check whether they were destroyed (`== null`) after scene transitions.
- Never call `FindObjectOfType` repeatedly in per-frame methods like `Update` (find once on scene load and cache).
- If the game only uses the new Input System, `UnityEngine.Input.GetKeyDown` may not work → check the reference for `InputSystem` usage.
