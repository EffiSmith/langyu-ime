# 掘金发布用

> 以下为发布信息，正文从「## 一、先说结论」开始复制。

- 标题：`把 Weasel 右键菜单和 rime.im 链接清零的两种改法`
- 摘要：小狼毫的右键菜单有两套独立实现，只改 `.rc` 永远改不干净；本文给出源码级（C++）与二进制级（UpdateResource）两条已实测通过的改法，含菜单 ID 对照、经典 MENU 模板解析、DLL 占用绕行与验证方法。
- 标签：`C++`、`Windows`、`开源`、`逆向`、`程序员`
- 封面：`docs/promo/png/juejin-cover.png`

---

## 一、先说结论

小狼毫（Weasel）的右键菜单**有两套独立实现**，这是所有“改了没生效”的根源：

| 你右击的位置 | 实现在哪 | 改哪个文件 |
| --- | --- | --- |
| 通知区托盘图标 | `WeaselServer.exe` | `WeaselServer/WeaselServer.rc` + `WeaselTrayIcon.cpp` |
| 任务栏语言栏图标（输入法那个「中」） | `weaselx64.dll` / `weasel.dll` | `WeaselTSF/WeaselTSF.rc` + `LanguageBar.cpp` |

只改 `WeaselServer/` 目录，语言栏那份菜单一个像素都不会变。我一开始就栽在这上面：托盘菜单已经变成自己的文案了，语言栏右击还是老菜单，点「帮助文档」照样跳 `https://rime.im/docs/`。

两条能走通的路：

| 方案 | 前提 | 工时 | 适合谁 |
| --- | --- | --- | --- |
| **A. 源码级改** | 能编译 Weasel（VS2022 + ATL/MFC + Boost + librime 子模块） | 半天 | 要长期维护、要改的不只是菜单 |
| **B. 二进制级改** | 只有官方发布包，没有 C++ 工具链 | 一两小时 | 只想清菜单和链接，不想碰编译环境 |

我两条都实现了，改完的菜单**逐项一致**，可以对照着看。

---

## 二、先搞清楚要删哪些项

菜单项都是 `ID_WEASELTRAY_*` 宏，定义在 `include/resource.h`（`WeaselServer/resource.h` 里重复定义了一份同值宏）。要删的五项：

| 菜单项 | 宏 | ID |
| --- | --- | ---: |
| 用户词典管理 | `ID_WEASELTRAY_DICT_MANAGEMENT` | 40010 |
| 用户资料同步 | `ID_WEASELTRAY_SYNC` | 40012 |
| 帮助文档 | `ID_WEASELTRAY_WIKI` | 40009 |
| 参加讨论 | `ID_WEASELTRAY_FORUM` | 40004 |
| 检查新版本 | `ID_WEASELTRAY_CHECKUPDATE` | 40003 |

保留项：设置 40008、用户文件夹 40007、程序文件夹 40006、日志文件夹 40016、重新部署 40002、退出 40001；TSF 版多一项「重启算法服务」40015。

还有一条**不在菜单里但注册了 handler** 的隐藏入口：官网 `ID_WEASELTRAY_HOMEPAGE = 40005`，代码里 `AddMenuHandler` 注册了 `https://rime.im/`，只是 `.rc` 里没这一行。删菜单的时候顺手一起注销，否则它永远是一个“看不见但能被外部命令触发”的洞。

---

## 三、改法 A：源码级，三层一起改

### A1. `.rc` 里删项 + 换文案

`WeaselServer/WeaselServer.rc` 的 `IDR_MENU_POPUP (105)` 有三块同名资源（简中/繁中/英文，用 `LANGUAGE` 区分），`WeaselTSF/WeaselTSF.rc` 更麻烦，是三个不同 ID：`105`（英文）、`108`（繁中）、`109`（简中）。

