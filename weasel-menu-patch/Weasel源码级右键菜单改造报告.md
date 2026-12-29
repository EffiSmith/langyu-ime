# Weasel 0.18.0 源码级右键菜单改造报告（狼语品牌版）

> 适用源码：`rime/weasel` **0.18.0**（上游原始目录 `C:\Users\CHENG-XIAOXIAO\Documents\Qoder\2026-12-29\f77cd53e\weasel-0.18.0`，未做任何改动）。
> 已打补丁的工作副本：`C:\Users\CHENG-XIAOXIAO\DoubaoWork\chats\2026-12-28\new-chat-3\weasel-menu-src`。

## 0. 结论与最关键的纠偏

**右键菜单在源码里有两套独立实现，只改 `WeaselServer/` 改不掉你在任务栏语言栏上右击出来的菜单。**

1. `WeaselServer`（系统通知区托盘图标，`WeaselServer.exe`）：
   - 菜单模板：`WeaselServer/WeaselServer.rc` 的 `IDR_MENU_POPUP (105)`（简中/繁中/英文三块**同名资源**，用 `LANGUAGE` 区分）。
   - 弹出位置：`WeaselServer/SystemTraySDK.cpp:777` `OnTrayNotification` 里 `LoadMenu` → `GetSubMenu(hMenu, 0)` → **`:792` 调用 `CustomizeMenu(hSubMenu)`** → `:805` `TrackPopupMenu`（直接向服务端窗口发 `WM_COMMAND`）。
   - 上游预留钩子：`WeaselServer/WeaselTrayIcon.cpp` 里原本就是空实现的 `void WeaselTrayIcon::CustomizeMenu(HMENU hMenu) {}`，这次正好在这里落地代码级菜单过滤。
2. `WeaselTSF`（任务栏语言栏图标，对应 `weaselx64.dll` / `weasel.dll`，**你之前右击指向 `https://rime.im/docs/` 的就是它**）：
   - 菜单模板：`WeaselTSF/WeaselTSF.rc` 的 **3 个不同 ID**：`IDR_MENU_POPUP (105)`（英文）、`IDR_MENU_POPUP_HANT (108)`（繁中）、`IDR_MENU_POPUP_HANS (109)`（简中）。比服务端多一项 `重启算法服务`（`ID_WEASELTRAY_RERUN_SERVICE = 40015`）。
   - 弹出位置 1：`WeaselTSF/LanguageBar.cpp` `CLangBarItemButton::OnClick`（`TF_LBI_CLK_RIGHT` 分支，改后位于 `:227–253`），用 `TPM_RETURNCMD` 拿到 `wID` 后调 `_HandleLangBarMenuSelect(wID)`。
   - 弹出位置 2：`CLangBarItemButton::InitMenu(ITfMenu*)`（系统输入法浮出菜单路径，改后位于 `:256–264`），走 `HMENU2ITfMenu` → `OnMenuSelect` → 同一个 `_HandleLangBarMenuSelect`。上游这里写死加载英文 `IDR_MENU_POPUP`，本次已顺手改为与 `OnClick` 共用的 `LoadTrayMenu(g_hInst)`（按语言环境选 HANS/HANT/EN）。
   - `rime.im/docs/` 硬编码位置：原 `LanguageBar.cpp:321–322`（`case ID_WEASELTRAY_WIKI: open(L"https://rime.im/docs/");`），论坛是 `case ID_WEASELTRAY_FORUM: open(L"https://rime.im/discuss/");`。**这两项在 TSF 内部直接 `open()`，根本不经服务端 handler**，只删服务端 handler 拦不住它。

本次 5 项候选菜单全部处理：`.rc` 菜单资源里删除、代码层运行时二次过滤、命令处理器注销/屏蔽，三层一起改，同时把保留项换成「狼语」品牌文案。

---

## 1. 菜单项 ID 对照与本次删改口径

所有 `ID_WEASELTRAY_*` 宏定义在 `include/resource.h`（`WeaselServer/resource.h` 重复定义了一份同值宏）。**本次没有删 `resource.h` 里的 `#define`**：菜单里删掉宏不影响编译，而 `ID_WEASELTRAY_ENABLE_ASCII (40013)` / `ID_WEASELTRAY_DISABLE_ASCII (40014)` 在 `LanguageBar.cpp` 左键切换中英文（`OnClick` 左键分支）和 `WeaselServerImpl.cpp:116–121` 仍在使用，留着未用宏零副作用。

| 菜单项 | 宏名 | 数值 | 服务端托盘原菜单 | 语言栏 TSF 原菜单 | 本次处理 |
|---|---|---:|---|---|---|
| 输入法设定 / Settings | `ID_WEASELTRAY_SETTINGS` | 40008 | 有 | 有 | **保留**，改名「狼语设置 (&S)」 |
| 用户词典管理 | `ID_WEASELTRAY_DICT_MANAGEMENT` | 40010 | 有 | 有 | **删除**（资源+过滤+handler） |
| 用户资料同步 | `ID_WEASELTRAY_SYNC` | 40012 | 有 | 有 | **删除**（资源+过滤+handler） |
| 用户文件夹 | `ID_WEASELTRAY_USERCONFIG` | 40007 | 有 | 有 | **保留**，改名「词库数据目录 (&C)」 |
| 程序文件夹 | `ID_WEASELTRAY_INSTALLDIR` | 40006 | 有 | 有 | **保留**，改名「程序安装目录 (&P)」 |
| 日志文件夹 | `ID_WEASELTRAY_LOGDIR` | 40016 | 有 | 有 | **保留**，改名「运行日志目录 (&L)」 |
| 帮助文档 | `ID_WEASELTRAY_WIKI` | 40009 | 有 | 有（本地打开 `rime.im/docs/`） | **删除**（含 TSF 本地 `open` 分支屏蔽） |
| 参加讨论 | `ID_WEASELTRAY_FORUM` | 40004 | 有 | 有（本地打开 `rime.im/discuss/`） | **删除**（含 TSF 本地 `open` 分支屏蔽） |
| 检查新版本 | `ID_WEASELTRAY_CHECKUPDATE` | 40003 | 有 | 有 | **删除**（资源+过滤+handler） |
| 重新部署 / Deploy | `ID_WEASELTRAY_DEPLOY` | 40002 | 有 | 有 | **保留**，文案「重新部署 (&R)」/「Redeploy (&R)」 |
| 重启算法服务（仅 TSF） | `ID_WEASELTRAY_RERUN_SERVICE` | 40015 | 无 | 有 | **保留**，改名「重启输入服务 (&E)」 |
| 退出 / 退出算法服务 | `ID_WEASELTRAY_QUIT` | 40001 | 有 | 有 | **保留**，改名「退出狼语 (&Q)」（TSF 为「退出输入服务 (&Q)」） |
| （未在菜单中）官网 | `ID_WEASELTRAY_HOMEPAGE` | 40005 | 无（但代码注册了） | 无 | **顺手注销 handler**，关掉隐藏的 `rime.im/` 入口 |

**关于“按我实际勾选删”**：你这条消息里没有单独附勾选表，我先按你列出的 5 项全删来落盘。删哪些项由两处集中的数组控制（`WeaselTrayIcon.cpp` 的 `kRemovedTrayMenuIds` 和 `LanguageBar.cpp` 的 `kRemovedLangBarMenuIds`），`.rc` 同步即可：
- 如果你想恢复“右击只留重新部署”（与 v1.5.12 二进制补丁版一致）：只需把 `SETTINGS (40008)`、`USERCONFIG (40007)`、`INSTALLDIR (40006)`、`LOGDIR (40016)`、`QUIT (40001)`（以及 TSF 的 `RERUN_SERVICE (40015)`）加进这两个数组，并从 `.rc` 对应菜单块里删掉这几行即可。
- 另外注意：去掉「检查新版本」菜单项和 handler **只去掉了手动入口**；`WeaselServerApp.cpp:34` 的 `win_sparkle_init()` 仍会在启动时初始化 WinSparkle 自动更新框架。如果你希望彻底禁止任何自动更新联网，可再把 `win_sparkle_init()` 与 `win_sparkle_set_registry_path`（`:25`）一并去掉（不影响打字和重新部署）。`check_update()` 是 `WeaselServerApp.h` 的类内 `static` 函数，命令行 `/update`（`WeaselServer.cpp`）仍在调用它，所以删掉 `AddMenuHandler` **不会**产生未引用函数告警或链接错误。

