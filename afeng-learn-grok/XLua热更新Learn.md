# XLua 热更新学习记录

## 记录约定

- 每次围绕 XLua 热更新的分析、修正和补充结论，都追加记录到本文档。
- 记录内容区分源码事实、分析推断和最终修正版结论。
- 涉及代码时注明对应源码路径。

## 2026-08-12：LuaEnv 与 Lua 虚拟机的关系

### 讨论结论

`LuaEnv.cs` 中的 `LuaEnv` 是宿主程序侧的 C# 运行时封装对象，不等同于 Lua 虚拟机本身。

构造函数中的：

```csharp
rawL = LuaAPI.luaL_newstate();
```

才是真正创建底层 Lua 状态的步骤。`rawL` 保存底层 `lua_State`（或 `UniLua` 状态接口）的句柄，它承载 Lua 代码执行所需的运行时状态。

可以抽象为：

```text
C# 宿主程序
    └── LuaEnv
          └── rawL
                └── lua_State / UniLua 状态
```

`LuaEnv` 在此基础上负责初始化和管理：

- xLua 基础库及其他 Lua 库
- `ObjectTranslator`
- Lua 模块搜索器
- C# 到 Lua 的 `CS` 命名空间
- 全局表 `_G`
- Lua/C# 回调、元表和相关注册信息

因此更准确的表述是：

> `LuaEnv` 是宿主程序中用于创建、初始化、访问和销毁一个 Lua 运行状态的 C# 管理对象。通常一个 `LuaEnv` 对应一个独立的 Lua 状态。

### 生命周期依据

`LuaEnv.Dispose()` 最终调用：

```csharp
LuaAPI.lua_close(L);
```

这表明 `LuaEnv` 负责底层 Lua 状态的生命周期管理；释放后 `rawL` 被置为零，再访问 `L` 会抛出“this lua env had disposed!”异常。

### 源码

- `Assets/XLua/Src/LuaEnv.cs`

## 2026-08-12：LuaEnv 构造函数中的 InternalGlobals.Init 与注册表索引

### 对原分析的审查

#### 1. `InternalGlobals.Init()`

这部分判断基本正确：

- `InternalGlobals` 使用 `initState` 配合 `Interlocked.CompareExchange`，保证生成代码探测和初始化流程只执行一次。
- 它通过 `AppDomain.CurrentDomain.GetAssemblies()` 反射查找：
  - `XLua.DelegateBridge_Wrap`
  - `XLua.InternalGlobals_Gen`
- 找到生成类型后，反射调用 `InternalGlobals_Gen` 的非公开静态 `Init` 方法。

但“`InternalGlobals_Gen` 是所有预先静态导出的委托类”这一表述不准确。

更准确地说：

> `InternalGlobals_Gen` 是 XLua 代码生成器产生的内部聚合类。它保存生成的扩展方法元数据，并把生成的数组快速读写函数委托传回 `InternalGlobals`；同时向 `LuaEnv.initers` 注册后续需要对每个 `LuaEnv` 执行的初始化器。

在本项目的生成代码中，`InternalGlobals_Gen.Init` 主要完成三件事：

1. 注册 `XLua_Gen_Initer_Register__.Init`。
2. 注册 `ObjectTranslator_Gen.Init`。
3. 生成并返回：
   - `extensionMethodMap`
   - `StaticLuaCallbacks_Wrap.__tryArrayGet`
   - `StaticLuaCallbacks_Wrap.__tryArraySet`

`DelegateBridge_Wrap` 则是另一个生成类型，继承自 `DelegateBridge`，用于把 C# 委托调用转发到 Lua 函数。`InternalGlobals.Init()` 保存它的 `Type` 到 `delegate_birdge_type`，之后 `ObjectTranslator` 在创建委托桥时通过 `Activator.CreateInstance` 实例化该类型。

需要区分两个时机：

```text
第一次 LuaEnv 构造
    └── InternalGlobals.Init()       # 进程/托管域级，只做一次
          ├── 反射发现生成类型
          ├── 调用 InternalGlobals_Gen.Init()
          ├── 缓存生成元数据和快速访问委托
          └── 向 LuaEnv.initers 注册初始化器

每个 LuaEnv 构造
    └── 遍历 initers
          ├── 注册各类 Wrapper 的延迟加载器
          └── 重置并初始化 ObjectTranslator_Gen 的类型 ID/枚举引用等状态
```

因此，`InternalGlobals.Init()` 本身不是把所有 Wrapper 或委托类立即注册到当前 Lua 状态；很多 Wrapper 通过 `DelayWrapLoader` 延迟到类型第一次使用时注册。

#### 2. `LuaIndexes.LUA_REGISTRYINDEX`

原分析需要修正。`LuaIndexes.LUA_REGISTRYINDEX` 不是“当前 Lua 虚拟机注册时的一个索引”，也不是用于从多个 Lua 虚拟机中取出某个虚拟机的标识。

它是 Lua C API 的一个**特殊伪索引常量**，用于访问由当前 `lua_State* L` 所对应的注册表（registry）。调用：

```csharp
LuaIndexes.LUA_REGISTRYINDEX = LuaAPI.xlua_get_registry_index();
```

只是从当前加载的 XLua native 库取得该版本 Lua 实现所使用的注册表伪索引值。项目在 `InternalGlobals` 中先以 `-10000` 作为默认值，构造时再用 native 库返回值覆盖，主要是为了兼容不同 Lua 实现或版本的索引定义。

实际访问注册表时，`L` 仍然是决定目标 Lua 状态的关键参数。例如：