```diff
 IDR_MENU_POPUP MENU
 BEGIN
-    POPUP "WeaselTray"
+    POPUP "LangYuTray"
     BEGIN
-        MENUITEM "输入法设定 (&S)",  ID_WEASELTRAY_SETTINGS
-        MENUITEM "用户词典管理 (&D)", ID_WEASELTRAY_DICT_MANAGEMENT
-        MENUITEM "用户资料同步 (&N)", ID_WEASELTRAY_SYNC
+        MENUITEM "狼语设置 (&S)",    ID_WEASELTRAY_SETTINGS
         MENUITEM SEPARATOR
-        MENUITEM "用户文件夹 (&C)",  ID_WEASELTRAY_USERCONFIG
-        MENUITEM "程序文件夹(&P)",    ID_WEASELTRAY_INSTALLDIR
-        MENUITEM "日志文件夹 (&L)",  ID_WEASELTRAY_LOGDIR
+        MENUITEM "词库数据目录 (&C)", ID_WEASELTRAY_USERCONFIG
+        MENUITEM "程序安装目录 (&P)", ID_WEASELTRAY_INSTALLDIR
+        MENUITEM "运行日志目录 (&L)", ID_WEASELTRAY_LOGDIR
         MENUITEM SEPARATOR
-        MENUITEM "帮助文档 (&H)",    ID_WEASELTRAY_WIKI
-        MENUITEM "参加讨论 (&J)",    ID_WEASELTRAY_FORUM
-        MENUITEM SEPARATOR
-        MENUITEM "检查新版本 (&U)",  ID_WEASELTRAY_CHECKUPDATE
-        MENUITEM "重新部署 (&R)",    ID_WEASELTRAY_DEPLOY
-        MENUITEM "退出 (&Q)",        ID_WEASELTRAY_QUIT
+        MENUITEM "重新部署 (&R)",    ID_WEASELTRAY_DEPLOY
+        MENUITEM "退出狼语 (&Q)",    ID_WEASELTRAY_QUIT
     END
 END
```

两个坑：

1. **`.rc` 是 UTF-16LE + BOM**。用编辑器转成 UTF-8 或 GBK 再存，`rc.exe` 编出来就是乱码（我见过最隐蔽的一种：编过了、装上了、菜单文字成方块）。
2. `POPUP "WeaselTray"` 只是菜单**根标题**，不是窗口类名，改它不影响 `GetSubMenu(hMenu, 0)`；但窗口类名 `WeaselTray` 属于内部标识，别动。

### A2. 用上游留的空钩子做运行时兜底

`WeaselServer/SystemTraySDK.cpp` 里 `LoadMenu` → `GetSubMenu` → 调 `CustomizeMenu(hSubMenu)` → `TrackPopupMenu`，而 `WeaselTrayIcon::CustomizeMenu(HMENU)` 上游本来就是**空实现**——正好是留给二次开发的钩子。

```cpp
void WeaselTrayIcon::CustomizeMenu(HMENU hMenu) {
  // 按位置倒序删，删完再清多余分隔线，避免“删完留一串横线”
  RemoveMenuItems(hMenu, kRemovedTrayMenuIds, std::size(kRemovedTrayMenuIds));
  RemoveOrphanSeparators(hMenu);
}
```

`RemoveMenuItems` 用 `MF_BYPOSITION` **倒序**删，这个细节不能省：正序删会让后面的下标整体前移，删一半、错一半。

### A3. 注销 handler，防止“空命令”

```diff
 void WeaselServerApp::SetupMenuHandlers() {
   m_server.AddMenuHandler(ID_WEASELTRAY_SETTINGS, /* ... */);
-  m_server.AddMenuHandler(ID_WEASELTRAY_DICT_MANAGEMENT, /* /dict */);
-  m_server.AddMenuHandler(ID_WEASELTRAY_SYNC, /* /sync */);
-  m_server.AddMenuHandler(ID_WEASELTRAY_WIKI, [](open) { open(L"https://rime.im/docs/"); });
-  m_server.AddMenuHandler(ID_WEASELTRAY_HOMEPAGE, /* https://rime.im/ */);
-  m_server.AddMenuHandler(ID_WEASELTRAY_FORUM, /* https://rime.im/discuss/ */);
-  m_server.AddMenuHandler(ID_WEASELTRAY_CHECKUPDATE, check_update);
+  // 已删除的入口不再注册 handler
   m_server.AddMenuHandler(ID_WEASELTRAY_INSTALLDIR, /* ... */);
```

「删了菜单项会不会崩溃」不用猜，看 `WeaselServerImpl.cpp` 的原生兜底：

```cpp
std::map<UINT, CommandHandler>::iterator it = m_MenuHandlers.find(uID);
if (it == m_MenuHandlers.end()) {
  bHandled = FALSE;
  return 0;   // 查不到就安全空转
}
```

### A4. TSF 才是关键：两条路径都要封

语言栏右击有**两个入口**，而且 `rime.im` 那两个链接是在 TSF 进程里**直接 `open()`**，根本不经过服务端 handler——只删服务端 handler 拦不住。

```cpp
// LanguageBar.cpp
// 入口 1：OnClick 里 TF_LBI_CLK_RIGHT，TrackPopupMenu 用 TPM_RETURNCMD
// 入口 2：InitMenu(ITfMenu*)，系统输入法浮出菜单，上游这里写死加载英文 IDR_MENU_POPUP
```