---

## 2. 改动文件、关键函数、资源 ID 与防“空命令”机制

| 文件 | 关键函数 / 资源 | 改动内容 |
|---|---|---|
| `WeaselServer/WeaselServer.rc` | `IDR_MENU_POPUP (105)` 简/繁/英 3 块 | 删除 5 项及多余分隔线，根标题 `"WeaselTray"` 改 `"LangYuTray"`（仅菜单标题，不是窗口类名，不影响 `GetSubMenu`），保留项换品牌文案。**保留 UTF-16LE BOM 编码** |
| `WeaselTSF/WeaselTSF.rc` | `IDR_MENU_POPUP (105)`、`IDR_MENU_POPUP_HANT (108)`、`IDR_MENU_POPUP_HANS (109)` | 同样改三套文案，保留 `RERUN_SERVICE (40015)` 与 `QUIT (40001)` 之间合理的分隔线 |
| `WeaselServer/WeaselTrayIcon.cpp` | `WeaselTrayIcon::CustomizeMenu`（改后 `:69`）+ 匿名命名空间过滤与分隔线清理辅助函数 | 实现上游原本的空钩子：按 `MF_BYPOSITION` **倒序**移除黑名单 ID，再循环清掉首、尾、相邻的 `MFT_SEPARATOR` 分隔线；支持传入根菜单或子菜单 |
| `WeaselServer/WeaselServerApp.cpp` | `WeaselServerApp::SetupMenuHandlers()`（改后 `:68`） | 注销 `DICT_MANAGEMENT`、`SYNC`、`WIKI`、`HOMEPAGE`、`FORUM`、`CHECKUPDATE` 共 6 个 `AddMenuHandler`（其中 `HOMEPAGE` 原本就不在菜单里），保留 6 个有效 handler |
| `WeaselTSF/LanguageBar.cpp` | 匿名空间 `FilterTrayMenu`/`LoadTrayMenu`（`:10–86`）；`OnClick`（`:227`）；`InitMenu`（`:256`）；`WeaselTSF::_HandleLangBarMenuSelect`（`:369`） | ① `LoadTrayMenu` 统一按 `get_language_id()` 加载 HANS/HANT/EN 并调用 `FilterTrayMenu`（同时覆盖 `OnClick` 和 `InitMenu` 两个入口，并修正 `InitMenu` 写死英文的问题）；② `_HandleLangBarMenuSelect` 开头对 `wID == 0`（Esc/点击外部取消菜单）直接 `return`，不再发 `TrayCommand(0)`；③ switch 里对 5 个被删 ID 统一空分支 `break`，彻底封死 `rime.im/docs/`、`rime.im/discuss/` 的本地 `open` |

**为什么删掉菜单项后不会空命令、崩溃或编译报错？**

1. 编译期：`.rc` 里删的是 `MENUITEM` 行，宏定义保留在 `resource.h`；`.cpp` 里没有任何地方引用不存在的函数或变量。`SetupMenuHandlers` 删掉的都是 `std::bind` / lambda 调用表达式，不牵扯新头文件。两个工程 `WeaselServer.vcxproj` / `WeaselTSF.vcxproj` 均为 `stdcpp17`，未开 `TreatWarningAsError`（实测我们的过滤函数在 `/W4 /WX` 下也零告警）。
2. 运行期（服务端）：`SystemTraySDK.cpp:805` 的 `TrackPopupMenu` 把选中项作为 `WM_COMMAND` 发给服务端窗口，`ServerImpl::OnCommand`（`WeaselIPCServer/WeaselServerImpl.cpp:110–132`）查 `m_MenuHandlers` 找不到对应 ID 时的原生兜底是：
   > ```cpp
   > std::map<UINT, CommandHandler>::iterator it = m_MenuHandlers.find(uID);
   > if (it == m_MenuHandlers.end()) {
   >   bHandled = FALSE;
   >   return 0;
   > }
   > ```
   即查不到就安全返回 `0`，不执行任何回调、不崩溃。
3. 双击默认项保护：`CSystemTray` 默认按“位置 0”触发（`SystemTraySDK.cpp` 构造器 `m_DefaultMenuItemID = 0`、双击取 `GetMenuItemID(hSubMenu, 0)`）。本次所有菜单块位置 0 都保留为有效项 `ID_WEASELTRAY_SETTINGS (40008)`，双击行为正常；实测 `pos0` 均为 `40008`。
4. 语言栏 ASCII 切换保护：左键切中英用的是 `ID_WEASELTRAY_DISABLE_ASCII (40014)` / `ID_WEASELTRAY_ENABLE_ASCII (40013)`，不在黑名单中，且 `OnCommand` 开头 `switch` 对它们的处理原样保留，实测宏值仍为 `40013` / `40014`。

---

## 3. 核心改动前后 Diff 摘要

完整、可直接 `git apply` 的补丁与全文可读 diff 见同目录：
- `weasel-0.18.0-langyu-menu.patch`：标准 `git diff --binary` 格式（兼容 `.rc` 的 UTF-16LE 编码），已在**未修改的原始 `weasel-0.18.0` 目录**实测 `git apply --check` **通过（exit=0）**。
- `改动前后对比.diff`：把 `.rc` 转成 UTF-8 文本后生成的完整统一 diff（纯文本，便于人眼审阅）。

应用方法（在干净的 `weasel-0.18.0` 根目录执行）：
```powershell
git apply weasel-0.18.0-langyu-menu.patch
# 若源码不是 git 仓库但装了 git，也可以：
# git apply --unsafe-paths --directory=. weasel-0.18.0-langyu-menu.patch
```

下面贴关键 C++ 部分的 diff（完整 5 文件 diff 见 `改动前后对比.diff` 与报告附录）：

```diff
--- a/WeaselServer/WeaselServerApp.cpp
+++ b/WeaselServer/WeaselServerApp.cpp
@@ -75,19 +75,8 @@ void WeaselServerApp::SetupMenuHandlers() {
   m_server.AddMenuHandler(
       ID_WEASELTRAY_SETTINGS,
       std::bind(execute, dir / L"WeaselDeployer.exe", std::wstring()));
-  m_server.AddMenuHandler(
-      ID_WEASELTRAY_DICT_MANAGEMENT,
-      std::bind(execute, dir / L"WeaselDeployer.exe", std::wstring(L"/dict")));
-  m_server.AddMenuHandler(
-      ID_WEASELTRAY_SYNC,
-      std::bind(execute, dir / L"WeaselDeployer.exe", std::wstring(L"/sync")));
-  m_server.AddMenuHandler(ID_WEASELTRAY_WIKI,
-                          std::bind(open, L"https://rime.im/docs/"));
-  m_server.AddMenuHandler(ID_WEASELTRAY_HOMEPAGE,
-                          std::bind(open, L"https://rime.im/"));
-  m_server.AddMenuHandler(ID_WEASELTRAY_FORUM,
-                          std::bind(open, L"https://rime.im/discuss/"));
-  m_server.AddMenuHandler(ID_WEASELTRAY_CHECKUPDATE, check_update);
+  // 已按产品需求移除词典管理、资料同步、帮助、讨论、检查更新与隐藏的官网入口；
+  // 对应 ID 不再注册 handler。ServerImpl::OnCommand 查不到 ID 时会安全置 bHandled=FALSE。
   m_server.AddMenuHandler(ID_WEASELTRAY_INSTALLDIR, std::bind(explore, dir));
   m_server.AddMenuHandler(ID_WEASELTRAY_USERCONFIG,
                           std::bind(explore, WeaselUserDataPath()));
```

