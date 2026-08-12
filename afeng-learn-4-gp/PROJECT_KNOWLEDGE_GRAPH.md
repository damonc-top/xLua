# xLua Project Knowledge Graph

## Scope

- Snapshot: the checked-out repository rooted at this file.
- Excluded from collection and graph evidence: `afeng-learn/` and `afeng-learn1/`.
- Local/generated build state is not treated as source-of-truth: `Library/`, `Temp/`, `Logs/`, `obj/`, and `build/build_*`.
- `Assets/XLua/Gen/` is generated output and is ignored by Git.
- Unity project version: `2019.4.28f1`.

## Ontology

| Node kind | Meaning |
| --- | --- |
| Runtime | Managed or native code participating in Lua execution. |
| Boundary | A managed/native, Lua/CSharp, or build/package boundary. |
| Generator | Code or templates that produce runtime integration code. |
| Configuration | Attributes, static lists, macros, or platform switches that select behavior. |
| Artifact | Source, generated code, binary plugin, package, test fixture, or documentation output. |
| Workflow | Build, test, release, or documentation publication flow. |

| Relation | Meaning |
| --- | --- |
| `creates` | Owns lifecycle construction. |
| `calls` | Direct execution or API invocation. |
| `registers` | Adds a callable, type loader, metatable, or callback. |
| `bridges` | Converts data or control across a boundary. |
| `generates` | Produces source or metadata. |
| `injects` | Rewrites a managed assembly for hotfix dispatch. |
| `packages` | Places binaries into a distributable plugin layout. |
| `verifies` | Signs or validates executable Lua source. |

## Repository Topology

```mermaid
flowchart LR
    Consumer[Unity scenes or general CSharp application]

    subgraph Managed["Managed runtime: Assets/XLua/Src"]
        LuaEnv[LuaEnv]
        LuaAPI[LuaDLL.Lua PInvoke facade]
        Translator[ObjectTranslator]
        Callbacks[StaticLuaCallbacks]
        WrapCache[MethodWrapsCache]
        Casters[ObjectCheckers and ObjectCasters]
        LuaRefs[LuaBase LuaTable LuaFunction DelegateBridge]
        Memory[ObjectPool reverseMap translator pool]
        ValueTypes[CopyByValue RawObject]
    end

    subgraph Native["Native Lua boundary"]
        Plugin[xlua native plugin]
        BridgeC[build/xlua.c]
        LuaVM[Lua 5.3 Lua 5.4 or LuaJIT]
        LuaSocket[LuaSocket and i64 library]
    end

    subgraph Tooling["Editor and general tooling"]
        Config[Attributes and static configuration]
        Generator[CSObjectWrapEditor.Generator]
        Templates[Lua templates and TemplateEngine]
        Generated[Assets/XLua/Gen generated CSharp]
        Hotfix[Hotfix injector]
        General[General command-line tools]
    end

    subgraph Delivery["Packaging, validation, and docs"]
        Build[build CMake and platform scripts]
        Plugins[Assets/Plugins and plugin packages]
        Tests[Test UnitTest and PrefTest]
        Docs[docs/source to docs/public]
        CI[GitHub Actions and Travis CI]
    end

    Consumer --> LuaEnv
    LuaEnv --> LuaAPI --> Plugin
    Plugin --> BridgeC
    BridgeC --> LuaVM
    BridgeC --> LuaSocket
    LuaEnv --> Translator
    Translator --> Callbacks
    Translator --> WrapCache
    Translator --> Casters
    Translator --> LuaRefs
    Translator --> Memory
    Translator --> ValueTypes

    Config --> Generator
    Templates --> Generator
    Generator --> Generated
    Generated --> LuaEnv
    Generator --> Hotfix
    General --> Generator
    General --> Hotfix

    Build --> Plugins
    Plugins --> Plugin
    CI --> Build
    CI --> Tests
    Docs --> CI
```

## Core Runtime Graph

### Lua Environment Lifecycle

```mermaid
sequenceDiagram
    participant App as CSharp caller
    participant Env as LuaEnv
    participant API as LuaDLL.Lua
    participant Native as xlua plugin
    participant Tr as ObjectTranslator

    App->>Env: new LuaEnv()
    Env->>API: xlua_get_lib_version()
    Env->>API: luaL_newstate()
    API->>Native: PInvoke
    Env->>API: luaopen_xlua() and luaopen_i64lib()
    Env->>Tr: create translator and metatables
    Env->>Tr: OpenLib(xlua APIs)
    Env->>Env: register searchers and builtins
    Env->>Env: execute bootstrap Lua chunk
    Env->>Env: run generated LuaEnv initers
    App->>Env: DoString(), LoadString(), Global, Tick(), Dispose()
```

