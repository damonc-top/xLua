# xLua 项目知识图谱

> 基于仓库源码扫描与核心模块阅读构建（不依赖 `afeng-learn/` 笔记）。
> 涵盖运行时核心、代码生成、Hotfix、Native 构建、桌面工具链、测试、文档。

---

## 1. 总览

**xLua**：腾讯开源的 Unity / .Net / Mono 下 C#↔Lua 双向绑定库。核心特性：
- 运行时把 C# 实现替换成 Lua 实现（Hotfix）
- struct/enum 在 Lua 与 C# 间传递无 C# GC Alloc
- 编辑器下无需生成代码、开发即可运行（反射 + Emit 兜底）

### 1.1 分层结构

```
┌──────────────────────────────────────────────────────────────────┐
│  Assets/XLua/Src          运行时 C# 桥接层 (IL/PInvoke)         │
│  Assets/XLua/Src/Editor   代码生成 + Hotfix 注入 (Editor)       │
│  Assets/XLua/Resources    内置 Lua 脚本 (util.lua)              │
│  Assets/XLua/Examples     示例 (01 ~ 14)                        │
│  Assets/XLua/Doc          中文/英文文档                         │
│  Assets/XLua/Tutorial     教程配套代码                          │
│  General/                 桌面 .Net 工具源码 + Cecil            │
│  build/                   多平台 Lua 5.3 / 5.4 / LuaJIT 源     │
│  Tools/                   预编译工具 (Generate / HotfixInject) │
│  Test/                    单元测试 (LuaTestObj)                 │
│  WebGLPlugins/            WebGL 平台 Native 源                  │
└──────────────────────────────────────────────────────────────────┘
```

### 1.2 顶层目录

| 路径 | 作用 |
|---|---|
| `Assets/XLua/Src` | 运行时核心（C# 桥接） |
| `Assets/XLua/Src/Editor` | 代码生成器与 Hotfix 注入（仅 Editor） |
| `Assets/XLua/Resources/xlua` | 内置 Lua util 脚本 |
| `Assets/XLua/Resources/perf` | 性能分析工具 Lua 脚本 |
| `Assets/XLua/Resources/tdr` | tdr（Lua 数据描述）相关资源 |
| `Assets/XLua/Examples` | 01 ~ 14 示例工程 |
| `Assets/XLua/Tutorial` | 教程代码 |
| `Assets/XLua/Doc` | 中英文文档 |
| `Assets/XLua/Editor` | Editor 端配置入口（ExampleConfig 等） |
| `Assets/XLua/CHANGELOG.txt` | 版本变更日志 |
| `General/Src` + `General/Lib` | 桌面 .Net 工具源码 + Mono.Cecil |
| `build/` | 多 Lua 版本源码、xlua.c、平台构建脚本 |
| `Tools/` | Windows 预编译工具 exe + xlua.dll / libxlua.so |
| `Test/UnitTest` + `Test/PrefTest` | 单元测试 |
| `WebGLPlugins/` | WebGL 平台 xlua C 源 |

---

## 2. 运行时核心（`Assets/XLua/Src`）

### 2.1 入口与生命周期

| 类 | 职责 | 关键依赖 |
|---|---|---|
| `LuaEnv` | Lua 虚拟机生命周期；DoString / AddSearcher / AddBuildin / Global | `LuaDLL.Lua`、`ObjectTranslator`、`TemplateEngine.LuaTemplate`、`StaticLuaCallbacks`、`InternalGlobals` |
| `LuaBase` | 所有 Lua 对象 C# 包装基类，引用计数 + Dispose | `LuaEnv.translator`、`LuaAPI.lua_getref` |
| `LuaTable` / `LuaFunction` | Table / Function 的 C# 包装 | 继承 `LuaBase` |
| `ObjectTranslator` | **核心枢纽**：C# Object ↔ Lua Value 互转、metatable 注册、延迟加载、类型缓存、反射 fallback、IL2CPP 适配 | `ObjectPool`、`MethodWrapsCache`、`ObjectCheckers`、`ObjectCasters`、`CodeEmit`、`Utils` |

#### LuaEnv 构造关键步骤