TSF 的 `_HandleLangBarMenuSelect` 关键改动（改后 `LanguageBar.cpp:369` 起）：

```diff
 void WeaselTSF::_HandleLangBarMenuSelect(UINT wID) {
+  if (wID == 0)
+    return;  // 菜单被取消时不向服务端发送 TrayCommand(0)
   std::wstring dir{};
   switch (wID) {
@@ ...
-    case ID_WEASELTRAY_WIKI:
-      open(L"https://rime.im/docs/");
-      break;
-    case ID_WEASELTRAY_FORUM:
-      open(L"https://rime.im/discuss/");
+    // 已屏蔽的入口：即使被旧缓存菜单或外部调用触发，也不再打开 rime.im 链接。
+    case ID_WEASELTRAY_DICT_MANAGEMENT:
+    case ID_WEASELTRAY_SYNC:
+    case ID_WEASELTRAY_WIKI:
+    case ID_WEASELTRAY_FORUM:
+    case ID_WEASELTRAY_CHECKUPDATE:
       break;
     default:
       m_client.TrayCommand(wID);
```

---

## 4. 编译验证：本机实测结论（不假装全量编过）

### 4.1 在本机已经真实通过的验证

本机只有 VS 2022 BuildTools（MSVC `14.44.35207`），存在三个与本次代码无关的环境缺项（下面 4.2 说明），所以全量链接 `weasel.sln` 在本机无法完成。为了验证补丁本身正确，做了以下**真实工具链编译 + 运行时加载断言**：

1. **`rc.exe`（SDK `10.0.26100.0`）直接编译改后的两份 `.rc`**：退出码均为 `0`（`WeaselServer.rc`、`WeaselTSF.rc`）。
2. **MSBuild `ResourceCompile` 目标验证**：补入模板生成的 `weasel.props` 与 `PlatformToolset=v143` 后，`WeaselServer.vcxproj` 与 `WeaselTSF.vcxproj` 的 `/t:ResourceCompile` 均退出码 `0`（仅在本机缺 MFC `afxres.h` 时通过临时垫片头提供该标准头；干净无垫片时报 `WeaselServer.rc(15): fatal error RC1015: cannot open include file 'afxres.h'`）。
3. **MSVC `cl.exe /std:c++17 /utf-8 /W4 /WX`（警告即错误）编译从改后源文件逐字抽取的代码**：
   - `WeaselTrayIcon::CustomizeMenu` + `FilterTrayMenu` + `RemoveOrphanSeparators`（`CustomizeMenu` 仅将成员函数名改为测试入口名）：编译退出码 `0`，零警告。
   - `WeaselServerApp::SetupMenuHandlers()` 完整函数体（配桩 `m_server.AddMenuHandler`）：编译退出码 `0`，零警告。
4. **链接真实 `.rc.res` 成 DLL 并用 `LoadMenuW` 加载做运行时断言**，退出码 `0`、`TOTAL_FAILURES=0`（完整输出见 `菜单运行时验证日志.log`）：
   - 服务端简中菜单：8 项（6 个菜单项 + 2 条分隔线），ID 依次为 `40008, 40007, 40006, 40016, 40002, 40001`，中文文案精确等于「狼语设置 (&S)」等宽字符串（防乱码验证通过）；对同一菜单再跑一遍 `CustomizeMenu` 幂等无误。
   - TSF 简中 `109` / 繁中 `108` / 英文 `105`：各 10 项，非分隔项 ID 均为 `40008, 40007, 40006, 40016, 40002, 40015, 40001`，简繁文案与英文文案逐字匹配。
   - 人为构造一个仍含 5 个被删菜单项 + 首/尾/连续多余分隔线的“脏菜单”，分别传入 `CustomizeMenu` 与 `FilterTrayMenu`（均传根菜单测试子菜单解析）：过滤后只剩 `Settings(40008)`、`User folder(40007)`、`Deploy(40002)`，分隔线无首尾/相邻残留。
   - 5 个被删 ID 均未出现在任何加载后菜单中；`pos0 = 40008`；ASCII 切换宏 `40013`/`40014` 完好。
   - `SetupMenuHandlers` 桩运行确认注册 6 个 handler：`40001, 40002, 40006, 40007, 40008, 40016`；对被删的 `40009 (WIKI)` 模拟 `OnCommand` 查表未命中，`bHandled=0` 安全空转。

> 测试过程中还真抓出并修掉了一个初版代码缺陷：TSF 的 `FilterTrayMenu` 若直接遍历 `LoadMenuW` 返回的根菜单，只会看到外层一层 `POPUP` 壳而漏掉里面的子菜单项。现已改为 `GetSubMenu(hMenu, 0)` 优先（无子菜单则用自身），并在脏菜单测试中实测验证通过。

### 4.2 本机为什么不能直接全量链接出 `WeaselServer.exe` / `weaselx64.dll`（如实说明）

实测跑 `MSBuild WeaselServer.vcxproj /t:ClCompile`（配置 `Release|x64`、工具集 `v143`）真实报错为：

> ```text
> WeaselServer\stdafx.h(26,10): error C1083: 无法打开包括文件: “atlbase.h”: No such file or directory
> ```
> 干净无垫片 `ResourceCompile` 报：`WeaselServer.rc(15): fatal error RC1015: cannot open include file 'afxres.h'`

原因全部是上游源码依赖与本机组件缺失，不是这次补丁代码的问题：
1. **ATL / MFC 组件未安装**：`VC\Tools\MSVC\14.44.35207\atlmfc` 目录为空（`atlbase.h`、`atlstr.h`、`afxres.h` 都在 MFC/ATL 组件里，Weasel 强依赖 ATL/WTL）。安装 Visual Studio Installer → 修改 BuildTools → 勾选 **「适用于 v143 生成工具的 C++ ATL」**（连带 MFC 一起勾上可解决 `afxres.h`）。
2. **`librime` 子模块为空**：仓库 `librime/` 目录文件数为 0，`rime_api.h` 在整棵源码树里不存在。需 `git submodule update --init --recursive`（或放入官方预编译 librime 包）。
3. **Boost 依赖未就位**：`deps\boost_1_78_0` 不存在（`weasel.props.template` 默认指向 `deps/boost_1_78_0`）。上游自带 `build.bat` 负责下载依赖、用 `envsubst` 把 `weasel.props.template` 生成 `weasel.props`；也可看上游新增的 `xbuild.bat` / `xmake.lua` 构建路径。

在补齐上述 3 项的标准 VS 2022（完整 Visual Studio 或勾齐组件的 BuildTools）机器上，按上游标准流程编译即可，不需要改动 `.vcxproj` 或 `CMake`/`xmake` 配置，因为我们**没有新增或删除源文件，也没有改工程文件**：

```bat
:: 在干净的 Weasel 0.18.0 源码根目录（非 git 环境可直接从补丁包恢复文件）
git submodule update --init --recursive
:: 先安装 VS2022 的 ATL/MFC 组件，再执行官方构建脚本（自动下载 Boost/librime、生成 weasel.props 并调 MSBuild）
build.bat
:: 或者手动 MSBuild（前提 weasel.props 已生成）：
MSBuild.exe weasel.sln /m /p:Configuration=Release /p:Platform=x64
```