```csharp
LuaAPI.lua_rawget(L, LuaIndexes.LUA_REGISTRYINDEX);
LuaAPI.luaL_ref(L, LuaIndexes.LUA_REGISTRYINDEX);
LuaAPI.xlua_rawgeti(L, LuaIndexes.LUA_REGISTRYINDEX, reference);
```

这里的含义是：

```text
L                         -> 决定访问哪个 Lua 状态
LUA_REGISTRYINDEX         -> 告诉 API 访问该状态的 registry
reference / key           -> registry 中的具体条目
```

每一个独立的 `lua_State` 都有自己的注册表。因此，如果宿主程序创建多个 `LuaEnv`：

- 各环境的 `rawL`/`lua_State` 不同；
- 它们各自拥有独立的 registry 内容；
- 同一个 `LUA_REGISTRYINDEX` 常量可以被用于每个状态；
- 不能靠 `LUA_REGISTRYINDEX` 在多个虚拟机之间查找或切换状态。

本项目若需要从 `L` 找到对应的 C# `ObjectTranslator`，使用的是 `ObjectTranslatorPool`，它按 Lua 全局状态（`xlua_gl(L)`）维护映射，而不是依靠 `LUA_REGISTRYINDEX`：

```text
lua_State* L
    └── xlua_gl(L)
          └── ObjectTranslatorPool
                └── ObjectTranslator
```

### 修正版分析结论

> `InternalGlobals.Init()` 是 XLua 生成代码的托管侧一次性发现和缓存过程。它发现 `DelegateBridge_Wrap` 与 `InternalGlobals_Gen`，调用后者的生成初始化函数，缓存扩展方法表和数组快速访问委托，并注册供每个 `LuaEnv` 后续执行的初始化器。它不是把所有生成 Wrapper 或委托类立即注册到某个 Lua 虚拟机。
>
> `LuaIndexes.LUA_REGISTRYINDEX` 是访问“当前 `L` 对应 Lua 状态的注册表”的特殊伪索引，不是 Lua 虚拟机的 ID，也不是多虚拟机查找索引。多个 Lua 状态可以共享这个常量，但注册表内容彼此独立；真正区分不同 Lua 状态的是传入 API 的 `L` 参数。

### 并发边界补充

`initState` 的状态含义是：

- `-1`：尚未初始化；
- `0`：按当前代码路径已进入初始化流程，但没有发现生成代码；
- `1`：发现并接入了生成代码。

`Interlocked.CompareExchange(ref initState, 0, -1)` 可以阻止后续调用再次执行探测流程，但它本身没有等待“第一个线程调用 `InternalGlobals_Gen.Init()` 完成”。因此在没有 `THREAD_SAFE` 或 `HOTFIX_ENABLE` 外层构造锁的配置下，若多个线程同时创建 `LuaEnv`，理论上其他线程可能看到 `initState == 0` 后直接返回。Unity 通常在主线程创建 `LuaEnv`，所以实际项目一般不会触发该并发窗口；分析源码时仍应把 `initState` 理解为“一次性进入保护”，而不是完整的并发初始化屏障。

### 源码

- `Assets/XLua/Src/InternalGlobals.cs`
- `Assets/XLua/Src/LuaEnv.cs`
- `Assets/XLua/Src/ObjectTranslator.cs`
- `Assets/XLua/Src/ObjectTranslatorPool.cs`
- `Assets/XLua/Src/LuaDLL.cs`
- `Assets/XLua/Gen/XLuaGenAutoRegister.cs`
- `Assets/XLua/Gen/WrapPusher.cs`
- `Assets/XLua/Gen/DelegatesGensBridge.cs`

## 2026-08-12：LuaEnv 构造阶段的 native 库、ObjectTranslator 与 panic 回调

### 对原分析的审查

你的整体调用顺序是正确的，但“把 Lua 侧代码拿到 C# 侧执行”和“`lua_atpanic` 验证初始化成功”这两处表述需要修正。

#### 1. `luaL_newstate`

```csharp
rawL = LuaAPI.luaL_newstate();
```

在当前 `LuaDLL.cs` 中，`luaL_newstate` 通过 `DllImport` 映射到 native `xlua` 库的导出函数，返回一个 `lua_State*`，在 C# 侧表现为 `IntPtr`。

native Lua 5.3.5 的实现是：

```c
lua_State *L = lua_newstate(l_alloc, NULL);
if (L) lua_atpanic(L, &panic);
return L;
```

所以它负责创建并基础初始化 Lua 状态，同时先安装 Lua 默认的 native panic 回调。此时创建的是 Lua 运行状态，不代表 xLua、C# 桥接和项目 Lua 启动脚本都已经完成初始化。

#### 2. `luaopen_xlua` 和 `luaopen_i64lib`

这两次调用确实是 C# 通过 P/Invoke 调用 native C 函数，但它们不是把 Lua 源代码拿到 C# 侧执行，而是：

```text
C# LuaAPI 调用
    -> native C 函数
        -> 通过 Lua C API 操作当前 lua_State
```

当前 native 源码中，`luaopen_xlua` 会：

1. 调用 `luaL_openlibs(L)`，加载 Lua 标准库；
2. 创建并注册全局 `xlua` 表；
3. 向 `xlua` 注册 `sethook`、`genaccessor`、`structclone` 等 native 函数。

`luaopen_i64lib` 会注册 64 位整数相关能力。当前 Lua 5.3 分支创建全局 `uint64` 表，提供 `tostring`、`compare`、`divide`、`remainder`、`parse` 等函数；Lua 5.1 分支还会建立 int64 元表并放入 registry。