1. 校验 lib 版本（`xlua_get_lib_version == 105`）。
2. `luaL_newstate` 创建 Lua 状态。
3. `luaopen_xlua` + `luaopen_i64lib` 注册扩展。
4. 创建 `ObjectTranslator`；注册 Function/Array/Delegate/EnumerablePairs metatable。
5. 注册 `panic`、`print`、TemplateEngine、searcher（builtin/custom/resource/streaming）。
6. `DoString(init_xlua, "Init")` 跑初始化脚本。
7. 注册 `socket.core`、`socket`、`CS` builtin。
8. 在 Registry 上挂载 `LuaIndexsFieldName` / `LuaNewIndexsFieldName` / `LuaClassIndexsFieldName` / `LuaClassNewIndexsFieldName`（元分发表）。
9. 保存主线程、CS 命名空间、`_G` 表。

### 2.2 类型系统 / 桥接机制

```
LuaBase (抽象)
 ├── LuaTable
 ├── LuaFunction
 └── DelegateBridgeBase
      ├── DelegateBridge (生成代码)
      ├── GenericDelegateBridge
      └── HotfixDelegateBridge
```

- **`DelegateBridge` / `GenericDelegateBridge`**：生成代码里的 Lua→C# 委托桥；`HotfixDelegateBridge` 用于热补丁场景。
- **`MethodWarpsCache`**：按签名缓存方法包装，存储 `OverloadMethodWrap`，加速 overload 匹配。
- **`ObjectCheckers` / `ObjectCasters`**：栈值检查/转换器注册表。
- **`CopyByValue`**：struct 零 GC 拷贝辅助。
- **`RawObject`**：Lua number → boxing int 透传（C# 参数为 object 时）。
- **`SignatureLoader`**：Lua 脚本数字签名校验加载（防篡改）。
- **`InternalGlobals`**：进程级共享：`ObjectTranslatorPool`、`extensionMethodMap`、`supportOp`、`strBuff`。
- **`ObjectTranslatorPool`**：跨 LuaEnv 的 `ObjectTranslator` 共享缓存。
- **`ObjectPool`**：C# 对象 ↔ int 反向映射池化。
- **`StaticLuaCallbacks`**：所有 `lua_CSFunction` 实现汇总（Print/Panic/MetaFuncIndex/LoadFromResource 等），含 `CSharpWrapperCallerImpl`（最小化模式）。

### 2.3 Native / PInvoke 桥

`LuaDLL.Lua`（partial class）：xlua / UniLua 二选一（编译宏 `USE_UNI_LUA`）。导出到 `xlua`（DLL/Dylib/SO）或 `__Internal`（iOS/WebGL）。涵盖：

- 基础栈 API：`lua_push*` / `lua_to*`
- 扩展：`xlua_pgettable` / `xlua_psettable`、`xlua_pushasciistring`、`xlua_is_eq_str`、`xlua_get_lib_version`、`xlua_set_csharp_wrapper_caller`
- 协程：`lua_yield` / `lua_resume`、`lua_pushthread`
- 元表：`luaL_newmetatable`、`lua_getmetatable`、`lua_setmetatable`
- Hotfix 标记：`xlua_get/set_hotfix_flag`

### 2.4 模板引擎 / 反射兜底

- **`CodeEmit`**：编辑器下运行时用 `System.Reflection.Emit` 动态生成 wrapper 类型（`EmitTypeWrap`）。条件：`!ENABLE_IL2CPP && (UNITY_EDITOR || XLUA_GENERAL) && !FORCE_REFLECTION && !NET_STANDARD_2_0`。
- **`Utils`**：通用工具（LuaIndexs / LuaClassIndexs 字段名、`ReflectionWrap` 反射兜底、`IsPublic`、`GetAllTypes`、`LazyReflectionCall`）。
- **`TemplateEngine.LuaTemplate`**：在 Lua 侧注册模板处理函数供生成器使用。

### 2.5 类型/特性支持宏

| 宏 | 含义 |
|---|---|
| `USE_UNI_LUA` | 使用 UniLua（C# 实现的 Lua 解释器） |
| `THREAD_SAFE` / `HOTFIX_ENABLE` | 多线程安全锁 |
| `GEN_CODE_MINIMIZE` | 生成代码最小化（`CSharpWrapperCaller` 路径） |
| `XLUA_GENERAL` | 通用 .NET 模式（脱离 Unity） |
| `ENABLE_IL2CPP` | IL2CPP 平台（禁用反射 Emit，启用反射兜底） |
| `FORCE_REFLECTION` | 强制使用反射 |
| `NET_STANDARD_2_0` | .NET Standard 2.0 兼容 |
| `NOT_GEN_WARNING` | 未生成代码时输出警告 |
| `UNITY_WSA / UNITY_WEBGL / UNITY_SWITCH` | 平台相关 |