编译产物位置（已核对 `.vcxproj` 的 `OutDir`/`TargetName`）：
- x64：`output\WeaselServer.exe`（`WeaselServer.vcxproj` 的 `<OutDir>$(SolutionDir)output\</OutDir>`）、`output\weaselx64.dll`（`WeaselTSF.vcxproj` x64 配置 `<TargetName>weasel$(Platform)</TargetName>`）。
- x86（32 位）：`output\Win32\WeaselServer.exe` 不需要混用，`32 位` TSF 在 `output\Win32\` 下 `<TargetName>weasel</TargetName>` → `weasel.dll`（若 Build x86 后输出目录带子目录，以生成日志实际输出路径为准）。
- 同时确保 `output\`（或安装目录）里有 `WeaselDeployer.exe`、`start_service.bat` 等配套文件（由 `WeaselDeployer` 工程编译产出）。

---

## 5. 编译后如何正确停旧服务、替换二进制并重新部署（避免“改了不生效”）

### 5.1 为什么“结束 `WeaselServer.exe` 再替换”还不够

- 只改服务端托盘菜单（通知区右下角那个图标）：它在 `WeaselServer.exe` 里。只要结束 `WeaselServer.exe`（或右键菜单「退出」），就能释放 `WeaselServer.exe` 文件锁。
- 改语言栏右击菜单（你这次报 `rime.im/docs/` 的那个菜单）：代码在 **`weaselx64.dll`（64 位进程加载）和 `weasel.dll`（32 位进程加载）** 里。这两个 DLL 被 **TSF 宿主进程**（`explorer.exe`、浏览器、Office、终端等所有加载输入法的进程）加载在内存里。
  - **只结束 `WeaselServer.exe` 完全不会释放 `weaselx64.dll` 的文件锁**，直接覆盖 `System32\weaselx64.dll`（或安装目录下的同名文件）会报“文件正在使用中”或覆盖失败。
  - 即使强行拷进去了，**已经加载了旧 DLL 的进程内存里仍是旧菜单代码**，直到该进程重启（或注销重登）才会映射新 DLL。

### 5.2 推荐替换流程（已封装为脚本 `install-weasel-binaries.ps1`）

脚本已经写好放在交付目录，核心逻辑是：备份旧二进制 → 结束 `WeaselServer.exe` → 普通覆盖（若被占用则**先 `Rename-Item` 把已加载的旧 DLL 改名让出路径，再拷入新 DLL**，Windows 允许重命名正在加载的 DLL，不需要重启 explorer）→ 启动新 `WeaselServer.exe` → 执行 `WeaselDeployer.exe /deploy` 触发 Rime 重新部署。

手动命令行步骤（管理员 PowerShell，先切走或关闭正在输入的窗口）：

```powershell
# 1. 结束旧算法服务（WeaselServer.exe）
taskkill /F /IM WeaselServer.exe 2>$null
Start-Sleep -Seconds 2

# 2. 备份原文件（路径按实际安装目录，官方默认形如 C:\Program Files\Rime\weasel-0.18.0）
$dir = 'C:\Program Files\Rime\weasel-0.18.0'
$bak = "$dir\_menu_bak_$(Get-Date -Format yyyyMMddHHmmss)"
New-Item -ItemType Directory -Path $bak -Force | Out-Null
Copy-Item "$dir\WeaselServer.exe", "$dir\weaselx64.dll" -Destination $bak -Force -ErrorAction SilentlyContinue

# 3. 用新编译产物整套替换（务必 WeaselServer.exe 与 weasel*.dll 同版本配套换，避免 IPC 协议/行为不一致）
$out = '.\output'   # 新编译 output 目录
Copy-Item "$out\WeaselServer.exe" "$dir\WeaselServer.exe" -Force
foreach ($pair in @(@("$out\weaselx64.dll", "$dir\weaselx64.dll"), @("$out\weasel.dll", "$dir\weasel.dll"))) {
  $src, $dst = $pair
  try { Copy-Item $src $dst -Force -ErrorAction Stop }
  catch {
    # DLL 被 explorer 等宿主占用：改名腾位再拷入（旧文件重启后清理）
    $old = "$dst.locked"
    Move-Item $dst $old -Force
    Copy-Item $src $dst -Force
  }
}

# 若系统语言栏实际注册加载的是 System32 / SysWOW64 下的 DLL，也要同步检查覆盖：
#   C:\Windows\System32\weaselx64.dll  与  C:\Windows\SysWOW64\weasel.dll
# 可用 PowerShell 检查系统目录文件版本时间确认：
# Get-Item C:\Windows\System32\weaselx64.dll, C:\Windows\SysWOW64\weasel.dll | Select FullName, LastWriteTime

# 4. 重启新服务并触发 Rime 重新部署（不会清空 %APPDATA%\Rime 用户词库，只是按当前配置重新编译部署）
Start-Process "$dir\WeaselServer.exe" -WorkingDirectory $dir
Start-Process "$dir\WeaselDeployer.exe" -ArgumentList '/deploy' -WorkingDirectory $dir -Wait