真正执行 Lua 源码或字节码的是后续的 `DoString`。构造函数中的：

```csharp
DoString(init_xlua, "Init");
```

最终通过 `xluaL_loadbuffer` 加载 chunk，再通过 `lua_pcall` 执行 Lua 代码。

#### 3. `ObjectTranslator`

将 `ObjectTranslator` 称为 C# 与 Lua 对象桥接的核心中枢是准确的，但它是**每个 `LuaEnv`/Lua 状态对应一个实例**，不是所有虚拟机共享的单例。

它负责的内容包括：

- C# 对象与 Lua userdata 之间的转换；
- C# 类型 ID、metatable 和 registry 引用管理；
- C# 方法、字段、属性、事件的 wrapper 调用；
- Lua 函数到 C# 委托的桥接；
- C# 回调和 Lua 状态之间的对象缓存及生命周期处理；
- 反射 wrapper、生成 wrapper 和延迟加载 wrapper 的协调。

#### 4. `createFunctionMetatable`

这一步的原分析不准确。它不是把 Lua 侧代码拿到 C# 侧执行，而是在当前 Lua 状态中创建并登记 `LuaCSFunction` 对应的元表信息：

- 创建一个 Lua table；
- 设置 `__gc`，关联 C# 的 `GcMeta` 回调；
- 写入 `xlua_tag` 标记，用于识别 xLua C# userdata；
- 将该元表以 registry reference 保存；
- 为 `typeof(LuaCSFunction)` 建立 type ID 映射。

它的作用是为后续 C# 函数对象在 Lua 中的表示、识别和回收建立基础设施。真正让 Lua 调用 C# 函数的是后续注册的 callback/wrapper，例如 `StaticCSFunction`、`FixCSFunction` 以及 `OpenLib` 中写入全局 `xlua` 表的各类函数。

#### 5. `ObjectTranslatorPool.Add`

“把 translator 装进 `ObjectTranslatorPool`”这个理解基本正确，但在多环境配置下，映射键不一定是 `rawL` 本身。

`ObjectTranslatorPool.Add(rawL, translator)` 在 `!SINGLE_ENV` 条件下先调用：

```csharp
var ptr = LuaAPI.xlua_gl(L);
```

当前 native 实现的 `xlua_gl(L)` 返回 `G(L)`，也就是该 Lua 状态所属的全局状态指针。随后 pool 以这个指针建立到 `ObjectTranslator` 的映射，并保存为 `WeakReference`。

这样，Lua 调用 C# 回调时，回调只拿到 `L`，就可以通过 `ObjectTranslatorPool.Instance.Find(L)` 找回对应的 translator。

#### 6. `lua_atpanic`

这一步不是验证 Lua 虚拟机是否初始化成功，而是替换当前 Lua 状态的 panic 回调：

```c
old = G(L)->panic;
G(L)->panic = panicf;
return old;
```

LuaEnv 注册的是 `StaticLuaCallbacks.Panic`。该回调读取 Lua 栈顶错误并抛出 `LuaException`，用于处理未被保护调用捕获的 Lua API 错误。

注意：

- `luaL_newstate` 已经先安装了 Lua 默认 panic 回调；
- `LuaEnv` 此处将其替换为 xLua 的 C# panic 回调；
- 正常的 `DoString` 错误通常由 `lua_pcall` 返回，再由 `ThrowExceptionFromError` 处理，不经过 panic 回调；
- `lua_atpanic` 返回旧回调，但这里没有使用该返回值。

### 修正版调用链

```text
C# LuaEnv 构造函数
    ├── P/Invoke luaL_newstate
    │     └── native 创建 lua_State，并设置默认 panic
    ├── P/Invoke luaopen_xlua
    │     └── native 加载 Lua 标准库并注册全局 xlua 库
    ├── P/Invoke luaopen_i64lib
    │     └── native 注册 int64/uint64 支持
    ├── new ObjectTranslator
    │     └── 创建 C# 对象转换、缓存和 wrapper 管理中枢
    ├── createFunctionMetatable
    │     └── 在 Lua registry 中登记 LuaCSFunction 元表和类型 ID
    ├── translator.OpenLib
    │     └── 将 C# 回调函数挂入 Lua 的 xlua 表
    ├── ObjectTranslatorPool.Add
    │     └── 建立 Lua 全局状态到 translator 的映射
    ├── lua_atpanic
    │     └── 安装 xLua panic 回调
    └── DoString(init_xlua, "Init")
          └── 通过 loadbuffer + lua_pcall 执行 Lua 初始化脚本
```

### 修正版分析结论

> `luaL_newstate` 通过 P/Invoke 调用 native Lua 创建并返回 `lua_State*`。随后 `luaopen_xlua` 和 `luaopen_i64lib` 仍然是 C# 调用 native C 函数，由 native 代码通过 Lua C API 注册标准库、xLua 库以及 64 位整数支持，并没有在 C# 侧执行 Lua 源代码。
>
> `ObjectTranslator` 是每个 LuaEnv 的 C# 与 Lua 对象桥接核心。`createFunctionMetatable` 负责在 Lua 状态中建立 `LuaCSFunction` userdata 的元表、GC 回调和类型 ID；`ObjectTranslatorPool.Add` 负责把 Lua 全局状态与 translator 关联起来。`lua_atpanic` 只是安装 xLua 的 panic 回调，不是初始化成功验证。Lua 脚本的实际执行发生在后续 `DoString` 的 `loadbuffer + lua_pcall` 流程中。

### 源码

