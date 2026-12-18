[한국어](../../../../agent/skills/melonloader-mod-reference/references/il2cpp-interop.md) · [English](../../../../agent-en/skills/melonloader-mod-reference/references/il2cpp-interop.md) · [日本語](../../../../agent-ja/skills/melonloader-mod-reference/references/il2cpp-interop.md) · [简体中文](../../../../agent-zh-CN/skills/melonloader-mod-reference/references/il2cpp-interop.md)

> 本文档为韩语原版的翻译。

# Il2Cpp 游戏模组编写笔记 (MelonLoader 0.6+ / Il2CppInterop)

Il2Cpp 游戏的 C# 代码已编译为原生代码（`GameAssembly.dll`）。MelonLoader 在首次启动时会在
`MelonLoader/Il2CppAssemblies` 中生成**代理（虚拟）程序集**，模组通过这些代理来操作原生对象。
因此本工具的 Il2Cpp 参考资料**只有签名而没有方法体**。如需查看逻辑，需要借助 Cpp2IL/Ghidra 等工具。

## 命名规则

- MelonLoader 0.6+ 会在游戏命名空间前加上 `Il2Cpp`。原本没有命名空间的类型会进入 `Il2Cpp` 命名空间。
  例：原 `Assets.Scripts.UI.PnlMain` → `Il2CppAssets.Scripts.UI.PnlMain`，原全局 `GameManager` → `Il2Cpp.GameManager`
- BCL 对应类型为 `Il2CppSystem.*`（例：`Il2CppSystem.Collections.Generic.List<T>`、`Il2CppSystem.Object`）
- `UnityEngine.*` 名称保持不变（`UnityEngine.GameObject`）。
- **严格使用参考资料中出现的名称。** 转储会为像 `System`/`Il2CppSystem` 这样重名的类型加上命名空间限定。

## 类型转换

```csharp
using Il2CppInterop.Runtime.InteropTypes;   // Il2CppObjectBase

// C# 的 as / is / (T) 强转不理解代理类型继承关系 → 使用 TryCast / Cast
var enemy = component.TryCast<Il2Cpp.Enemy>();   // 失败返回 null
if (enemy != null) { /* ... */ }
var boss = obj.Cast<Il2Cpp.Boss>();             // 失败抛出异常
```

## 字符串与集合

- `string` 参数与返回值会自动转换。
- `Il2CppSystem.Collections.Generic.List<T>` / `Dictionary<K,V>` 使用 `Count`、索引器、`Add`、`ContainsKey`。
  无法直接使用 `System.Linq`，请用 `for` 循环遍历。

```csharp
var notes = chart.notes;                       // Il2CppSystem.Collections.Generic.List<NoteData>
for (int i = 0; i < notes.Count; i++)
{
    var note = notes[i];
}
```

- 数组会表现为 `Il2CppReferenceArray<T>`（引用类型）/ `Il2CppStructArray<T>`（值类型）等，使用 `Length` 与索引器。

## 委托与事件

```csharp
using Il2CppInterop.Runtime;   // DelegateSupport

// 托管委托 → Il2Cpp 委托
button.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityEngine.Events.UnityAction>(new System.Action(OnClick)));
// 多数情况下也可以直接从 System.Action 隐式转换：
button.onClick.AddListener((System.Action)OnClick);
```

## 挂载自定义 MonoBehaviour

```csharp
using System;
using MelonLoader;
using UnityEngine;

[RegisterTypeInIl2Cpp]                       // 由 MelonLoader 注册到 Il2Cpp 域（或使用 ClassInjector.RegisterTypeInIl2Cpp<T>()）
public class ScoreOverlay : MonoBehaviour
{
    public ScoreOverlay(IntPtr ptr) : base(ptr) { }   // Il2Cpp 实例化对象时使用的构造函数（必需）

    private void Update() { }
}

// 用法
var go = new GameObject("ScoreOverlay");
UnityEngine.Object.DontDestroyOnLoad(go);
go.AddComponent<ScoreOverlay>();
```

- 注入类的字段在 Il2Cpp 侧不可见（不会显示在 Inspector 中，也不会被序列化），仅可在托管代码中使用。

## 协程

```csharp
using System.Collections;
MelonCoroutines.Start(Blink());

private IEnumerator Blink()
{
    yield return new WaitForSeconds(1f);   // UnityEngine.WaitForSeconds
}
```

## 查找对象

```csharp
var manager = UnityEngine.Object.FindObjectOfType<Il2Cpp.GameManager>();
var all = Resources.FindObjectsOfTypeAll<Il2Cpp.Enemy>();
var go = GameObject.Find("Canvas/PnlMain");
```

- 如果存在单例（`Instance` 静态属性），开销最低 → `search_reference "Instance" --kind property`。

## 注意事项

- Il2Cpp 对象由原生 GC 管理。长期持有的托管引用在切换场景后应检查是否已被销毁（`== null`）。
- 不要在 `Update` 这类每帧调用的地方反复调用 `FindObjectOfType`（在场景加载时查找一次并缓存）。
- 若游戏仅使用新版 Input System，`UnityEngine.Input.GetKeyDown` 可能无效 → 在参考资料中确认是否使用了 `InputSystem`。