# 5. 验证新进程起来了
Get-Process WeaselServer | Select-Object Id, StartTime, Path
```

**生效确认**：
- 右击**通知区托盘** → 直接看到新菜单（由刚重启的 `WeaselServer.exe` 提供）。
- 右击**语言栏** → 若菜单没变，说明你右击的那个桌面/窗口进程（如 `explorer.exe`）还驻留着改名前的旧 `weaselx64.dll` 映射。**注销 Windows 重新登录一次**（最彻底，比重启所有 explorer 子进程省事）后所有宿主进程都会加载新 `weaselx64.dll`/`weasel.dll`。
- 也可以使用 `MoveFileEx(..., MOVEFILE_DELAY_UNTIL_REBOOT)` 让 Windows 重启时替换 DLL（v1.5.12 安装器里已有这套逻辑），重启一次电脑即可干净无 `.locked` 残留。

---

## 6. 蓝色图标、品牌名、注册表、IPC 名称源码位置清单

**原则：品牌展示层的文字和图标可以安全换；`WEASEL_CODE_NAME`、注册表根键、`WEASEL_IPC_WINDOW` / `WEASEL_IPC_PIPE_NAME` / 单实例互斥体改名要慎重，漏改一处会导致连不上服务或找不到安装目录。**

| 类别 | 文件与位置 | 现状与改法 | 改动风险/注意 |
|---|---|---|---|
| 托盘/状态图标资源宏 | `include/resource.h` 与 `WeaselServer/resource.h`：`IDI_WEASEL 100`、`IDI_EN 101`、`IDI_ZH 102`、`IDI_RELOAD 103`、`IDI_FULL_SHAPE 106`、`IDI_HALF_SHAPE 107` | 宏指向 `.rc` 里的图标资源 | 保留 ID 数值不变，只换图标文件最稳 |
| 图标文件映射 | `WeaselServer/WeaselServer.rc` 的 ICON 段（原 L133–143，`..\resource\zh.ico`、`en.ico`、`reload.ico`、`full.ico`、`half.ico` 等）与 `WeaselTSF/WeaselTSF.rc` ICON 段（原 L213–219） | 直接替换 `resource/` 目录下对应 `.ico` 文件（多尺寸 16/24/32/48 都放进 ico） | **注意**：方案配置若指定了自定义图标，会覆盖 `zh.ico`！见下一行 |
| 方案自定义图标覆盖逻辑 | `RimeWithWeasel/RimeWithWeasel.cpp:617–618`：`load_icon(config, "schema/icon", "schema/zhung_icon")`；`WeaselServer/WeaselTrayIcon.cpp:174–183` 优先 `SetIcon(m_schema_zhung_icon)`；`WeaselTSF/LanguageBar.cpp:284` `GetIcon` 同样优先 `_style.current_zhung_icon` | 如果换 `zh.ico` 后界面没变化，检查 Rime 方案 YAML 的 `schema/icon`、`schema/ascii_icon`（以及 `WeaselTrayIcon.cpp:8` `mode_icon[] = {IDI_ZH, IDI_ZH, IDI_EN, IDI_RELOAD}` 和 `Create` 里 `:88` 初始 `icon.LoadIconW(IDI_ZH)`） | 这是“换了图标文件却不生效”的常见根因 |
| 品牌显示名（界面/tooltip/分发名） | `include/WeaselUtility.h:190–201` `get_weasel_ime_name()`：中文 `L"小狼毫"`、英文 `L"Weasel"` | 改成 `L"狼语"` / `L"LangYu"`。托盘 tooltip（`WeaselTrayIcon.cpp:91`）与 `RimeWithWeasel.cpp:92–93` `distribution_name` 都引用它 | **安全**，推荐改这里 |
| 代码名 / app_name（勿乱改） | `include/WeaselConstants.h:3` `#define WEASEL_CODE_NAME "Weasel"`；`RimeWithWeasel.cpp:94` `distribution_code_name` 与 `:96` `app_name = "rime.weasel"` | 保持 `"Weasel"` 与 `"rime.weasel"` 不动 | 改了会影响 librime 归属、同步目录、日志与应用选项识别 |
| 版本资源与安装程序文案 | `WeaselServer/WeaselServer.rc`（简/繁/英 `FileDescription` 如「小狼毫算法服务」/`Weasel Server`，`OriginalFilename` 为 `WeaselServer.exe`）、`WeaselTSF/WeaselTSF.rc` 版本资源、`WeaselDeployer/WeaselDeployer.rc`（多处 `【小狼毫】`） | 可替换 `FileDescription`/`ProductName`/界面字符串为「狼语输入法」相关文案 | `OriginalFilename` 和 exe 文件名 `WeaselServer.exe`、`WeaselDeployer.exe` 别改（代码里写死了 `dir / L"WeaselDeployer.exe"`），命令行参数 `/deploy`、`/dict`、`/sync` 保持原样 |
| 注册表 HKCU 用户配置 | `include/WeaselConstants.h:4–5` `WEASEL_REG_KEY = L"Software\\Rime\\Weasel"`、`RIME_REG_KEY`；值：`Language`、`LogLevel`、`RimeUserDir`、`UpdateChannel`；子键 `Software\Rime\Weasel\Updates`（`WeaselServerApp.cpp:25` WinSparkle `win_sparkle_set_registry_path`） | 用户级偏好与语言、更新设置 | **不建议为品牌改名**：TSF、部署器、安装脚本、`langyu-ime` 都按这个路径读写，改名要全链路同步迁移 |
| 注册表 HKLM 安装目录 | `LanguageBar.cpp:113–120` `GetWeaselRegName()`（WOW64 下 `Software\WOW6432Node\Rime\Weasel`，非 WOW64 `Software\Rime\Weasel`）；`:365`、`:376` 读取值 `WeaselRoot`（程序安装目录） | 由安装器写入，TSF 靠它找 `WeaselRoot` 定位安装目录和 `start_service.bat` | **不要单独改路径名**，否则语言栏菜单打不开目录、找不到重启服务脚本 |
| 用户词库目录 | 默认 `%AppData%\Rime`，由 `WeaselUserDataPath()` 读取 `HKCU\Software\Rime\Weasel` 的 `RimeUserDir` 覆盖 | 与 Rime 引擎共享的用户目录 | 与引擎配置绑定，保持 `%AppData%\Rime` 可保证原有词库配置平滑沿用 |
| IPC 窗口名（客户端找服务端） | `include/WeaselIPC.h:9` `#define WEASEL_IPC_WINDOW L"WeaselIPCWindow_1.0"`；服务端 `WeaselIPCServer/WeaselServerImpl.h:20` `DECLARE_WND_CLASS(WEASEL_IPC_WINDOW)`、`.cpp:72` `SetWindowText(m_hWnd, WEASEL_IPC_WINDOW)` | 所有 TSF 客户端/部署器都靠这个窗口类名/标题找到服务端并 `SendMessage` | **千万别只改一处**！改名后必须全量同编同发所有模块，且不能与旧版混跑，否则打字消息送不到服务端 |
| IPC 命名管道 | `include/WeaselIPC.h:10` `WEASEL_IPC_PIPE_NAME L"WeaselNamedPipe"`，`:178–185` `GetPipeName()` 拼成 `\\.\pipe\<username>\WeaselNamedPipe`；服务端 `WeaselIPC/PipeChannel.cpp` 创建管道 | 结构化 IPC（含菜单命令 `WEASEL_IPC_TRAY_COMMAND` 转发到 `OnCommand`）通道 | 同样属于全模块协议常量，保持原名最稳 |
| 单实例互斥体 | `WeaselIPCServer/WeaselServerImpl.cpp:156` `L"(WEASEL)Furandōru-Sukāretto-" + getUsername()` | 防止同时运行两个 `WeaselServer.exe` | 保留原名有个额外好处：旧版和新版服务互斥，不会同时起来打架；若改名需确保部署前把旧服务杀干净 |

**补充：如果你这次源码重编的二进制要打进 `langyu-setup` 发布包**：
按 GPLv3，随包分发的 `WeaselServer.exe` / `weaselx64.dll` / `weasel.dll` 是你基于上游源码修改后**从源码编译**的产物（不再是对上游安装包二进制的补丁），对应源码（修改后的 C++/`.rc` 源码树或基线源码+本补丁 `.patch` + 构建说明）需随 `langyu-src-*.zip` 一起更新，并把 `NOTICE.md` 中「使用补丁脚本修改上游二进制」的描述改为「基于 Weasel 0.18.0 源码修改编译」。`WeaselIPC`、Rime 通信常量保留上游原名不影响 GPLv3 合规，也不影响改名后的品牌和上游共存策略（你之前已要求共存恢复逻辑，维持 `WEASEL_REG_KEY` 不变也与共存逻辑一致）。

---

## 附录：完整 5 文件统一 Diff（UTF-8 文本视图）

> `.rc` 在仓库里实际是 UTF-16LE（带 BOM）编码，下面为阅读方便转为 UTF-8 展示；实际补丁文件 `weasel-0.18.0-langyu-menu.patch` 已用二进制补丁块保留原始 UTF-16LE 编码并通过 `git apply --check`。