- `Assets/XLua/Src/LuaEnv.cs`
- `Assets/XLua/Src/LuaDLL.cs`
- `Assets/XLua/Src/ObjectTranslator.cs`
- `Assets/XLua/Src/ObjectTranslatorPool.cs`
- `Assets/XLua/Src/StaticLuaCallbacks.cs`
- `F:/p01/Projects/P01/SLGClient/xLuaLibs/build/xlua.c`
- `F:/p01/Projects/P01/SLGClient/xLuaLibs/build/i64lib.c`
- `F:/p01/Projects/P01/SLGClient/xLuaLibs/build/lua-5.3.5/src/lauxlib.c`
- `F:/p01/Projects/P01/SLGClient/xLuaLibs/build/lua-5.3.5/src/lstate.c`
- `F:/p01/Projects/P01/SLGClient/xLuaLibs/build/lua-5.3.5/src/lapi.c`

## 2026-08-18：LuaEnv 注册的四个 package searcher

### 对原分析的审查

四个函数的大方向判断正确：它们都是插入 `package.searchers` / `package.loaders` 的模块查找器，在 `require` 时按顺序尝试。`LoadFromCustomLoaders`、`LoadFromResource`、`LoadFromStreamingAssetsPath` 的职责也基本说对了。需要补的是 `LoadBuiltinLib` 的用途，以及插入位置和查找优先级。

#### 1. 它们挂在 `require` 查找链上

`AddSearcher` 取出当前 Lua 状态的 loader 表（Lua 5.2+ 是 `package.searchers`，Lua 5.1 是 `package.loaders`），再按 `index` 插入一个 C# 函数：

```csharp
// Assets/XLua/Src/LuaEnv.cs
LuaAPI.xlua_getloaders(_L);
index = index < 0 ? (int)(len + index + 2) : index;
```

`index >= 0` 是 1-based 插入位置；`index < 0` 按“从末尾往后数再插入”计算。构造时的调用顺序是：

```text
AddSearcher(LoadBuiltinLib, 2)
AddSearcher(LoadFromCustomLoaders, 3)
AddSearcher(LoadFromResource, 4)                 # 非 XLUA_GENERAL
AddSearcher(LoadFromStreamingAssetsPath, -1)     # 非 XLUA_GENERAL
```

Lua 标准库先放好默认 searcher。本项目使用的 Lua 5.3 默认是：

1. preload
2. Lua 路径查找（`package.path`）
3. C 库查找（`package.cpath`）
4. all-in-one C 库

因此插入完成后的实际顺序是：

```text
1. preload
2. LoadBuiltinLib
3. LoadFromCustomLoaders
4. LoadFromResource
5. Lua 路径查找（package.path）
6. C 库查找（package.cpath）
7. all-in-one C 库
8. LoadFromStreamingAssetsPath
```

`LoadFromStreamingAssetsPath` 的 `-1` 会落到表尾，所以它是兜底，不是“和 Resources 同级的固定加载路径”。源码里加载成功时还会打 obsolete 警告。

#### 2. `LoadFromCustomLoaders` / `LoadFromResource` / `LoadFromStreamingAssetsPath`

这三项的理解需要收一点边：

- `LoadFromCustomLoaders`：遍历 `LuaEnv.customLoaders`。`AddLoader` 注册的委托输入是 `require` 的模块名；返回 `null` 表示这个 loader 不认，换下一个；返回 UTF-8 `byte[]` 则 `xluaL_loadbuffer` 编译成 chunk。本项目在 `XLuaMgr.InitEnv` 里注册的是 `ResMgr.GetLuaFile`。
- `LoadFromResource`：把模块名里的 `.` 换成 `/`，再拼 `.lua`，用 `Resources.Load` 读 `TextAsset`。只有放进 Unity `Resources` 目录的 `.lua` 文本资源才会命中。
- `LoadFromStreamingAssetsPath`：同样把模块名转成相对路径，再拼到 `Application.streamingAssetsPath` 下读文件。Android 真机走 `WWW`，其它平台走 `File.ReadAllBytes`。它优先级最低，并且已被标成过时路径。

#### 3. `LoadBuiltinLib` 怎么用

它不读磁盘上的 `.lua` 文件，而是按模块名查 `LuaEnv.buildin_initer`，把预先登记的 native / PInvoke 初始化函数交给 `require`。

```csharp
// Assets/XLua/Src/StaticLuaCallbacks.cs
if (self.buildin_initer.TryGetValue(builtin_lib, out initer))
{
    LuaAPI.lua_pushstdcallcfunction(L, initer);
}
```

登记入口是 `LuaEnv.AddBuildin(name, initer)`：

- `name` 必须和 `require("name")` 一致；
- `initer` 必须是带 `[MonoPInvokeCallback]` 的静态 `LuaCSFunction`；
- 命中后，`require` 得到的是这个 C 函数，由它往当前 `lua_State` 里打开对应扩展。

`LuaEnv` 构造函数自己登记了：

```csharp
AddBuildin("socket.core", StaticLuaCallbacks.LoadSocketCore);
AddBuildin("socket", StaticLuaCallbacks.LoadSocketCore);
AddBuildin("CS", StaticLuaCallbacks.LoadCS);
```

本项目 `XLuaMgr.RegisterAll` 继续登记：

```csharp
luaEnv.AddBuildin("pb", XLua.LuaDLL.Lua.LoadProtobuf);
luaEnv.AddBuildin("pbBuffer", XLua.LuaDLL.Lua.LoadPbBuffer);
luaEnv.AddBuildin("sqlite", XLua.LuaDLL.Lua.LoadSqlite);
luaEnv.AddBuildin("CJson", XLua.LuaDLL.Lua.LoadCJson);
luaEnv.AddBuildin("lpeg", XLua.LuaDLL.Lua.LoadLpeg);
```