| Entity | Responsibility | Key sources |
| --- | --- | --- |
| `LuaEnv` | Owns one Lua state, bootstraps `CS` and `xlua`, manages script execution, loaders, GC, and disposal. | `Assets/XLua/Src/LuaEnv.cs` |
| `LuaDLL.Lua` | PInvoke facade for Lua APIs and xLua extension exports. Uses `xlua` or `__Internal` depending on platform. | `Assets/XLua/Src/LuaDLL.cs` |
| `build/xlua.c` | Native compatibility and bridge layer over Lua/LuaJIT. Exposes userdata, metatable, error, integer, struct, and CSharp callback APIs. | `build/xlua.c` |
| `ObjectTranslatorPool` | Resolves the translator from a native Lua state; supports one or multiple environments based on macros. | `Assets/XLua/Src/ObjectTranslatorPool.cs` |
| `LuaBase` | Shared registry-reference lifetime for `LuaTable`, `LuaFunction`, and delegate bridges. Finalizer work is deferred to `LuaEnv.Tick()`. | `Assets/XLua/Src/LuaBase.cs` |

### Lua Module Resolution

```mermaid
flowchart LR
    Require[Lua require]
    Searchers[Lua package searchers]
    Preload[Lua preload searcher]
    Builtin[LoadBuiltinLib]
    Custom[LoadFromCustomLoaders]
    Resources[LoadFromResource]
    Streaming[LoadFromStreamingAssetsPath]
    Chunk[Loaded Lua chunk]

    Require --> Searchers
    Searchers --> Preload
    Searchers --> Builtin
    Searchers --> Custom
    Searchers --> Resources
    Searchers --> Streaming
    Builtin --> Chunk
    Custom --> Chunk
    Resources --> Chunk
    Streaming --> Chunk
```

| Loader path | Registration and behavior |
| --- | --- |
| Builtin modules | `LuaEnv.AddBuildin()` registers `CS`, and conditionally `socket`/`socket.core`; `LoadBuiltinLib` services `require`. |
| Custom modules | `LuaEnv.AddLoader()` appends delegates. `LoadFromCustomLoaders` invokes them in registration order. |
| Unity resources | `LoadFromResource` resolves `Resources/<module path>.lua` outside `XLUA_GENERAL`. |
| Streaming assets | `LoadFromStreamingAssetsPath` is registered outside `XLUA_GENERAL`; the implementation marks it obsolete. |
| Signed modules | `SignatureLoader` wraps a custom loader and returns bytes only after RSA/SHA1 signature verification. |

### Lua to CSharp

```mermaid
flowchart LR
    Lua[Lua script]
    CS[CS namespace table]
    Import[ImportType and ImportGenericType]
    TypeId[ObjectTranslator.GetTypeId]
    Delay[DelayWrapLoader]
    GeneratedWrap[Generated __Register wrapper]
    Reflection[Utils.ReflectionWrap]
    Meta[Metatable dispatch]
    Dispatch[StaticLuaCallbacks]
    Cache[MethodWrapsCache]
    Cast[ObjectCheckers and ObjectCasters]
    CSharp[CSharp type member or delegate]

    Lua --> CS --> Import --> TypeId --> Delay
    Delay --> GeneratedWrap --> Meta
    Delay --> Reflection --> Meta
    Lua --> Meta --> Dispatch
    Dispatch --> Cache --> Cast --> CSharp
```

| Boundary mechanism | Relationship |
| --- | --- |
| `CS` namespace | The Lua bootstrap chunk creates a lazy namespace table. Access resolves a CSharp type through `xlua.import_type`. |
| Type registration | `ObjectTranslator.GetTypeId()` obtains a metatable. `TryDelayWrapLoader()` prefers a generated loader, otherwise uses runtime `CodeEmit` where supported or reflection wrapping. |
| Generated dispatch | Generated wrappers call `Utils.BeginObjectRegister`, `RegisterFunc`, `RegisterObject`, and class-register counterparts. |
| Reflection dispatch | `StaticLuaCallbacks` and `MethodWrapsCache` build/caches constructor, method, event, and delegate wrappers. |
| Conversion | `ObjectCheckers` selects compatible overloads. `ObjectCasters` converts Lua primitive, table, function, userdata, array, list, dictionary, class, struct, enum, delegate, and interface values. |
| CSharp object identity | `ObjectTranslator` stores objects in `ObjectPool`; `reverseMap` and native userdata cache preserve identity for reference types and enums. |

