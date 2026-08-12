# 05 · Hotfix 热补丁

> 用 Lua 在运行时替换已注入 C# 方法的实现；未打补丁时接近原生性能。

## 总体流程

```mermaid
flowchart LR
    Tag["Hotfix 类型白名单"]
    Inject["Editor/Hotfix.cs<br/>或 XLuaHotfixInject.exe"]
    Cecil["Mono.Cecil IL 注入"]
    Asm["目标程序集<br/>方法入口跳板"]
    Flag["HotfixDelegateBridge<br/>flag 表"]
    LuaHF["xlua.hotfix(cs, method, func)"]
    Bridge["DelegateBridge<br/>会话式调用"]

    Tag --> Inject
    Inject --> Cecil
    Cecil --> Asm
    Asm -->|有补丁| Flag
    Flag --> Bridge
    LuaHF --> Flag
    Bridge --> LuaHF
```

## 组件位置

| 组件 | 路径 |
|------|------|
| Unity 注入 | `Assets/XLua/Src/Editor/Hotfix.cs` |
| 运行时桥 | `DelegateBridge` / `HotfixDelegateBridge` |
| CLI 注入 | `Tools/XLuaHotfixInject.exe`（源：`General/Src/XLuaHotfixInject.cs`） |
| 文档 | `Assets/XLua/Doc/hotfix.md` |
| 示例 | `Examples/08_Hotfix`、`14_HotfixAsyncAwait` |

## 可补丁成员

```mermaid
mindmap
  root((Hotfix 可替换))
    构造函数
    析构函数
    成员函数
    静态函数
    泛化函数
    操作符重载
    成员属性
    静态属性
    事件
```

## 注入与调用时序

```mermaid
sequenceDiagram
    participant Build as 构建/注入阶段
    participant Cecil as Mono.Cecil
    participant ASM as 程序集方法
    participant RT as 运行时
    participant Flag as hotfix flag
    participant Lua as Lua 补丁函数

    Build->>Cecil: 扫描 [Hotfix] 类型
    Cecil->>ASM: 方法入口插入跳板
    Note over ASM: 未开补丁 ≈ 原逻辑

    RT->>Flag: 检查 idx
    alt 有补丁
        Flag->>Lua: DelegateBridge 转发
        Lua-->>ASM: 返回结果
    else 无补丁
        ASM->>ASM: 执行原 C# 体
    end
```

## 配置方式

与其他配置相同，支持标签 / 静态列表 / 动态列表：

```csharp
[Hotfix]
public class MyClass { }

// 或列表
[Hotfix]
public static List<Type> hotfix_list = new List<Type> { typeof(MyClass) };
```

注意：若类型在 `Assembly-CSharp.dll` **之外**，Hotfix 配置必须放在 **Editor** 目录。

## 运行时 API 关系

```mermaid
flowchart TB
    Lua["xlua.hotfix(...)"]
    HDB["HotfixDelegateBridge.Set/Get"]
    Flag["xlua_set/get_hotfix_flag"]
    DB["DelegateBridge<br/>InvokeSession* / InParam / OutParam"]

    Lua --> HDB
    HDB --> Flag
    HDB --> DB
    DB --> LuaBody["用户 Lua 函数体"]
```

`DelegateBridge` 提供会话式 API（便于生成代码与泛型场景）：

- `InvokeSessionStart` / `Invoke` / `InvokeSessionEnd`
- `InParam` / `InParams` / `OutParam`

## 设计特性

```mermaid
flowchart LR
    A["侵入性小"] --> A1["老项目可不改业务代码"]
    B["运行时影响小"] --> B1["无补丁 ≈ 原程序"]
    C["出问题再补"] --> C1["仅问题路径走 Lua"]
```

## 与生成代码、宏的关系

```mermaid
flowchart TB
    HE["HOTFIX_ENABLE 宏"]
    HE --> Inject["启用注入逻辑"]
    HE --> Lock["LuaEnv 线程锁路径"]
    Gen["可选：先生成再注入"]
    Gen --> InjExe["XLuaHotfixInject"]
    Inject --> Unity["Unity 构建回调注入"]
```

## 上一篇 / 下一篇

← [04 · 代码生成管线](04-代码生成管线.md) · → [06 · Native 与构建](06-Native与构建.md)