因此 Lua 里写 `require("pb")`、`require("CJson")`、`require("socket.core")` 时，会先命中 `LoadBuiltinLib`，直接打开对应 native 库，而不会去 `Resources` 或自定义 loader 找 `pb.lua`。

`AddBuildin("CS", LoadCS)` 比较特殊：`LoadCS` 从 registry 取出 C# 命名空间表。构造函数稍后还会用 `init_xlua` 给全局 `CS` 设元表。`require("CS")` 能走到这条 builtin 路径，但日常访问一般是全局 `CS.xxx`，不是靠 `require("CS")`。

和 `AddLoader` 的分工是：

```text
AddBuildin + LoadBuiltinLib
    └── require 名字 -> 已登记的 native / PInvoke 打开函数

AddLoader + LoadFromCustomLoaders
    └── require 名字 -> 自定义读出的 Lua 源码 / 字节码
```

### 修正版分析结论

> 这四个函数都是 `require` 的 searcher，不是一次性把库装进虚拟机。`LoadBuiltinLib` 查 `buildin_initer`，把 `AddBuildin` 登记的 native 初始化函数交给 `require`；本项目用它加载 `pb`、`sqlite`、`CJson`、`lpeg`、`socket` 等内嵌 C 库。`LoadFromCustomLoaders` 走 `AddLoader` 自定义读脚本。`LoadFromResource` 从 `Resources` 读 `.lua`。`LoadFromStreamingAssetsPath` 插在查找链末尾，从 `StreamingAssets` 读文件，且已标过时。查找顺序是：preload → builtin → custom loader → Resources → Lua 默认 path/cpath → StreamingAssets。

### 源码

- `Assets/XLua/Src/LuaEnv.cs`
- `Assets/XLua/Src/StaticLuaCallbacks.cs`
- `Assets/Scripts/GameEngine/Manager/XLuaMgr.cs`

## 2026-08-18：AddBuildin 只登记，真正加载由 require 触发

### 对原分析的审查

这个判断的主干是对的：`AddBuildin` 本身不打开 native 库，只是把 `name -> initer` 放进当前 `LuaEnv.buildin_initer`。真正执行 `initer` 的常见路径，确实是业务 Lua 里第一次 `require(name)`。

需要补三处边界，避免把“业务侧决定时机”说得过宽。

#### 1. `AddBuildin` 只登记，不加载

```csharp
public void AddBuildin(string name, LuaCSFunction initer)
{
    if (!Utils.IsStaticPInvokeCSFunction(initer))
    {
        throw new Exception("initer must be static and has MonoPInvokeCallback Attribute!");
    }
    buildin_initer.Add(name, initer);
}
```

这里没有调用 `initer`，也没有碰 `lua_State`。`LoadBuiltinLib` 之后被 `require` 点到时，才按名字取出这个函数并压栈。

本项目的登记发生在 `XLuaMgr.RegisterAll`：`pb`、`pbBuffer`、`sqlite`、`CJson`、`lpeg`。`LuaEnv` 构造函数里还会登记 `socket`、`socket.core`、`CS`。

#### 2. 触发条件是 `require`，本项目确实由业务 Lua 发起

`require` 先查 `package.loaded`。未缓存时才遍历 searcher。`LoadBuiltinLib` 命中后返回的是 C 函数，Lua 再调用它完成打开。

本项目里能对上的业务触发点包括：

- `require("pb")`：`Product/Lua/Framework/Net/Network.lua`、`Product/Lua/TurnBattle/Util/BattleActionTypeUtil.lua` 等
- `require("pbBuffer")`：`Product/Lua/Framework/Net/Network.lua`
- `require("sqlite")`：`Product/Lua/Utils/SqliteHelper.lua`
- `require("CJson")`：`Product/Lua/LuaInit.lua`、`Product/Lua/Framework/LuaExt/cjson.lua`
- `require("lpeg")`：`Product/Lua/Framework/LuaExt/re.lua` 等
- `require("socket")`：`Product/Lua/Framework/Utils/Time.lua`

所以“这个项目的触发是在 Lua 里 `require(name)`”这句话，对上述 builtin 成立。

#### 3. 时机不完全等于“业务想什么时候就什么时候”

更准确的说法是：

> 加载时机由第一次成功的 `require(name)` 决定，并且受 `package.loaded` 缓存约束。

具体限制：

- 必须先 `AddBuildin`，再 `require`。本项目是 `new LuaEnv()` 后立刻 `RegisterAll`，再跑业务 Lua，所以正常启动不会颠倒。
- 同一个 `LuaEnv` 里，同名模块只打开一次；后续 `require` 直接返回 `package.loaded` 里的结果。
- 触发方不一定是“业务模块”。任何 Lua 代码、C# 的 `DoString("require('pb')")`、别的库的内部 `require`，只要名字对上，都会走同一条 searcher。
- 没人 `require` 就不会加载。`AddBuildin("CS", LoadCS)` 就是这种：项目里没有 `require("CS")`，日常用的是全局 `CS` 表。
- 这是 `require` 协议，不是 XLua 另做的业务调度器。业务侧决定的是“何时第一次 require 这个名字”，不是单独再调一次 C# 加载 API。

### 修正版分析结论