---

## 3. 代码生成管线（`Assets/XLua/Src/Editor`）

### 3.1 流程

```
XLua 配置（CSObjectWrapEditorGenConfig / ExampleGenConfig）
        │
        ▼
  Generator.GenOneFileByType  ◄── Generator.cs 主驱动
        │  使用 Lua 脚本作为元编程宿主
        ▼
  LuaEnv（内部）执行生成逻辑
        │
        ▼
  模板引擎（TemplateEngine + TemplateCommon.lua）
        │
        ▼
  .tpl.txt 模板：
   ├── LuaClassWrap / LuaClassWrapGCM
   ├── LuaDelegateBridge
   ├── LuaDelegateWrap
   ├── LuaEnumWrap / LuaEnumWrapGCM
   ├── LuaInterfaceBridge
   ├── LuaRegister / LuaRegisterGCM
   ├── LuaWrapPusher
   └── PackUnpack
        │
        ▼
  输出 C# 代码到 Assets/XLua/Gen/
```

### 3.2 关键类

- **`Generator`**：主生成器，含 `templateRef`、`GenOneFileByType`、`OpMethodNames`、通过 `XLuaTemplates` 描述所有模板。
- **`GeneratorConfig`**：扫描带 `GenPathAttribute` 的 static 字段/属性定位输出目录。
- **`TemplateRef`**（ScriptableObject）：在 Unity 编辑器里把 `.tpl.txt` 导入为 `XLuaTemplates`。
- **`TemplateRef.cs.meta`** 对应 `XLuaTemplates.Designer.cs`（自动生成）。
- **`XLuaTemplates`**：模板文本结构体（`LuaClassWrap` 等 8 项）。
- **GenAttributes 相关宏**：`LuaCallCSharpAttribute`、`CSharpCallLuaAttribute`、`GCOptimizeAttribute`、`BlackListAttribute`、`ReflectionUseAttribute`、`HotfixAttribute`、`HotfixFlag`、`AdditionalPropertiesAttribute`、`DoNotGenAttribute`。
- **`SysGenConfig`**（`!XLUA_GENERAL`）：Unity 内置 struct（Vector2/3/4/Color/Quaternion/Ray/Bounds/Ray2D）默认 GC 优化 + 附加属性。
- **`ExampleConfig.cs` / `XLuaUnityDefaultConfig.cs`**：生成配置入口。

### 3.3 Hotfix 注入（`Hotfix.cs`）

- `HotfixConfig.GetConfig`：扫描带 `[Hotfix]` 的 static 配置类（namespace ≠ "XLua"），合并生成 `hotfixCfg: Dictionary<string, int>`。
- 编译注入点：`UNITY_2019_1_OR_NEWER` 下 `IPreprocessBuildWithReport`，调用 `XLuaHotfixInject`；否则 PostprocessBuild 钩子。
- `Mono.Cecil` 在 .NET 通用场景（`XLUA_GENERAL`）下注入 IL。

---

## 4. Hotfix 热补丁机制

```
[Hotfix] 属性 ─► HotfixConfig.GetConfig 收集 hotfixCfg
                       │
                       ▼
                Build 钩子触发
                       │
                       ▼
                Tools/XLuaHotfixInject.exe（Cecil IL 注入）
                       │
                       ▼
             修改 C# 方法字节码，转发到 Lua 侧查找
                       │
                       ▼
              xlua.c 中 xlua_get_hotfix_flag 判断是否走 Lua
```

- 运行时标志：`DelegateBridge.DelegateBridgeList[idx] != null` 即该方法已被 Lua 替换。
- 文档：`Assets/XLua/Doc/hotfix.md`，示例 `Examples/08_Hotfix`、`14_HotfixAsyncAwait`。

---

## 5. Native 构建（`build/` + `WebGLPlugins/`）

### 5.1 Lua 版本

- `lua-5.1.5`、`lua-5.3.3`、`lua-5.3.4`、`lua-5.3.5`、`lua-5.4.1`
- `luajit-2.1.0b2`、`luajit-2.1.0b3`

### 5.2 xlua 扩展（C 源）

- `build/xlua.c`（含 `luaopen_xlua` 实现，扩展栈/table/getter/setter）
- `WebGLPlugins/xlua.c`（WebGL 平台版）
- `build/i64lib.c` / `WebGLPlugins/i64lib.c`：64 位整数库

