# 06 · Native 与构建

> C# 经 `LuaDLL` P/Invoke 进入 `xlua` 动态库；库由 `build/` 下 CMake + 平台脚本产出。

## 构建与部署图

```mermaid
flowchart TB
    CMAKE["build/CMakeLists.txt<br/>project XLua"]
    OPT["USING_LUAJIT / GC64<br/>LUA_VERSION / UINT_ESPECIALLY"]
    SRC["xlua.c + i64lib.c<br/>+ memory_leak_checker.c"]
    LUA["lua-5.3.x / 5.4.x<br/>或 luajit-2.1"]
    SOCK["luasocket 可选"]
    SCRIPTS["make_*.sh / make_*.bat"]
    OUT["libxlua.so / .dylib / .a<br/>xlua.dll / .bundle"]
    PLUG["Assets/Plugins/{Android,iOS,x86_64,...}"]

    CMAKE --> OPT
    CMAKE --> SRC
    CMAKE --> LUA
    CMAKE --> SOCK
    SCRIPTS --> CMAKE
    CMAKE --> OUT
    OUT --> PLUG
    PLUG --> PInvoke["LuaDLL P/Invoke"]
    PInvoke --> LuaEnv
```

## 源码节点

| 节点 | 路径 | 说明 |
|------|------|------|
| 桥接 C | `build/xlua.c` | 注册、扩展 API、与 Lua state 交互 |
| 64 位整数 | `build/i64lib.c` / `i64lib.h` | 无精度损失 int64/uint64 |
| 泄漏检测 | `build/memory_leak_checker.c` | 辅助诊断 |
| CMake | `build/CMakeLists.txt` | 主工程 |
| 工具链文件 | `build/cmake/` | Android/iOS 等 |
| Lua 源 | `build/lua-5.3.*`、`lua-5.4.1` | 可选版本 |
| LuaJIT | `build/luajit-2.1.0b*` | JIT 路径 |
| Socket | `build/luasocket/` | 第三方库示例 |
| WebGL | `WebGLPlugins/` | 源码进 Unity WebGL 编译 |

## CMake 关键选项

```mermaid
flowchart LR
    OPT["CMake options"]
    OPT --> LJ["USING_LUAJIT"]
    OPT --> GC["GC64"]
    OPT --> UV["UINT_ESPECIALLY"]
    OPT --> LC["LUAC_COMPATIBLE_FORMAT"]
    OPT --> VER["LUA_VERSION 默认 5.3.5"]
```

## 平台产物映射

```mermaid
flowchart TB
    Build["build 脚本"]
    Build --> Android["Android .so"]
    Build --> iOS["iOS .a + bitcode"]
    Build --> Win["Win32/64 dll"]
    Build --> OSX["osx bundle / silicon dylib"]
    Build --> Linux["linux32/64 .so"]
    Build --> UWP["UWP dll"]
    Build --> OHOS["ohos"]
    Build --> NX["nx64"]

    Android --> P1["Assets/Plugins/Android"]
    iOS --> P2["Assets/Plugins/iOS"]
    Win --> P3["Assets/Plugins/x86 · x86_64"]
    OSX --> P4["Assets/Plugins/xlua.bundle · arm64"]
    UWP --> P5["Assets/Plugins/WSA"]
```

| 平台目录 | 产物形态 |
|----------|----------|
| Android | `.so`（v7a/v8a/x86 等） |
| iOS | `.a` + 辅助 cpp |
| macOS | `xlua.bundle` / arm64 dylib |
| Windows | `x86` / `x86_64` dll |
| WSA/UWP | dll |
| WebGL | `WebGLPlugins` 源码编译 |

## 脚本命名规律（部分）

```mermaid
graph LR
    S["make_ 前缀"]
    S --> A["android_lua53 / luajit / arm64"]
    S --> I["ios_lua53 / lua54 / luajit"]
    S --> O["osx / osx_silicon · lua53/54/luajit"]
    S --> W["win32/win64 · lua53/luajit/gc64"]
    S --> L["linux32/64 · lua53/luajit/lua54"]
```

## 与 C# 的接口面

```mermaid
flowchart LR
    CS["LuaDLL.cs"]
    API["lua_* / xlua_* 导出"]
    C["xlua.c"]
    VM["Lua / LuaJIT"]

    CS -->|DllImport| API
    API --> C
    C --> VM
```

`LuaEnv` 构造时会校验 `xlua_get_lib_version()` 与 `LIB_VERSION_EXPECT` 一致。

## 增删第三方 Lua 库

文档：`Assets/XLua/Doc/XLua增加删除第三方lua库.md`

```mermaid
flowchart TB
    Add["加入 .c/.h 到 build"]
    CM["改 CMakeLists 纳入编译"]
    Reg["在 xlua 初始化中 luaopen_*"]
    CS["可选：C# AddBuildin 暴露"]
    Add --> CM --> Reg --> CS
```

## 上一篇 / 下一篇

← [05 · Hotfix 热补丁](05-Hotfix热补丁.md) · → [07 · 工具链](07-工具链.md)