我做的事：两个入口统一走 `LoadTrayMenu(g_hInst)`（按 `get_language_id()` 选简/繁/英），顺带修掉上游 `InitMenu` 写死英文的问题；`_HandleLangBarMenuSelect` 的 `switch` 里把五个被删 ID 统一空分支 `break`，彻底断掉 `open()`。

```diff
 void WeaselTSF::_HandleLangBarMenuSelect(UINT wID) {
+  if (wID == 0)
+    return;  // Esc 或点外部取消菜单时，别向服务端发 TrayCommand(0)
   switch (wID) {
-    case ID_WEASELTRAY_WIKI:    open(L"https://rime.im/docs/");    break;
-    case ID_WEASELTRAY_FORUM:   open(L"https://rime.im/discuss/"); break;
+    case ID_WEASELTRAY_DICT_MANAGEMENT:
+    case ID_WEASELTRAY_SYNC:
+    case ID_WEASELTRAY_WIKI:
+    case ID_WEASELTRAY_FORUM:
+    case ID_WEASELTRAY_CHECKUPDATE:
+      break;
```

`wID == 0` 那一行是被测试逼出来的：`TPM_RETURNCMD` 模式下用户按 Esc，返回 0，原来的代码会把 0 当命令发给服务端。菜单项删掉之后这个 0 更容易落到 `default` 分支，必须挡住。

---

## 四、改法 B：不装 C++ 环境，直接改二进制

只有官方 0.18.0 安装包、没有 VS/Boost/librime 的时候，这条路更快。**改资源，不改代码段**。

### B1. 解析并重建 RT_MENU

经典 `MENU` 模板结构（`rc.exe` 生成的就是这个，version = 0）：

```text
WORD version(=0) | WORD headerSize | WORD flags(MF_POPUP=0x0010) | 宽字符串名称\0
然后逐项：WORD flags | WORD id | 宽字符串文本\0
最后一项 flags 要置 MF_END(0x0080)
分隔符：6 个零字节（flags=0, id=0, 空串）
```

C# 里用 `BeginUpdateResource / UpdateResource / EndUpdateResource` 整体重写：

```csharp
// 保留原根头，只重建子菜单体
byte[] result = new byte[rootHeaderLen + body.Count];
Buffer.BlockCopy(orig, 0, result, 0, rootHeaderLen);
body.CopyTo(result, rootHeaderLen);
```

`body` 由 6 项（服务端）/ 7 项（TSF）+ 分隔符拼出来，和源码级那份菜单**逐项对齐**：

```text
服务端 8 行：狼语设置(40008) | sep | 词库数据目录(40007) 程序安装目录(40006) 运行日志目录(40016) | sep | 重新部署(40002) 退出狼语(40001)
TSF  10 行：… 重新部署(40002) | sep | 重启输入服务(40015) 退出输入服务(40001)
```

关键点是先按 `EnumResourceNames(RT_MENU)` 把每个语言变体都枚举出来（DLL 是 105/108/109 三个 ID，EXE 是同名资源挂在多个 `LANGUAGE` 槽上，靠 `0x0804 / 0x0404 / 0x0409` 分简繁英），再逐个 `UpdateResource` 写回。

**顺序很重要**：`UpdateResource` 会重建 `.rsrc` 段，可能移动 `.rdata` 偏移；所以必须在改完菜单**之后**再做原地字符串替换，否则你算好的偏移全废。

### B2. 把 rime.im 链接清零：等长补零

不能删字符串——删了要改 `.rdata`、改重定位、改引用，风险指数级上升。做法是**原地覆盖成 `about:blank` + 补 `0x00` 到原长度**：

```powershell
$urls = @(
  'http://rime.github.io/release/weasel/appcast.xml',
  'http://rime.github.io/testing/weasel/appcast.xml',
  'https://rime.github.io/',
  'https://rime.im/discuss/',
  'https://rime.im/docs/',
  'https://rime.im/'
)
$replacement = 'about:blank'
# UTF-16LE 与 ASCII 两种编码各扫一遍，长度不足用 0x00 补齐
```

三个二进制改完**净增 33280 B**（新增 9 档图标组，菜单资源变小抵消了一部分），`.text` 一个字节没动。窗口类名 `WeaselTray` 保留——它是内部标识，不出现在任何菜单文字里。

---

## 五、验证：别靠“看着像改了”