### CSharp to Lua

```mermaid
flowchart LR
    CSharp[CSharp caller]
    Table[LuaTable]
    Function[LuaFunction]
    Delegate[DelegateBridge]
    Interface[Generated or emitted interface bridge]
    PCall[lua_pcall]
    Lua[Lua function or table]

    CSharp --> Table --> Lua
    CSharp --> Function --> PCall --> Lua
    CSharp --> Delegate --> PCall --> Lua
    CSharp --> Interface --> PCall --> Lua
```

| API | Bridge behavior |
| --- | --- |
| `LuaTable` | Typed `Get`, `Set`, path access, enumeration, metatable access, and table-to-interface/value conversion. |
| `LuaFunction` | Typed `Action`/`Func` overloads and generic `Call`; pushes arguments through `ObjectTranslator` then calls Lua. |
| `DelegateBridge` | Adapts a Lua function to a CSharp delegate. `GenericDelegateBridge.cs` provides common generic signatures; generated bridges cover configured delegate signatures. |
| Interface bridge | A Lua table becomes a CSharp interface implementation. Generated `*Bridge` classes are registered by generated initers; editor/general fallback can emit one dynamically. |
| `CodeEmit` | Emits runtime delegate/interface/type wrappers only under its supported editor/general compilation conditions. |

### Memory and Value-Type Graph

```mermaid
flowchart LR
    ManagedObj[CSharp object]
    Pool[ObjectPool and reverseMap]
    Userdata[Native Lua userdata]
    LuaGC[Lua __gc callback]
    Collect[ObjectTranslator.collectObject]
    LuaRef[LuaBase registry reference]
    Queue[LuaEnv GC action queue]
    Tick[LuaEnv.Tick]
    Release[ReleaseLuaBase]

    ManagedObj --> Pool --> Userdata
    Userdata --> LuaGC --> Collect --> Pool
    LuaRef --> Queue --> Tick --> Release
```

| Concern | Implementation |
| --- | --- |
| Reference-type identity | `ObjectPool`, `reverseMap`, and native userdata cache avoid repeated wrapper creation. |
| Lua collection | Userdata `__gc` calls `StaticLuaCallbacks.LuaGC`, which removes the corresponding object-pool entry. |
| Managed wrapper collection | `LuaBase` finalization queues release work; `LuaEnv.Tick()` releases Lua registry references on the Lua-state owner thread. |
| Safe environment disposal | `LuaEnv.Dispose()` rejects disposal while a CSharp callback still owns a live `DelegateBridge`. |
| GC optimization | `CopyByValue`, generated `LuaWrapPusher`, generated `PackUnpack`, and native struct packing carry configured structs/enums without managed allocation. |
| Explicit raw typing | `XLua.Cast.RawObject` wrappers retain a requested boxed primitive type when a CSharp parameter is `object`. |

## Configuration and Code Generation Graph

```mermaid
flowchart LR
    Attr[Attributes and static config]
    Types[Configured CSharp types]
    GetCfg[Generator.GetGenConfig]
    Gen[Generator.GenAll]
    Templates[TemplateEngine plus Lua templates]
    Wrappers[CSharp wrappers]
    Bridges[Delegate and interface bridges]
    Value[Value-type packers]
    Register[XLuaGenAutoRegister]
    Link[link.xml custom generation]
    Runtime[LuaEnv and ObjectTranslator]

    Attr --> Types --> GetCfg --> Gen
    Templates --> Gen
    Gen --> Wrappers
    Gen --> Bridges
    Gen --> Value
    Gen --> Register
    Gen --> Link
    Wrappers --> Register --> Runtime
    Bridges --> Runtime
    Value --> Runtime
```