### 5.3 构建脚本

- 各平台 `make_*.sh` / `make_*.bat`：android / ios / linux / osx / win / uwp / nx64 / ohos
- `build/CMakeLists.txt` + `build/cmake/` 子目录
- `build/luac/` + `build/plugin_lua53/`、`build/plugin_luajit/`：用于 luac 编译 / LuaJIT 插件
- `build/build_lj_*/`：LuaJIT 预编译产物

### 5.4 第三方

- `build/luasocket/`：socket 库源码，`LuaEnv` 通过 `LoadSocketCore` 注入。
- `build/memory_leak_checker.c`：内存泄漏检测器，配合 `Test/LuaMemoryLeakChecker/`，`Examples/13_BuildFromCLI`。

---

## 6. 桌面工具链（`General/` + `Tools/`）

- `General/Src/XLuaGenerate.cs`：编译期命令行生成器。
- `General/Src/XLuaHotfixInject.cs`：命令行 Hotfix IL 注入。
- `General/Src/FilesSignature.cs` / `KeyPairsGen.cs`：Lua 脚本签名工具。
- `General/Src/XLuaTest.cs`：单元测试入口。
- `General/Lib/Mono.Cecil*.dll`：Cecil 字节码操作库。
- `General/premake5.lua`：项目构建。
- `Tools/`：Windows 预编译 exe 输出（`XLuaGenerate.exe` / `XLuaHotfixInject.exe` / `FilesSignature.exe` / `KeyPairsGen.exe` + `xlua.dll` / `libxlua.so`）。
- `Test/LuaMemoryLeakChecker/`：C# 端 leak 检测辅助。

---

## 7. 测试体系（`Test/`）

- `Test/UnitTest/`
  - `LuaTestObj.cs`（43K）：手工 wrap 的 C# 测试类。
  - `LuaTestObjReflect.cs`（22K）：反射路径测试。
  - `CSharpCallLua/`、`LuaCallCS/`：双向调用测试 Lua 脚本。
  - `Resources/`、`main.unity`、`Main.cs`。
  - `StreamingAssets/`：运行时 Lua。
- `Test/PrefTest/`：性能 / 偏好测试。

---

## 8. 配置 / 文档（`Assets/XLua/Doc` + `Examples`）

### 8.1 文档清单

- 中文：`XLua教程.md` / `configure.md` / `faq.md` / `hotfix.md` / `custom_generate.md` / `features.md` / `signature.md` / `compatible_bytecode.md` / `XLua_API.md` / `XLua增加删除第三方lua库.md` / `XLua复杂值类型（struct）gc优化指南.md` / `XLua性能分析工具.md`
- 英文：`*_EN.md` 镜像
- `.doc` 旧版备份

### 8.2 Examples 能力映射

| # | 示例 | 演示能力 |
|---|---|---|
| 01 | Helloworld | `LuaEnv.DoString` 最简调用 |
| 02 | U3DScripting | Lua 写 MonoBehaviour |
| 03 | UIEvent | Lua 写 UI 逻辑 |
| 04 | LuaObjectOrented | Lua OOP + C# |
| 05 | NoGc | struct / enum 零 GC |
| 06 | Coroutine | Lua / Unity 协程互操作 |
| 07 | AsyncTest | Lua 协程异步同步化 |
| 08 | Hotfix | 热补丁（需开 HOTFIX_ENABLE） |
| 09 | GenericMethod | 泛型方法支持 |
| 10 | SignatureLoader | 数字签名加载 |
| 11 | RawObject | Lua number → boxing int |
| 12 | ReImplementInLua | 复杂值类型 Lua 实现 |
| 13 | BuildFromCLI | 命令行编译生成 |
| 14 | HotfixAsyncAwait | async/await 热补丁 |

---

## 9. 关键调用数据流（高层）

### 9.1 Lua → C#

```
Lua 调用
  → LuaClassWrap / LuaDelegateWrap 生成函数（__Register 注册）
  → ObjectTranslator.GetObject（栈 → C# 对象）
  → ObjectCheckers / ObjectCasters（类型匹配）
  → MethodWrapsCache 命中 OverloadMethodWrap
  → DelegateBridge / 直接反射
  → C# 方法执行
```

### 9.2 C# → Lua

```
C# 持有 [CSharpCallLua] delegate
  → DelegateBridge 实例化（LuaEnv.Global.GetInPath<T>）
  → Lua 侧函数引用 + push
  → 调用 → lua_pcall → ObjectTranslator.PushAny（C# args → Lua）
```