源码级这条，我把能验的都验了（`/W4 /WX` 零告警，链接成 DLL 后 `LoadMenuW` 做运行时断言，`TOTAL_FAILURES=0`）：

| 检查项 | 结果 |
| --- | --- |
| `rc.exe` 编译改后两份 `.rc` | 退出码 0 |
| 服务端简中菜单 | 8 行 = 6 项 + 2 分隔线，ID 依次 `40008,40007,40006,40016,40002,40001` |
| TSF 105/108/109 | 各 10 行 = 7 项 + 3 分隔线，非分隔项 ID `40008,40007,40006,40016,40002,40015,40001` |
| 五个被删 ID | 加载后菜单中均不存在 |
| 位置 0（双击默认项） | 均为 `40008`，双击行为正常 |
| 中文文案 | 逐字匹配，无乱码 |
| 幂等性 | 同一菜单再跑一遍过滤，结果不变 |

其中一条是真被测试逼出来的：**TSF 的 `FilterTrayMenu` 如果直接遍历 `LoadMenuW` 返回的根菜单，只会看到外层一层 `POPUP` 壳**，里面真正的菜单项一个都过滤不到。必须先 `GetSubMenu(hMenu, 0)`。

二进制这条的验证更粗暴也更快：改完直接搜字节——UTF-16LE 搜得到 `狼语`、搜不到 `小狼毫`，UTF-16 与 ASCII 都搜不到 `rime.im`，然后右击两个图标看菜单。

---

## 六、最容易翻车的三件事

### 1. 只结束 `WeaselServer.exe`，DLL 覆盖不上

语言栏菜单的代码在 `weaselx64.dll` / `weasel.dll` 里，这两个 DLL 被 **TSF 宿主进程**（`explorer.exe`、浏览器、Office、终端）加载着。结束 `WeaselServer.exe` 完全不会释放它们的锁。

Windows 允许**重命名正在加载的 DLL**，所以绕法是先改名腾位再拷入：

```powershell
try   { Copy-Item $src $dst -Force -ErrorAction Stop }
catch { Move-Item $dst "$dst.locked" -Force; Copy-Item $src $dst -Force }
```

**但改完仍要注销重登**：已加载旧 DLL 的进程内存里还是旧菜单代码，进程不重启就一直看到老菜单。这是我第一次改完“以为没生效”的真正原因。

### 2. `.rc` 的编码

`.rc` 必须是 UTF-16LE BOM。`git apply` 也要用 `--binary` 格式打补丁，纯文本 diff 打进去会把编码搞坏。

### 3. 「检查新版本」删了，自动更新还在

删菜单项 + 注销 handler，只是去掉了**手动入口**。`WeaselServerApp.cpp` 里的 `win_sparkle_init()` 照样在启动时初始化 WinSparkle。要彻底不联网，得把 `win_sparkle_init()` 和 `win_sparkle_set_registry_path` 一起去掉（不影响打字和重新部署）。

---

## 七、两条路怎么选

| 你的情况 | 选 |
| --- | --- |
| 有完整 C++ 工具链、后续还要改图标/文案/行为 | A，改完能长期维护 |
| 只想清菜单和链接、随包分发 | B，脚本化、可一键复现 |
| 两者都要，且发布物必须可审计 | A 做源码补丁、B 做发布链，两者逐项对齐 |

**合规提醒**：无论走哪条，改了 Weasel 就得按 GPLv3 分发包内所有改动，并且如实说明是「源码修改后编译」还是「官方二进制打补丁」。我这边两个目录都公开了：源码级是 `.patch` + 5 个改后源文件 + diff + 测试日志，二进制级是三个补丁脚本 + `pristine/` 原样件（可 `fc /b` 逐字节比对）。

顺带说一句：**ATL/MFC 组件没装**是源码级最常见的卡点，报错长这样——`WeaselServer\stdafx.h(26,10): error C1083: 无法打开包括文件: "atlbase.h"`。装 VS Installer 里「适用于 v143 生成工具的 C++ ATL」即可。

---

改完的效果：托盘右击 6 项、语言栏右击 7 项，全是自己的文案，rime.im 与 appcast 链接归零。

完整补丁、脚本、验证日志都在仓库里：`https://github.com/EffiSmith/langyu-ime`，目录 `weasel-menu-patch/`（源码级）和 `weasel-patch/`（二进制级）。

如果你们也在改小狼毫，想听两句实话：**这套“两份菜单、三层过滤”的改法有没有更省事的做法**？以及 `InitMenu` 那条路径（系统输入法浮出菜单）在 Win11 上还有没有别的坑——我只在 24H2 上验过。