| Configuration | Generator effect | Runtime consequence |
| --- | --- | --- |
| `LuaCallCSharp` | Generates type wrappers and includes extension methods. | Lua accesses configured CSharp types through generated registrations. |
| `CSharpCallLua` | Generates delegate implementations and interface bridges. | CSharp uses Lua functions/tables as configured delegates/interfaces. |
| `GCOptimize` | Generates efficient push/get/update and packing code for structs/enums. | Reduces managed allocation for configured value types and arrays. |
| `AdditionalProperties` | Includes configured properties in value-type packing metadata. | Allows property-backed struct state to participate in optimized conversion. |
| `ReflectionUse` | Feeds custom `link.xml` generation. | Protects reflected types from IL2CPP stripping. |
| `DoNotGen` | Omits selected members from generated wrappers. | Those members use lazy reflection when accessed. |
| `BlackList` | Excludes selected members/overloads entirely. | Lua cannot access those members. |
| `Hotfix` | Selects types for assembly injection. | Selected methods receive hotfix dispatch points. |
| `GenPath` | Overrides generated-source output directory. | Changes where generated CSharp and `link.xml` are written. |
| `GenCodeMenu` | Runs an extension generator during `Generate Code`. | Enables custom text artifact generation. |

| Generator component | Responsibility | Key sources |
| --- | --- | --- |
| `CSObjectWrapEditor.Generator` | Reads configuration, analyzes members, runs templates, writes wrapper/bridge/register/value code, and invokes custom generators. | `Assets/XLua/Src/Editor/Generator.cs` |
| `TemplateEngine.LuaTemplate` | Parses `<% %>` templates, compiles the generated Lua program, and executes it with a `LuaTable` data model. | `Assets/XLua/Src/TemplateEngine/TemplateEngine.cs` |
| Wrapper templates | Emit CSharp member registration and direct marshalling code. | `Assets/XLua/Src/Editor/Template/` |
| `LuaRegister.tpl.txt` | Emits a static `LuaEnv.AddIniter()` registration path for generated wrappers and interface bridges. | `Assets/XLua/Src/Editor/Template/LuaRegister.tpl.txt` |
| `LinkXmlGen` | Uses the custom-generation API to emit `link.xml` from `ReflectionUse` plus `LuaCallCSharp`. | `Assets/XLua/Src/Editor/LinkXmlGen/LinkXmlGen.cs` |
| `XLuaGenerate` | General command-line generator that embeds templates and invokes `Generator.GenAll`. | `General/Src/XLuaGenerate.cs` |

## Hotfix Graph

```mermaid
flowchart LR
    Macro[HOTFIX_ENABLE]
    Config[Hotfix attribute or config list]
    DelegateGen[Generator.GenDelegateBridges]
    Injector[Hotfix injector with Mono.Cecil]
    Target[Target CSharp assembly]
    Bridge[DelegateBridge and HotfixDelegateBridge]
    IdMap[hotfix_id_map.lua.txt for IntKey]
    LuaPatch[Lua xlua.hotfix]
    Dispatch[Injected dispatch point]
    Original[Original CSharp method]

    Macro --> DelegateGen
    Config --> Injector
    DelegateGen --> Bridge
    Injector --> Target
    Injector --> IdMap
    LuaPatch --> Bridge
    LuaPatch --> Dispatch
    IdMap --> LuaPatch
    Target --> Dispatch
    Dispatch --> Bridge
    Dispatch --> Original
```

| Stage | Relationship |
| --- | --- |
| Enablement | `HOTFIX_ENABLE` enables the hotfix runtime and synchronization paths. |
| Selection | `HotfixConfig` gathers directly attributed types and `[Hotfix]` static fields/properties. |
| Preparation | `Generator.GenDelegateBridges()` generates delegate call implementations needed by injected method signatures. |
| Injection | The general-mode `Hotfix` implementation uses Mono.Cecil to rewrite selected assemblies, adding dispatch code and optional base proxies. |
| Editor integration | Unity editor flow delegates to the bundled injector tool; general flow exposes `XLuaHotfixInject`. |
| Runtime patching | The Lua bootstrap defines `xlua.hotfix`, which writes patch functions through `xlua.access` and enables private access. |
| IntKey mode | Injection emits `hotfix_id_map.lua.txt`; `xlua.util.auto_id_map()` maps type/method names to `HotfixDelegateBridge.Set(id, func)`. |
| Invocation | Injected code tests the hotfix slot and invokes the generated delegate bridge; absent patches retain original method execution. |
| iOS support | `Assets/Plugins/iOS/HotfixFlags.cpp` provides native hotfix-flag storage used by `HotfixDelegateBridge` on iOS. |