> `AddBuildin` 只在当前 `LuaEnv` 的 `buildin_initer` 里登记 `name -> initer`，不执行加载。真正打开 builtin 的常见路径是第一次 `require(name)`：searcher 命中 `LoadBuiltinLib` 后调用该 `initer`。本项目的 `pb`、`sqlite`、`CJson`、`lpeg`、`socket` 都是这条路径。时机由第一次 `require` 决定，并被 `package.loaded` 缓存；不是业务再调一次独立的 C# 加载接口。没人 `require` 的登记项，例如 `CS`，会一直只登记不加载。

### 源码

- `Assets/XLua/Src/LuaEnv.cs`
- `Assets/XLua/Src/StaticLuaCallbacks.cs`
- `Assets/Scripts/GameEngine/Manager/XLuaMgr.cs`
- `Product/Lua/LuaInit.lua`
- `Product/Lua/Framework/Net/Network.lua`
- `Product/Lua/Utils/SqliteHelper.lua`

## 2026-08-18：xluaL_loadbuffer 拷贝语义与共享 byte[]

### 讨论结论

目标是省 C# 托管分配和 GC 峰值。Lua 里的 `Proto` 是虚拟机执行所需，不在范围内。

真机链：`AddLoader` → `require` 命中 `LoadFromCustomLoaders` → `XLuaMgr.CustomLoader` → `ResMgr.GetLuaFile` → `LoadTextBytes("LDt/xxx.bytes")` → `xluaL_loadbuffer`。

一次 `require` 叠四层：

```text
Lua AB（LZ4，按目录前缀多文件一包）
    └── AssetBundle + TextAsset 常驻（NeedDisposeLua 只减引用，未 Unload(true)）
          └── text.bytes 每次 new 一份托管数组
                └── xluaL_loadbuffer 解析进 Lua Proto
```

`package.loaded` 缓存的是模块返回值，不是源字节。

#### `xluaL_loadbuffer` 不长期持有 C# `byte[]`

P/Invoke 只在本次调用期间 pin 住数组。native 经 `getS` 临时取指针，`lua_load` 把文本或 `luac` 二进制解析进自有 `Proto`（`memcpy` 到 `f->code`、常量表、字符串）。返回后 Lua 不再引用输入缓冲，覆盖复用安全。

因此主线程串行 `require` 下，解密到一块共享 `byte[]` 再 `loadbuffer` 成立。

#### 现在 C# 侧在分配什么

`LoadTextBytes` 直接 `return text.bytes`。每次访问都 new 托管数组；`loadbuffer` 返回后可 GC，不是常驻双缓存。问题是按文件数堆积短命分配：中位数约 3KB 打普通堆；≥85KB 进 LOH。LDt 约 3877 个预编译文件、合计约 69MB，≥1MB 的 14 个，最大 `i18n_*` 约 2–4MB。69MB 是编辑器全量，不是运行时同时常驻。

`NeedDisposeLua` 减的是 AB / `TextAsset` 引用，和这份瞬时数组不是同一笔账。多文件一包时，每个 `require` 都 `Unload(true)` 会反复开 AB，应按整包用完再卸。

#### 共享缓冲怎么才算落地

数据必须直接读进或解密进共享数组，再把**有效长度**交给 `loadbuffer`。返回后覆盖复用，C# 常驻就这一块，高水位约等于最大单文件（现在约 4MB）。

不能再走 `text.bytes` / `File.ReadAllBytes`：两者先 new 一份，再拷进池子是两次分配。应用 `FileStream.Read`、解密输出，或 `TextAsset.GetData<byte>()` / `xluaL_loadbuffer(IntPtr, size)` 读 native 指针。现有 `LoadFromCustomLoaders` 传 `bytes.Length`，池化数组必须改接口带回长度。初始 1024 偏小，按最大预编译文件扩容。并发写不安全。

预编译加密、源码不进 bundle 是打包策略，和拷贝语义独立。那样还能去掉 AB / `TextAsset` 常驻，但换来按文件 IO、解密 CPU、以及不走现有 LDt AB 的热更。只盯 C# GC 峰值时不必先改打包。

相对当前 bundle 路径，这不是数量级常驻下降，是消掉每次 `new byte[]`，尤其是 i18n 的 LOH 分配。说“提升很大”不成立。

### 修正版分析结论

> `xluaL_loadbuffer` 只在本次解析期间读传入缓冲，拷贝的是 Lua `Proto`，返回后不持有 C# `byte[]`。主线程串行下共享数组合理，能消掉 `text.bytes` / `ReadAllBytes` 的短命分配和 LOH 峰值；必须直写共享缓冲并传有效长度。`package.loaded` 不缓存源字节。`NeedDisposeLua` 未 `Unload(true)`，AB / `TextAsset` 常驻是另一笔账。

### 源码

- `Assets/XLua/Src/LuaEnv.cs`
- `Assets/XLua/Src/LuaDLL.cs`
- `Assets/XLua/Src/StaticLuaCallbacks.cs`
- `Assets/Scripts/GameEngine/Manager/XLuaMgr.cs`
- `Assets/Scripts/GameEngine/Manager/ResMgr.cs`
- `Assets/Scripts/GameEngine/Manager/ResMgrUtils.cs`
- `Assets/Scripts/GameEngine/Manager/RefMgr.cs`
- `Assets/Scripts/GameEngine/Resource/AssetBundleManager.cs`
- `Assets/BundleResources/Confs/bundle.txt`
- `F:/p01/Projects/P01/SLGClient/xLuaLibs/build/xlua.c`
- `F:/p01/Projects/P01/SLGClient/xLuaLibs/build/lua-5.3.5/src/lauxlib.c`
- `F:/p01/Projects/P01/SLGClient/xLuaLibs/build/lua-5.3.5/src/lapi.c`
- `F:/p01/Projects/P01/SLGClient/xLuaLibs/build/lua-5.3.5/src/ldo.c`
- `F:/p01/Projects/P01/SLGClient/xLuaLibs/build/lua-5.3.5/src/lundump.c`
- `F:/p01/Projects/P01/SLGClient/xLuaLibs/build/lua-5.3.5/src/lzio.c`