### 9.3 Hotfix 路径

```
C# 字节码（原方法）
  → Cecil 注入：在方法入口加跳转至 xlua 派发器
  → 运行时查 DelegateBridgeList[idx]
  → 非 null：转 Lua 实现
  → null：执行原 C# 实现
```

---

## 10. 概念本体（关键术语）

| 概念 | 含义 |
|---|---|
| LuaEnv | 一个 Lua 虚拟机实例 |
| RealStatePtr | `IntPtr`（默认）/ `UniLua.ILuaState`（USE_UNI_LUA） |
| ObjectTranslator | C#↔Lua 对象互转 + 元表 + 类型缓存 核心服务 |
| ObjectPool | 反向映射（object → lua reference）池 |
| DelegateBridge | 生成的 Lua→C# 委托包装 |
| HotfixFlag | `[Hotfix]` 配置位（Stateless/Inline/IntKey/AdaptByDelegate/...） |
| GenFlag | `[LuaCallCSharp]` 标记（GCOptimize 已废弃 → `GCOptimizeAttribute`） |
| TemplateEngine | 在 Lua 里跑模板做代码生成 |
| LinkXmlGen | 防止 IL2CPP 代码裁剪（`Src/Editor/LinkXmlGen/`） |
| LuaTable / LuaFunction | C# 侧 Lua 对象的强类型包装 |
| StaticLuaCallbacks | 所有 lua_CFunction 集中注册点 |
| LuaIndexes | Registry 索引缓存 |
| MethodWrapsCache | OverloadMethodWrap 缓存 |
| ObjectCheckers / Casters | 类型化 GetCheckers / GetCasters |
| `LuaBase.luaReference` | luaL_ref 引用，Dispose 时 luaL_unref |
| `delayWrap` | 延迟注册表（先建空 metatable，访问时再注入） |
| `interfaceBridgeCreators` | C# interface → LuaBase 工厂 |
| `aliasCfg` | 内 / 外部类型别名映射 |

---

## 11. 节点-关系图

```
[Assets/XLua/Src/LuaEnv.cs]
   ├─ 实例化 ─► [LuaDLL.Lua.luaL_newstate]
   ├─ 依赖 ─► [ObjectTranslator]
   ├─ 调用 ─► [StaticLuaCallbacks]（Print / Panic / LoadFromResource / LoadSocketCore / ...）
   ├─ 注册 ─► [TemplateEngine.LuaTemplate]
   └─ 持有 ─► [LuaTable _G]

[ObjectTranslator]
   ├─ 持有 ─► [ObjectPool] + [reverseMap<obj,int>]
   ├─ 缓存 ─► [MethodWrapsCache]
   ├─ 注册 ─► [ObjectCheckers] + [ObjectCasters]
   ├─ 懒加载 ─► [delayWrap]（Type → loader）
   ├─ 反射兜底 ─► [Utils.ReflectionWrap]
   ├─ Emit 兜底 ─► [CodeEmit.EmitTypeWrap]（编辑器下）
   └─ metatable ─► createFunction / Array / Delegate / EnumerablePairs

[Generator.cs（Editor）]
   ├─ 读 ─► [TemplateRef]（ScriptableObject）/ [.tpl.txt 文件]
   ├─ 创建内部 ─► [LuaEnv] 跑模板
   ├─ 输入 ─► [GenAttributes]（LuaCallCSharp / CSharpCallLua / Hotfix / ...）
   ├─ 输出 ─► Assets/XLua/Gen/ 下生成代码
   └─ 调用 ─► [TemplateEngine]（Lua 元编程）

[Hotfix.cs（Editor）]
   ├─ 扫描 ─► [HotfixAttribute]
   ├─ 生成 ─► hotfixCfg dict
   └─ Build 钩子 ─► [Tools/XLuaHotfixInject.exe] ─► Mono.Cecil IL 注入

[HotfixDelegateBridge（Runtime）]
   └─ 查 ─► [DelegateBridge.DelegateBridgeList] 决定是否走 Lua

[Native C 端]
   ├─ build/xlua.c + WebGLPlugins/xlua.c ─► 导出 luaopen_xlua / xlua_* 扩展
   ├─ lua-5.3.5 / lua-5.4.1 / luajit-2.1.0b3 ─► Lua 内核
   └─ build/luasocket ─► 第三方 socket 库

[桌面工具链]
   ├─ General/Src/XLuaGenerate.cs ─► 同 Generator 逻辑的独立 exe
   ├─ General/Src/XLuaHotfixInject.cs ─► 同 Hotfix IL 注入的独立 exe
   └─ General/Lib/Mono.Cecil.dll ─► 字节码操作

[测试]
   └─ Test/UnitTest/LuaTestObj.cs + LuaTestObjReflect.cs
       └─ CSharpCallLua/ + LuaCallCS/ + Resources/（Lua 脚本）
```