## Native Build and Release Graph

```mermaid
flowchart LR
    Sources[Lua sources LuaJIT LuaSocket xlua.c i64lib.c]
    CMake[build/CMakeLists.txt]
    Options[LUA_VERSION USING_LUAJIT GC64 LUAC_COMPATIBLE_FORMAT]
    Scripts[Platform make scripts]
    Binaries[libxlua.so xlua.dll libxlua.a bundle]
    Packages[plugin_lua53 plugin_lua54 plugin_luajit]
    UnityPlugins[Assets/Plugins]
    WebGL[WebGL xLua amalgamation]
    CI[GitHub workflows]
    Release[GitHub release archives]

    Sources --> CMake
    Options --> CMake
    CMake --> Scripts --> Binaries --> Packages
    Packages --> UnityPlugins
    Sources --> WebGL
    CI --> Scripts
    CI --> Packages --> Release
```

| Build node | Responsibility |
| --- | --- |
| `build/CMakeLists.txt` | Builds the `xlua` library from the selected Lua runtime, xLua native bridge, i64 support, LuaSocket, and optional platform/toolchain settings. |
| Lua variants | Default CMake Lua version is `5.3.5`; scripts also build Lua `5.4.1` and LuaJIT variants. |
| Platform scripts | Package platform binaries into `plugin_lua53`, `plugin_lua54`, or `plugin_luajit` plugin layouts. |
| `Assets/Plugins` | Unity-consumable binaries for Android, iOS, macOS, Windows, WSA, and Unix-style desktop targets. |
| `Assets/Plugins/WebGL/xlua_webgl.cpp` | Compiles an embedded WebGL translation unit from `WebGLPlugins/` Lua/xLua sources. |
| `build/xlua.c` | Normalizes Lua 5.1/5.3+ API differences and exposes xLua-specific exports consumed by `LuaDLL.cs`. |
| `.github/workflows/build.yml` | Builds platform plugin artifacts when native build sources/workflow change. |
| `.github/workflows/publish.yml` | Manual release workflow that aggregates plugin artifacts and uploads LuaJIT/Lua 5.3/Lua 5.4 archives. |
| `.travis.yml` | Legacy general-mode build, generation, and unit-test sequence. |

## General Distribution and Security Tools

```mermaid
flowchart LR
    RuntimeSrc[Assets/XLua/Src runtime source]
    Premake[General/premake5.lua]
    Mini[XLua.Mini.dll]
    Native[xlua native library]
    App[General CSharp application]
    Generate[XLuaGenerate]
    Inject[XLuaHotfixInject]
    Key[KeyPairsGen]
    Sign[FilesSignature]
    Verify[SignatureLoader]

    RuntimeSrc --> Premake --> Mini
    Native --> App
    Mini --> App
    Generate --> RuntimeSrc
    Inject --> App
    Key --> Sign --> Verify
```

| Tool | Role |
| --- | --- |
| `XLua.Mini` | General CSharp runtime build compiled with `XLUA_GENERAL`. |
| `XLuaGenerate` | Generates wrappers from one or more compiled assemblies. |
| `XLuaHotfixInject` | Builds hotfix configuration from the target assembly and runs assembly injection. |
| `KeyPairsGen` | Creates RSA key material for the signing workflow. |
| `FilesSignature` | Prepends RSA/SHA1 signatures to Lua files in a directory tree. |
| `SignatureLoader` | Verifies a signed Lua payload before supplying it to a `LuaEnv.CustomLoader`. |

## Validation, Examples, and Documentation

```mermaid
flowchart LR
    Unit[Test/UnitTest]
    LuaCases[StreamingAssets Lua test suites]
    GeneralTests[General unit-test executables]
    Perf[Test/PrefTest]
    Examples[Assets/XLua/Examples]
    Tutorial[Assets/XLua/Tutorial]
    SourceDocs[Assets/XLua/Doc and docs/source]
    Hexo[Hexo]
    PublicDocs[docs/public]

    Unit --> LuaCases
    GeneralTests --> LuaCases
    Perf --> Examples
    Examples --> Tutorial
    SourceDocs --> Hexo --> PublicDocs
```