## 2026-08-18：`Global.Get<Action>("OnUpdate")` 对应的 Lua 函数

### 讨论结论

```csharp
_mainUpdate = _luaEnv.Global.Get<Action>("OnUpdate");
```

取的是当前 `LuaEnv` 全局表 `_G` 上名为 `OnUpdate` 的函数。`KSGame.Update` 每帧调 `XLuaMgr.OnUpdate()`，后者先 `_luaEnv.Tick()`，再 `MainUpdate?.Invoke()`。

仓库里**没有**这个全局函数。搜不到 `function OnUpdate`、`_G.OnUpdate`、`GD.GVar/LVar("OnUpdate", ...)`。`Init.lua` / `LuaInit.lua` / `Main.lua` 也没有往 `_G` 挂 `OnUpdate`。

`LuaTable.Get` 读到 `nil` 时，引用类型 `Action` 得到 `null`，`_mainUpdate` 会被缓存成 `null`，`?.Invoke()` 成为空操作。第一次取值后不再重绑。

本项目真正的 Lua 帧循环是 `Behaviour/GameUpdate`：`su:load()` 里 `GameUpdate.Create()` → `LuaBehaviour` 挂到 `KSGame` 的 GameObject 上，取 Lua 表的 `Update` / `LateUpdate` / `FixedUpdate`。业务通过 `GameUpdate.Inst():AddUpdate(...)` 注册，例如 `su.Scheduler.UpdateFast`、`SceneManager.OnUpdate`。那些 `Xxx:OnUpdate` 是各模块方法，不是 `_G.OnUpdate`。

### 修正版分析结论

> C# 绑定的是 `_G.OnUpdate`。当前工程没有定义它，这条委托是空的。Lua 每帧逻辑走 `LuaBehaviour` → `GameUpdate:Update()`，与 `XLuaMgr.MainUpdate` 不是同一条路径。

### 源码

- `Assets/Scripts/GameEngine/Manager/XLuaMgr.cs`
- `Assets/Scripts/KSGame.cs`
- `Assets/Scripts/GameEngine/Lua/LuaBehaviour.cs`
- `Assets/XLua/Src/LuaTable.cs`
- `Product/Lua/Init.lua`
- `Product/Lua/Common/su.lua`
- `Product/Lua/Behaviour/GameUpdate.lua`

## 2026-08-18：LuaBehaviour 问题与替换模板

### 现有问题

`Assets/Scripts/GameEngine/Lua/LuaBehaviour.cs` 用 C# `MonoBehaviour` 转发 Lua 表上的同名方法。调用方是 `GameUpdate.Create()` 和 `Map.lua` 的 `LuaBehaviour.Create`。Lua 约定：模块表有 `New(controller)`，实例方法用冒号（`function GameUpdate:Update()`）。

源码事实：

- `AddComponent` 时 Unity 先调一次 `Awake`，此时 `LuaPath` 仍为空，被跳过；随后再手动 `Awake()`。能跑，但依赖这个时序。
- 每帧 `luaUpdate?.Call(_cacheTable)`：每次跨语言、按对象传参。`Update` / `LateUpdate` / `FixedUpdate` 只要类里有方法，Unity 就会调，即使 Lua 没实现。
- 每个实例的 `Update` 都 `GetKeyDown(Escape)`。
- `LuaFunction` / `LuaTable` 在 `OnDestroy` 不 `Dispose`，重启靠 `DisposeLuaTable`，但 `BehaviourList` 从未 `Add`，这个清理是空转。
- `CreateObjs` 以 prefab 名为键，同名不能两份；`GetBehaviour` 直接索引，没有会抛。
- `GCHandle` 从未调用；若挂上会在行为脚本里 `GC.Collect` + `UnloadUnusedAssets`。

### 模板要点

热路径改成生成委托：`Action<LuaTable>` / `Action<LuaTable, bool>`（需进 `CSharpCallLua`）。调用时仍传入 `self`，兼容冒号方法。只在 Lua 有对应函数时绑定；`OnDestroy` 释放表和委托。`Bind` 代替二次 `Awake`。登记改用存活列表。不要把全局 GC 放进这个组件。

完整模板：`Doc/LuaBehaviour.Template.cs`。不直接改现网脚本。

### 修正版分析结论

> 现版能工作，但帧循环走 `LuaFunction.Call`，引用不释放，静态登记表是死的。替换方向是：生成委托 + 显式 `Bind` + `OnDestroy` 释放 + 存活列表。Lua 侧 `New(controller)` 和冒号方法不用改。

### 源码

- `Assets/Scripts/GameEngine/Lua/LuaBehaviour.cs`
- `Assets/Scripts/GameEngine/Manager/XLuaMgr.cs`
- `Product/Lua/Behaviour/GameUpdate.lua`
- `Product/Lua/Map/Map.lua`
- `Assets/Editor/XLuaCodeGenConfig.cs`

## 2026-08-18：Lua 访问 C# 属性与两层对象缓存

### 对原分析的审查

大方向对：`ObjectTranslatorPool` 用 `L` 找回当前 `LuaEnv` 的 `ObjectTranslator`；`FastGetCSObj(L, 1)` 把栈上 userdata 还原成 C# 对象；`Push` 再把结果送回 Lua，过程中会碰对象缓存。