---

## 12. 顶层文件清单（按角色）

### 12.1 运行时 C#（`Assets/XLua/Src/*.cs`）

| 文件 | 行数 | 角色 |
|---|---|---|
| `LuaEnv.cs` | ~24K | Lua 虚拟机生命周期 |
| `ObjectTranslator.cs` | ~63K | C#↔Lua 互转核心 |
| `LuaDLL.cs` | ~26K | Native PInvoke |
| `CodeEmit.cs` | ~85K | IL Emit 兜底 |
| `StaticLuaCallbacks.cs` | ~46K | lua_CFunction 注册点 |
| `Utils.cs` | ~49K | 工具与反射 |
| `ObjectCasters.cs` | ~29K | 类型转换器 |
| `MethodWarpsCache.cs` | ~23K | 方法包装缓存 |
| `LuaTable.cs` | ~12K | Table 包装 |
| `LuaFunction.cs` | ~8K | Function 包装 |
| `DelegateBridge.cs` | ~8K | 委托桥 |
| `GenericDelegateBridge.cs` | ~8K | 泛型委托桥 |
| `TypeExtensions.cs` | ~4K | 类型扩展 |
| `ObjectPool.cs` | ~5K | 对象池 |
| `ObjectTranslatorPool.cs` | ~3K | 翻译器池 |
| `LuaBase.cs` | ~4K | Lua 对象基类 |
| `CopyByValue.cs` | ~6K | 值类型零 GC |
| `RawObject.cs` | ~2K | 原始对象透传 |
| `SignatureLoader.cs` | ~2K | 签名加载 |
| `LuaException.cs` | <1K | 异常 |
| `GenAttributes.cs` | ~4K | 标签与默认配置 |
| `InternalGlobals.cs` | ~3K | 全局共享状态 |

### 12.2 生成器 / Editor（`Assets/XLua/Src/Editor/`）

| 文件 | 行数 | 角色 |
|---|---|---|
| `Generator.cs` | ~79K | 主生成器 |
| `Hotfix.cs` | ~75K | Hotfix 注入 |
| `Report.cs` | ~2K | 生成报告 |
| `TemplateRef.cs` | <1K | ScriptableObject 入口 |
| `Template/*.tpl.txt` | 11 模板 | 代码模板 |
| `LinkXmlGen/LinkXmlGen.cs` + `.tpl.txt` | <2K | 抗 IL2CPP 裁剪 |
| `ExampleConfig.cs` / `XLuaUnityDefaultConfig.cs` | — | 配置入口 |

### 12.3 模板（`Assets/XLua/Src/Editor/Template/`）

- `LuaClassWrap.tpl.txt` / `LuaClassWrapGCM.tpl.txt`
- `LuaDelegateBridge.tpl.txt`
- `LuaDelegateWrap.tpl.txt`
- `LuaEnumWrap.tpl.txt` / `LuaEnumWrapGCM.tpl.txt`
- `LuaInterfaceBridge.tpl.txt`
- `LuaRegister.tpl.txt` / `LuaRegisterGCM.tpl.txt`
- `LuaWrapPusher.tpl.txt`
- `PackUnpack.tpl.txt`
- `TemplateCommon.lua.txt`（Lua 元编程公共脚本）

### 12.4 Native / 构建（`build/`）

- `xlua.c`、`i64lib.c` / `i64lib.h`
- `lua-5.1.5` / `lua-5.3.3` / `lua-5.3.4` / `lua-5.3.5` / `lua-5.4.1`
- `luajit-2.1.0b2` / `luajit-2.1.0b3`
- `luasocket/`
- `make_*.sh` / `make_*.bat`（android / ios / linux / osx / win / uwp / nx64 / ohos / silicon）
- `CMakeLists.txt` + `cmake/`
- `build_lj_*/`、`plugin_lua53/`、`plugin_luajit/`、`luac/`
- `memory_leak_checker.c`