```diff
diff --git a/WeaselServer/WeaselServer.rc b/WeaselServer/WeaselServer.rc
index d15ca81..13c5263 100644
--- a/WeaselServer/WeaselServer.rc
+++ b/WeaselServer/WeaselServer.rc
@@ -150,22 +150,16 @@ IDI_HALF_SHAPE          ICON                    "..\\resource\\half.ico"
 
 IDR_MENU_POPUP MENU
 BEGIN
-    POPUP "WeaselTray"
+    POPUP "LangYuTray"
     BEGIN
-        MENUITEM "输入法设定 (&S)",                  ID_WEASELTRAY_SETTINGS
-        MENUITEM "用户词典管理 (&D)",                 ID_WEASELTRAY_DICT_MANAGEMENT
-        MENUITEM "用户资料同步 (&N)",                 ID_WEASELTRAY_SYNC
+        MENUITEM "狼语设置 (&S)",                    ID_WEASELTRAY_SETTINGS
         MENUITEM SEPARATOR
-        MENUITEM "用户文件夹 (&C)",                  ID_WEASELTRAY_USERCONFIG
-        MENUITEM "程序文件夹(&P)",                   ID_WEASELTRAY_INSTALLDIR
-        MENUITEM "日志文件夹 (&L)",                  ID_WEASELTRAY_LOGDIR
+        MENUITEM "词库数据目录 (&C)",                 ID_WEASELTRAY_USERCONFIG
+        MENUITEM "程序安装目录 (&P)",                 ID_WEASELTRAY_INSTALLDIR
+        MENUITEM "运行日志目录 (&L)",                 ID_WEASELTRAY_LOGDIR
         MENUITEM SEPARATOR
-        MENUITEM "帮助文档 (&H)",                   ID_WEASELTRAY_WIKI
-        MENUITEM "参加讨论 (&J)",                   ID_WEASELTRAY_FORUM
-        MENUITEM SEPARATOR
-        MENUITEM "检查新版本 (&U)",                  ID_WEASELTRAY_CHECKUPDATE
-        MENUITEM "重新部署 (&R)",                   ID_WEASELTRAY_DEPLOY
-        MENUITEM "退出 (&Q)",                     ID_WEASELTRAY_QUIT
+        MENUITEM "重新部署 (&R)",                     ID_WEASELTRAY_DEPLOY
+        MENUITEM "退出狼语 (&Q)",                     ID_WEASELTRAY_QUIT
     END
 END
 
@@ -240,22 +234,16 @@ END
 
 IDR_MENU_POPUP MENU
 BEGIN
-    POPUP "WeaselTray"
+    POPUP "LangYuTray"
     BEGIN
-        MENUITEM "輸入法設定 (&S)",                  ID_WEASELTRAY_SETTINGS
-        MENUITEM "用戶詞典管理 (&D)",                 ID_WEASELTRAY_DICT_MANAGEMENT
-        MENUITEM "用戶資料同步 (&N)",                 ID_WEASELTRAY_SYNC
-        MENUITEM SEPARATOR
-        MENUITEM "用戶文件夾 (&C)",                  ID_WEASELTRAY_USERCONFIG
-        MENUITEM "程序文件夾 (&P)",                  ID_WEASELTRAY_INSTALLDIR
-        MENUITEM "日誌文件夾 (&L)",                  ID_WEASELTRAY_LOGDIR
+        MENUITEM "狼語設定 (&S)",                    ID_WEASELTRAY_SETTINGS
         MENUITEM SEPARATOR
-        MENUITEM "幫助文檔 (&H)",                   ID_WEASELTRAY_WIKI
-        MENUITEM "參加討論 (&J)",                   ID_WEASELTRAY_FORUM
+        MENUITEM "詞庫資料目錄 (&C)",                 ID_WEASELTRAY_USERCONFIG
+        MENUITEM "程式安裝目錄 (&P)",                 ID_WEASELTRAY_INSTALLDIR
+        MENUITEM "執行日誌目錄 (&L)",                 ID_WEASELTRAY_LOGDIR
         MENUITEM SEPARATOR
-        MENUITEM "檢查新版本 (&U)",                  ID_WEASELTRAY_CHECKUPDATE
-        MENUITEM "重新部署 (&R)",                   ID_WEASELTRAY_DEPLOY
-        MENUITEM "退出 (&Q)",                     ID_WEASELTRAY_QUIT
+        MENUITEM "重新部署 (&R)",                     ID_WEASELTRAY_DEPLOY
+        MENUITEM "退出狼語 (&Q)",                     ID_WEASELTRAY_QUIT
     END
 END
 
@@ -330,22 +318,16 @@ END
 
 IDR_MENU_POPUP MENU
 BEGIN
-    POPUP "WeaselTray"
+    POPUP "LangYuTray"
     BEGIN
-        MENUITEM "Settings (&S)",               ID_WEASELTRAY_SETTINGS
-        MENUITEM "Dictionary manager (&D)",     ID_WEASELTRAY_DICT_MANAGEMENT
-        MENUITEM "User data sync (&N)",         ID_WEASELTRAY_SYNC
-        MENUITEM SEPARATOR
-        MENUITEM "User folder (&C)",            ID_WEASELTRAY_USERCONFIG
-        MENUITEM "Program folder (&P)",         ID_WEASELTRAY_INSTALLDIR
-        MENUITEM "Log folder (&L)",             ID_WEASELTRAY_LOGDIR
+        MENUITEM "LangYu Settings (&S)",            ID_WEASELTRAY_SETTINGS
         MENUITEM SEPARATOR
-        MENUITEM "Help (&H)",                   ID_WEASELTRAY_WIKI
-        MENUITEM "Forum (&J)",                  ID_WEASELTRAY_FORUM
+        MENUITEM "User Data Folder (&C)",           ID_WEASELTRAY_USERCONFIG
+        MENUITEM "Install Folder (&P)",             ID_WEASELTRAY_INSTALLDIR
+        MENUITEM "Logs (&L)",                       ID_WEASELTRAY_LOGDIR
         MENUITEM SEPARATOR
-        MENUITEM "Check for updates (&U)",      ID_WEASELTRAY_CHECKUPDATE
-        MENUITEM "Deploy (&R)",                 ID_WEASELTRAY_DEPLOY
-        MENUITEM "Exit (&Q)",                   ID_WEASELTRAY_QUIT
+        MENUITEM "Redeploy (&R)",                   ID_WEASELTRAY_DEPLOY
+        MENUITEM "Exit LangYu (&Q)",                ID_WEASELTRAY_QUIT
     END
 END
 
diff --git a/WeaselServer/WeaselServerApp.cpp b/WeaselServer/WeaselServerApp.cpp
index 66136fb..67b57ee 100644
--- a/WeaselServer/WeaselServerApp.cpp
+++ b/WeaselServer/WeaselServerApp.cpp
@@ -75,19 +75,8 @@ void WeaselServerApp::SetupMenuHandlers() {
   m_server.AddMenuHandler(
       ID_WEASELTRAY_SETTINGS,
       std::bind(execute, dir / L"WeaselDeployer.exe", std::wstring()));
-  m_server.AddMenuHandler(
-      ID_WEASELTRAY_DICT_MANAGEMENT,
-      std::bind(execute, dir / L"WeaselDeployer.exe", std::wstring(L"/dict")));
-  m_server.AddMenuHandler(
-      ID_WEASELTRAY_SYNC,
-      std::bind(execute, dir / L"WeaselDeployer.exe", std::wstring(L"/sync")));
-  m_server.AddMenuHandler(ID_WEASELTRAY_WIKI,
-                          std::bind(open, L"https://rime.im/docs/"));
-  m_server.AddMenuHandler(ID_WEASELTRAY_HOMEPAGE,
-                          std::bind(open, L"https://rime.im/"));
-  m_server.AddMenuHandler(ID_WEASELTRAY_FORUM,
-                          std::bind(open, L"https://rime.im/discuss/"));
-  m_server.AddMenuHandler(ID_WEASELTRAY_CHECKUPDATE, check_update);
+  // 已按产品需求移除词典管理、资料同步、帮助、讨论、检查更新与隐藏的官网入口；
+  // 对应 ID 不再注册 handler。ServerImpl::OnCommand 查不到 ID 时会安全置 bHandled=FALSE。
   m_server.AddMenuHandler(ID_WEASELTRAY_INSTALLDIR, std::bind(explore, dir));
   m_server.AddMenuHandler(ID_WEASELTRAY_USERCONFIG,
                           std::bind(explore, WeaselUserDataPath()));
diff --git a/WeaselServer/WeaselTrayIcon.cpp b/WeaselServer/WeaselTrayIcon.cpp
index 344d37a..fdd32c7 100644
--- a/WeaselServer/WeaselTrayIcon.cpp
+++ b/WeaselServer/WeaselTrayIcon.cpp
@@ -17,7 +17,70 @@ WeaselTrayIcon::WeaselTrayIcon(weasel::UI& ui)
       m_schema_ascii_icon(),
       m_disabled(false) {}
 
-void WeaselTrayIcon::CustomizeMenu(HMENU hMenu) {}
+namespace {
+
+// 右键菜单屏蔽名单：把不想显示的菜单项 ID 加在这里即可（须与 .rc / SetupMenuHandlers 同步）。
+const UINT kRemovedTrayMenuIds[] = {
+    ID_WEASELTRAY_DICT_MANAGEMENT,  // 40010 用户词典管理
+    ID_WEASELTRAY_SYNC,             // 40012 用户资料同步
+    ID_WEASELTRAY_WIKI,             // 40009 帮助文档
+    ID_WEASELTRAY_FORUM,            // 40004 参加讨论
+    ID_WEASELTRAY_CHECKUPDATE       // 40003 检查新版本
+};
+
+bool IsRemovedTrayMenuId(UINT id) {
+  for (UINT removed : kRemovedTrayMenuIds) {
+    if (id == removed)
+      return true;
+  }
+  return false;
+}
+
+// 清理删项后留下的首、尾或连续分隔线，避免菜单出现空分隔或双分隔。
+void RemoveOrphanSeparators(HMENU hMenu) {
+  bool changed = true;
+  while (changed) {
+    changed = false;
+    int count = GetMenuItemCount(hMenu);
+    for (int i = 0; i < count; ++i) {
+      MENUITEMINFO mii = {};
+      mii.cbSize = sizeof(mii);
+      mii.fMask = MIIM_FTYPE;
+      if (!GetMenuItemInfo(hMenu, i, TRUE, &mii) || !(mii.fType & MFT_SEPARATOR))
+        continue;
+      bool atEdge = (i == 0 || i == count - 1);
+      MENUITEMINFO prev = {};
+      prev.cbSize = sizeof(prev);
+      prev.fMask = MIIM_FTYPE;
+      bool prevIsSep =
+          (i > 0 && GetMenuItemInfo(hMenu, i - 1, TRUE, &prev) &&
+           (prev.fType & MFT_SEPARATOR));
+      if (atEdge || prevIsSep) {
+        RemoveMenu(hMenu, i, MF_BYPOSITION);
+        changed = true;
+        break;
+      }
+    }
+  }
+}
+
+}  // namespace
+
+void WeaselTrayIcon::CustomizeMenu(HMENU hMenu) {
+  if (!hMenu)
+    return;
+  // 服务端调用方传的是子菜单；若外部传入根菜单，也能定位到实际 POPUP 子菜单。
+  HMENU target = GetSubMenu(hMenu, 0);
+  if (!target)
+    target = hMenu;
+  // 从后往前按位置删，避免前面删掉一项后索引前移。
+  for (int i = GetMenuItemCount(target) - 1; i >= 0; --i) {
+    UINT id = GetMenuItemID(target, i);
+    if (id != (UINT)-1 && IsRemovedTrayMenuId(id))
+      RemoveMenu(target, i, MF_BYPOSITION);
+  }
+  RemoveOrphanSeparators(target);
+}
 
 BOOL WeaselTrayIcon::Create(HWND hTargetWnd) {
   HMODULE hModule = GetModuleHandle(NULL);
diff --git a/WeaselTSF/LanguageBar.cpp b/WeaselTSF/LanguageBar.cpp
index 41d8f0d..ca99f38 100644
--- a/WeaselTSF/LanguageBar.cpp
+++ b/WeaselTSF/LanguageBar.cpp
@@ -9,6 +9,82 @@
 
 static const DWORD LANGBARITEMSINK_COOKIE = 0x42424242;
 
+namespace {
+
+// 与服务端 CustomizeMenu 保持一致的屏蔽名单（TSF 语言栏菜单不会经过服务端的 CustomizeMenu）。
+const UINT kRemovedLangBarMenuIds[] = {
+    ID_WEASELTRAY_DICT_MANAGEMENT,  // 40010 用户词典管理
+    ID_WEASELTRAY_SYNC,             // 40012 用户资料同步
+    ID_WEASELTRAY_WIKI,             // 40009 帮助文档
+    ID_WEASELTRAY_FORUM,            // 40004 参加讨论
+    ID_WEASELTRAY_CHECKUPDATE       // 40003 检查新版本
+};
+
+bool IsRemovedLangBarMenuId(UINT id) {
+  for (UINT removed : kRemovedLangBarMenuIds) {
+    if (id == removed)
+      return true;
+  }
+  return false;
+}
+
+void RemoveOrphanSeparators(HMENU hMenu) {
+  bool changed = true;
+  while (changed) {
+    changed = false;
+    int count = GetMenuItemCount(hMenu);
+    for (int i = 0; i < count; ++i) {
+      MENUITEMINFO mii = {};
+      mii.cbSize = sizeof(mii);
+      mii.fMask = MIIM_FTYPE;
+      if (!GetMenuItemInfo(hMenu, i, TRUE, &mii) || !(mii.fType & MFT_SEPARATOR))
+        continue;
+      bool atEdge = (i == 0 || i == count - 1);
+      MENUITEMINFO prev = {};
+      prev.cbSize = sizeof(prev);
+      prev.fMask = MIIM_FTYPE;
+      bool prevIsSep =
+          (i > 0 && GetMenuItemInfo(hMenu, i - 1, TRUE, &prev) &&
+           (prev.fType & MFT_SEPARATOR));
+      if (atEdge || prevIsSep) {
+        RemoveMenu(hMenu, i, MF_BYPOSITION);
+        changed = true;
+        break;
+      }
+    }
+  }
+}
+
+void FilterTrayMenu(HMENU hMenu) {
+  if (!hMenu)
+    return;
+  // LoadMenuW 返回的是带一层 POPUP 外壳的根菜单，实际菜单项在 GetSubMenu 里。
+  HMENU target = GetSubMenu(hMenu, 0);
+  if (!target)
+    target = hMenu;
+  for (int i = GetMenuItemCount(target) - 1; i >= 0; --i) {
+    UINT id = GetMenuItemID(target, i);
+    if (id != (UINT)-1 && IsRemovedLangBarMenuId(id))
+      RemoveMenu(target, i, MF_BYPOSITION);
+  }
+  RemoveOrphanSeparators(target);
+}
+
+// 按语言环境加载菜单资源（OnClick 与 InitMenu 共用，避免系统菜单飞出时退回英文资源）。
+HMENU LoadTrayMenu(HINSTANCE hInst) {
+  LANGID langid = get_language_id();
+  UINT resId = IDR_MENU_POPUP;
+  if (langid == TEXTSERVICE_LANGID_HANS)
+    resId = IDR_MENU_POPUP_HANS;
+  else if (langid == TEXTSERVICE_LANGID_HANT)
+    resId = IDR_MENU_POPUP_HANT;
+  HMENU menu = LoadMenuW(hInst, MAKEINTRESOURCE(resId));
+  FilterTrayMenu(menu);
+  return menu;
+}
+
+}  // namespace
+
 static void HMENU2ITfMenu(HMENU hMenu, ITfMenu* pTfMenu) {
   /* NOTE: Only limited functions are supported */
   int N = GetMenuItemCount(hMenu);
@@ -162,30 +238,28 @@ STDMETHODIMP CLangBarItemButton::OnClick(TfLBIClick click,
     /* Open menu */
     HWND hwnd = _pTextService->_GetFocusedContextWindow();
     if (hwnd != NULL) {
-      LANGID langid = get_language_id();
-      HMENU menu;
-      if (langid == TEXTSERVICE_LANGID_HANS) {
-        menu = LoadMenuW(g_hInst, MAKEINTRESOURCE(IDR_MENU_POPUP_HANS));
-      } else if (langid == TEXTSERVICE_LANGID_HANT) {
-        menu = LoadMenuW(g_hInst, MAKEINTRESOURCE(IDR_MENU_POPUP_HANT));
-      } else {
-        menu = LoadMenuW(g_hInst, MAKEINTRESOURCE(IDR_MENU_POPUP));
-      }
+      HMENU menu = LoadTrayMenu(g_hInst);
+      if (!menu)
+        return S_OK;
       HMENU popupMenu = GetSubMenu(menu, 0);
       UINT wID = TrackPopupMenuEx(
           popupMenu, TPM_NONOTIFY | TPM_RETURNCMD | TPM_HORPOSANIMATION, pt.x,
           pt.y, hwnd, NULL);
       DestroyMenu(menu);
-      _pTextService->_HandleLangBarMenuSelect(wID);
+      if (wID != 0)
+        _pTextService->_HandleLangBarMenuSelect(wID);
     }
   }
   return S_OK;
 }
 
 STDMETHODIMP CLangBarItemButton::InitMenu(ITfMenu* pMenu) {
-  HMENU menu = LoadMenuW(g_hInst, MAKEINTRESOURCE(IDR_MENU_POPUP));
+  HMENU menu = LoadTrayMenu(g_hInst);
+  if (!menu)
+    return E_FAIL;
   HMENU popupMenu = GetSubMenu(menu, 0);
-  HMENU2ITfMenu(popupMenu, pMenu);
+  if (popupMenu)
+    HMENU2ITfMenu(popupMenu, pMenu);
   DestroyMenu(menu);
   return S_OK;
 }
@@ -293,6 +367,8 @@ std::wstring WeaselTSF::_GetRootDir() {
 }
 
 void WeaselTSF::_HandleLangBarMenuSelect(UINT wID) {
+  if (wID == 0)
+    return;  // 菜单被取消时不向服务端发送 TrayCommand(0)
   std::wstring dir{};
   switch (wID) {
     case ID_WEASELTRAY_RERUN_SERVICE:
@@ -326,11 +402,12 @@ void WeaselTSF::_HandleLangBarMenuSelect(UINT wID) {
     case ID_WEASELTRAY_LOGDIR:
       open(WeaselLogPath().wstring());
       break;
+    // 已屏蔽的入口：即使被旧缓存菜单或外部调用触发，也不再打开 rime.im 链接。
+    case ID_WEASELTRAY_DICT_MANAGEMENT:
+    case ID_WEASELTRAY_SYNC:
     case ID_WEASELTRAY_WIKI:
-      open(L"https://rime.im/docs/");
-      break;
     case ID_WEASELTRAY_FORUM:
-      open(L"https://rime.im/discuss/");
+    case ID_WEASELTRAY_CHECKUPDATE:
       break;
     default:
       m_client.TrayCommand(wID);
diff --git a/WeaselTSF/WeaselTSF.rc b/WeaselTSF/WeaselTSF.rc
index f94d0e2..4b1f91c 100644
--- a/WeaselTSF/WeaselTSF.rc
+++ b/WeaselTSF/WeaselTSF.rc
@@ -65,70 +65,52 @@ END
 
 IDR_MENU_POPUP MENU
 BEGIN
-    POPUP "WeaselTray"
+    POPUP "LangYuTray"
     BEGIN
-        MENUITEM "Settings (&S)",                  ID_WEASELTRAY_SETTINGS
-        MENUITEM "Dictionary manager (&D)",        ID_WEASELTRAY_DICT_MANAGEMENT
-        MENUITEM "User data sync (&N)",            ID_WEASELTRAY_SYNC
+        MENUITEM "LangYu Settings (&S)",            ID_WEASELTRAY_SETTINGS
         MENUITEM SEPARATOR
-        MENUITEM "User folder (&C)",               ID_WEASELTRAY_USERCONFIG
-        MENUITEM "Program folder (&P)",            ID_WEASELTRAY_INSTALLDIR
-        MENUITEM "Log folder (&L)",                ID_WEASELTRAY_LOGDIR
+        MENUITEM "User Data Folder (&C)",           ID_WEASELTRAY_USERCONFIG
+        MENUITEM "Install Folder (&P)",             ID_WEASELTRAY_INSTALLDIR
+        MENUITEM "Logs (&L)",                       ID_WEASELTRAY_LOGDIR
         MENUITEM SEPARATOR
-        MENUITEM "Help (&H)",                      ID_WEASELTRAY_WIKI
-        MENUITEM "Forum (&J)",                     ID_WEASELTRAY_FORUM
+        MENUITEM "Redeploy (&R)",                   ID_WEASELTRAY_DEPLOY
         MENUITEM SEPARATOR
-        MENUITEM "Check for updates (&U)",         ID_WEASELTRAY_CHECKUPDATE
-        MENUITEM "Deploy (&R)",                    ID_WEASELTRAY_DEPLOY
-        MENUITEM SEPARATOR
-        MENUITEM "Restart (&E)",                   ID_WEASELTRAY_RERUN_SERVICE
-        MENUITEM "Exit (&Q)",                      ID_WEASELTRAY_QUIT
+        MENUITEM "Restart Input Service (&E)",      ID_WEASELTRAY_RERUN_SERVICE
+        MENUITEM "Exit Input Service (&Q)",         ID_WEASELTRAY_QUIT
     END
 END
 
 IDR_MENU_POPUP_HANT MENU
 BEGIN
-    POPUP "WeaselTray"
+    POPUP "LangYuTray"
     BEGIN
-        MENUITEM "輸入法設定 (&S)",                  ID_WEASELTRAY_SETTINGS
-        MENUITEM "用戶詞典管理 (&D)",                 ID_WEASELTRAY_DICT_MANAGEMENT
-        MENUITEM "用戶資料同步 (&N)",                 ID_WEASELTRAY_SYNC
-        MENUITEM SEPARATOR
-        MENUITEM "用戶文件夾 (&C)",                  ID_WEASELTRAY_USERCONFIG
-        MENUITEM "程序文件夾 (&P)",                  ID_WEASELTRAY_INSTALLDIR
-        MENUITEM "日誌文件夾 (&L)",                  ID_WEASELTRAY_LOGDIR
+        MENUITEM "狼語設定 (&S)",                    ID_WEASELTRAY_SETTINGS
         MENUITEM SEPARATOR
-        MENUITEM "幫助文檔 (&H)",                   ID_WEASELTRAY_WIKI
-        MENUITEM "參加討論 (&J)",                   ID_WEASELTRAY_FORUM
+        MENUITEM "詞庫資料目錄 (&C)",                 ID_WEASELTRAY_USERCONFIG
+        MENUITEM "程式安裝目錄 (&P)",                 ID_WEASELTRAY_INSTALLDIR
+        MENUITEM "執行日誌目錄 (&L)",                 ID_WEASELTRAY_LOGDIR
         MENUITEM SEPARATOR
-        MENUITEM "檢查新版本 (&U)",                  ID_WEASELTRAY_CHECKUPDATE
-        MENUITEM "重新部署 (&R)",                   ID_WEASELTRAY_DEPLOY
+        MENUITEM "重新部署 (&R)",                     ID_WEASELTRAY_DEPLOY
         MENUITEM SEPARATOR
-        MENUITEM "重啓算法服務 (&E)",                 ID_WEASELTRAY_RERUN_SERVICE
-        MENUITEM "退出算法服務 (&Q)",                 ID_WEASELTRAY_QUIT
+        MENUITEM "重啓輸入服務 (&E)",                 ID_WEASELTRAY_RERUN_SERVICE
+        MENUITEM "退出輸入服務 (&Q)",                 ID_WEASELTRAY_QUIT
     END
 END
 
 IDR_MENU_POPUP_HANS MENU
 BEGIN
-    POPUP "WeaselTray"
+    POPUP "LangYuTray"
     BEGIN
-        MENUITEM "输入法设定 (&S)",                  ID_WEASELTRAY_SETTINGS
-        MENUITEM "用户词典管理 (&D)",                 ID_WEASELTRAY_DICT_MANAGEMENT
-        MENUITEM "用户资料同步 (&N)",                 ID_WEASELTRAY_SYNC
-        MENUITEM SEPARATOR
-        MENUITEM "用户文件夹 (&C)",                  ID_WEASELTRAY_USERCONFIG
-        MENUITEM "程序文件夹 (&P)",                  ID_WEASELTRAY_INSTALLDIR
-        MENUITEM "日志文件夹 (&L)",                  ID_WEASELTRAY_LOGDIR
+        MENUITEM "狼语设置 (&S)",                    ID_WEASELTRAY_SETTINGS
         MENUITEM SEPARATOR
-        MENUITEM "帮助文档 (&H)",                   ID_WEASELTRAY_WIKI
-        MENUITEM "参加讨论 (&J)",                   ID_WEASELTRAY_FORUM
+        MENUITEM "词库数据目录 (&C)",                 ID_WEASELTRAY_USERCONFIG
+        MENUITEM "程序安装目录 (&P)",                 ID_WEASELTRAY_INSTALLDIR
+        MENUITEM "运行日志目录 (&L)",                 ID_WEASELTRAY_LOGDIR
         MENUITEM SEPARATOR
-        MENUITEM "检查新版本 (&U)",                  ID_WEASELTRAY_CHECKUPDATE
-        MENUITEM "重新部署 (&R)",                   ID_WEASELTRAY_DEPLOY
+        MENUITEM "重新部署 (&R)",                     ID_WEASELTRAY_DEPLOY
         MENUITEM SEPARATOR
-        MENUITEM "重启算法服务 (&E)",                 ID_WEASELTRAY_RERUN_SERVICE
-        MENUITEM "退出算法服务 (&Q)",                 ID_WEASELTRAY_QUIT
+        MENUITEM "重启输入服务 (&E)",                 ID_WEASELTRAY_RERUN_SERVICE
+        MENUITEM "退出输入服务 (&Q)",                 ID_WEASELTRAY_QUIT
     END
 END
 

```