需要拆开的是：**注册**、**Lua→C# 取值**、**C#→Lua 推值** 是三步；`objects` 在 getter 里通常已经有了，不是第一次读属性才建。`gameObject` 这个属性还会命中“推回去的就是自己”。

#### 1. `RegisterFunc` 发生在类型第一次注册，不是每次访问

`UnityEngineGameObjectWrap.__Register` 由 `DelayWrapLoader` 在该类型第一次用到时调用。`BeginObjectRegister` 在栈上准备四张表：元表、方法表、getter 表、setter 表。

```csharp
Utils.RegisterFunc(L, Utils.GETTER_IDX, "gameObject", _g_get_gameObject);
```

`GETTER_IDX = -2`，把名字 `"gameObject"` 和 C 函数 `_g_get_gameObject` 写进 getter 表。`EndObjectRegister` 用 `gen_obj_indexer` 做成元表 `__index`：先查方法表，再查 getter 表。

之后 Lua 写 `go.gameObject`，才走 `__index` → 调 `_g_get_gameObject`，栈底（index 1）是 `go` 那个 userdata。

#### 2. getter 里实际做了什么

```csharp
ObjectTranslator translator = ObjectTranslatorPool.Instance.Find(L);
UnityEngine.GameObject gen_to_be_invoked = (UnityEngine.GameObject)translator.FastGetCSObj(L, 1);
translator.Push(L, gen_to_be_invoked.gameObject);
```

- `Find(L)`：`xlua_gl(L)` → 全局状态 → 该 `LuaEnv` 的 translator。
- `FastGetCSObj`：`xlua_tocsobj_fast` 读 userdata 里那颗 `int`（C# 池下标），再 `objects.TryGetValue` 取出托管对象。
- `Push`：把 `GameObject.gameObject` 的返回值推回 Lua。Unity 上这就是 `self`。

`xlua_tocsobj_fast` 不校验 xLua 元表标记，只认 userdata 里的 int。wrap 生成代码走这条快路径。

#### 3. 两层缓存，方向相反

userdata **不内嵌** C# 对象，只存池下标。

```text
C#  ObjectPool objects     index → object
    reverseMap             object → index   （引用类型；值类型不进这张表）

Lua  registry[cacheRef]    index → userdata （弱引用 value，__mode = "v"）
```

`cacheRef` 在 `ObjectTranslator` 构造时建成弱表。

**Lua → C#（Get）** 只读 `objects`。能进 getter，说明这个 userdata 当初 `Push` 过，池里已有条目。不是“第一次 Get 没有 cache”。

**C# → Lua（Push）** 才可能写入：

```text
reverseMap 已有该对象？
    └── xlua_tryget_cachedud：弱表里 userdata 还在 → 直接复用，return
没有，或弱表已被 GC 清掉
    └── addObject：objects.Add + reverseMap[obj] = index
    └── xlua_pushcsobj：new userdata 写入 index，need_cache 时再 cacheud
```

所以“`xlua_pushcsobj` 之前再缓存一次”应对到 `addObject`（C# 池 + 反向表）。`xlua_pushcsobj` 里的 `cacheud` 是第二层：Lua 弱表。顺序是先 C# 池，再推 userdata，再记弱表。

值类型 `needcache = false`，每次 `Push` 新 userdata，不进 `reverseMap` / 弱表。

#### 4. 用 `go.gameObject` 走一遍

假定 `go` 已经在 Lua 里（例如 `GameObject.Find` 的返回值）。那一次 `Push` 已经写好 `objects`、`reverseMap`、弱表。

再读 `go.gameObject`：

1. `__index` 调 `_g_get_gameObject`；
2. `FastGetCSObj` 用已有下标取出同一个 `GameObject`；
3. `.gameObject` 仍是它自己；
4. `Push` 命中 `reverseMap` + `xlua_tryget_cachedud`，把原来的 userdata 再压栈；
5. **不会** `addObject`，也 **不会** 再走 `xlua_pushcsobj`。

第一次把某 `GameObject` 送进 Lua，发生在更早的那次 `Push`（方法返回值、C# 传参等），不是这次属性读取。

若弱表已被 GC 清掉、C# 对象还在：`reverseMap` 仍有下标，`tryget_cachedud` 失败，会 `addObject` 拿到**新**下标，再 `xlua_pushcsobj` 做新 userdata。旧下标等 `__gc` 从 `objects` 摘掉。

### 修正版分析结论

> `RegisterFunc` 只在 wrap 注册时把 getter 挂进元表 `__index`。访问 `go.gameObject` 时，`FastGetCSObj` 用 userdata 内的池下标从已有 `objects` 取出 C# 对象，不会在这里“第一次建缓存”。`Push` 才负责缓存：先 `addObject`（`objects` + `reverseMap`），再 `xlua_pushcsobj` 建 userdata 并写入 Lua 弱表 `cacheRef`。`GameObject.gameObject` 返回自身，第二次 `Push` 复用原 userdata。两层缓存的分工是：C# 池还原对象，Lua 弱表保证同一引用类型对应同一 userdata。

### 源码

- `Assets/XLua/Gen/UnityEngine_GameObjectWrap.cs`
- `Assets/XLua/Src/Utils.cs`
- `Assets/XLua/Src/ObjectTranslator.cs`
- `Assets/XLua/Src/ObjectPool.cs`
- `Assets/XLua/Src/ObjectTranslatorPool.cs`
- `F:/p01/Projects/P01/SLGClient/xLuaLibs/build/xlua.c`