| Area | Coverage |
| --- | --- |
| `Test/UnitTest` | Lua-to-CSharp, reflection fallback, CSharp-to-Lua, generated-code behavior, Lua test harnesses, and platform-specific resource paths. |
| `Test/PrefTest` | Performance scenarios for CSharp-to-Lua, Lua-to-CSharp, callbacks, construction, and value types. |
| `01_Helloworld` | Minimal `LuaEnv`, `DoString`, and disposal flow. |
| `02_U3DScripting` and `03_UIEvent` | Lua-driven Unity behavior, isolated Lua environments, injected values, and UI callbacks. |
| `04_LuaObjectOrented` to `07_AsyncTest` | Delegates/interfaces, no-GC patterns, coroutines, and callback-to-coroutine adaptation. |
| `08_Hotfix` and `14_HotfixAsyncAwait` | Basic hotfix dispatch and hotfixing async/await methods. |
| `09_GenericMethod` to `13_BuildFromCLI` | Generic invocation, signed loading, raw-object typing, value-type Lua implementation, and command-line build flow. |
| `Assets/XLua/Doc` | Source documentation for features, configuration, hotfix, signatures, bytecode compatibility, and generator extension. |
| `docs/source` | Hexo source/theme; `docs/public` is the generated static documentation site. |

## Change Impact Map

| Change target | Primary graph neighbors to inspect |
| --- | --- |
| Lua execution, errors, or GC | `LuaEnv`, `LuaDLL.cs`, `LuaBase`, `ObjectTranslator`, `StaticLuaCallbacks`, `build/xlua.c`. |
| Lua-to-CSharp member access | `ObjectTranslator`, `StaticLuaCallbacks`, `MethodWrapsCache`, `ObjectCasters`, `Utils`, wrapper templates, generated code. |
| CSharp-to-Lua delegates/interfaces | `ObjectCasters`, `DelegateBridge`, `GenericDelegateBridge`, `CodeEmit`, delegate/interface templates, `CSharpCallLua` config. |
| Value-type allocation/performance | `CopyByValue`, `ObjectTranslator`, `LuaWrapPusher.tpl.txt`, `PackUnpack.tpl.txt`, `build/xlua.c`, `GCOptimize` config. |
| Type visibility or IL2CPP stripping | `LuaCallCSharp`, `ReflectionUse`, `DoNotGen`, `BlackList`, `Generator`, `LinkXmlGen`, generated `link.xml`. |
| Hotfix behavior | `GenAttributes`, `Generator`, `Hotfix.cs`, `General/Src/XLuaHotfixInject.cs`, `DelegateBridge`, `Assets/XLua/Resources/xlua/util.lua.txt`, iOS hotfix flags. |
| Native platform support | `build/CMakeLists.txt`, platform scripts, `build/xlua.c`, `WebGLPlugins`, `Assets/Plugins`, GitHub native-build workflow. |
| General CSharp support | `General/premake5.lua`, `XLUA_GENERAL` branches, `XLua.Mini`, `XLuaGenerate`, `XLuaHotfixInject`. |
| Lua module loading/security | `LuaEnv`, `StaticLuaCallbacks`, `SignatureLoader`, `FilesSignature`, `KeyPairsGen`, resource/streaming asset placement. |
| Documentation site | `docs/source`, Hexo configuration/theme, `docs/public`; keep source and generated output aligned. |

## High-Value Entry Points

| Entry point | Start here when investigating |
| --- | --- |
| `Assets/XLua/Src/LuaEnv.cs` | Environment creation, bootstrap, searchers, execution, GC, and disposal. |
| `Assets/XLua/Src/ObjectTranslator.cs` | Object identity, type loading, conversion, metatables, and delegate/interface adaptation. |
| `Assets/XLua/Src/StaticLuaCallbacks.cs` | Native-to-managed callbacks, loaders, `CS` type import, and `xlua` API implementation. |
| `Assets/XLua/Src/Editor/Generator.cs` | Configuration discovery and all built-in code-generation stages. |
| `Assets/XLua/Src/Editor/Hotfix.cs` | Hotfix selection and assembly injection orchestration. |
| `build/xlua.c` and `build/CMakeLists.txt` | Native API contract and variant/platform compilation. |
| `General/premake5.lua` | General CSharp distribution, tools, and test project composition. |
| `Test/UnitTest/xLuaTest/Main.cs` and `Test/UnitTest/StreamingAssets/main.lua` | Unity/unit-test managed and Lua entry points. |
