# NOTICE — 狼语输入法 (LangYu)

**版本**：v1.5.11
**版权**：Copyright (C) 2026 EffiSmith
**许可**：GNU General Public License v3.0（全文见 `LICENSE`）

---

## 〇、v1.5.11 修了什么（装完刚打字没反应、包内混入残留文件）

| 问题 | 原因 | 现在的做法 |
| --- | --- | --- |
| 安装显示完成后立刻打字没候选词，像空的，过一两分钟自己又好了 | 旧版安装器先把 `WeaselServer` 启动起来，再铺外观、改方案列表、跑部署；而 `WeaselDeployer.console.exe /deploy` 实测 0.5 秒就把活交出去退出了，紧接着安装器 `StopServer` 重启服务，正好把后台编译到一半的词典杀掉重来，重启后要再花半分钟到一两分钟重建 | 服务全程保持停止，先铺外观与方案列表，再跑首次部署并真正等到 `user.yaml` 的 `last_build_time` 前进、词库二进制生成完，最后只启动一次服务，不再中途杀掉重编 |
| 安装目录 `ime` 里出现 `WeaselServer.exe.bak-brand`（3.8 MB）和上游的 `uninstall.exe` | `build\payload` 目录多次构建没有清空，上一次组装留下的备份文件、上游卸载程序被反复带进 `payload.zip`；新包装进老目录也不会删旧残留 | 每次构建先清空 `build\payload` 再组装，安装包 `ime` 目录只含本次组装产物；安装时顺手删掉老目录里的这两个文件 |
| 覆盖安装时 `System32` / `SysWOW64` 报“正被其它程序占用，重启后替换”，留下 `.new`、`.replaced` | 旧文件改名目标固定叫 `.replaced`；上一次留下的 `.replaced` 被十几个 GUI 进程映射着删不掉，而 .NET 的 `File.Move` 遇到同名目标存在就失败，重试 5 次必败 | 改名改用带时间戳 / 唯一编号的名字（如 `.old-2026122921xx`），不再跟锁死的旧文件撞车；装完顺手清理残留的 `.new` / `.replaced` |

## 〇-1、v1.5.10 修了什么（随包方案编译失败、方案列表被覆盖）

| 问题 | 原因 | 现在的做法 |
| --- | --- | --- |
| 随包的 `langyu_pinyin` 方案一直没编译出来，打字走的其实是机器上原有的那套方案 | `langyu_pinyin.schema.yaml` 写的是 `punctuator: import_preset: punctuation`，而 `punctuation.yaml` 里只有 `full_shape` / `half_shape` 两个段落，没有叫 `punctuator` 的段落；Rime 报 `failed to include section punctuation:punctuator`，整个方案构建中止 | 改成 `import_preset: default`，从 `default.yaml` 的 `punctuator` 段落取；重新部署后 `langyu.table.bin` 27.7 MB 正常生成，即随包的 89 万条词库 |
| 装过雾凇拼音的机器上，随包词库不生效，打出来的词跟出厂对不上 | 用户目录里 `default.custom.yaml` 的 `schema_list` 会盖掉随包 `default.yaml` 的收敛结果，里面通常只写 `rime_ice` | 安装时把 `langyu_pinyin` 插到 `schema_list` 第一位，其余方案原样保留；改写前留 `default.custom.yaml.bak-langyu` |

## 〇-2、v1.5.9 修了什么（托盘菜单、更新入口、皮肤与文档）

| 问题 | 原因 | 现在的做法 |
| --- | --- | --- |
| 右键输入法图标会弹出上游那套菜单（输入法设定 / 用户词典管理 / 用户资料同步 / 帮助文档 / 参加讨论 / 检查新版本 / 退出算法服务） | 关托盘的 `style/display_tray_icon: false` 只写在出厂皮肤里，老用户的 `weasel.custom.yaml` 里仍是 `true`，升级也不会改到 | 安装时单独校一遍这一行：不论用户有没有换过配色，都保证它是 `false`；只动这一行，其余 style 设置原样保留 |
| "检查新版本"通向的是上游更新服务器 | 那是上游 WinSparkle 的入口 | 关掉上游自动检查；狼语托盘换成"检查新版本"→ 打开 GitHub 发布页，后台不发起任何请求 |
| 关更新的开关写错名字和类型，等于没关 | WinSparkle 0.9.2 只认 REG_SZ 的 `CheckForUpdates`，DWORD 或别的名字都读不到；值不存在时它第二次启动还会弹授权框 | 改写 `CheckForUpdates`（字符串）为 `0`，并清掉 v1.5.8 误写的 `check_update` |
| 工作台只有 6 张皮肤卡片，实际有 8 套 | `dsh_day` / `dsh_night` 没进程序内的皮肤表，点了不生效、选中态也标不出来；"默认"标记还挂在不是默认的那套上 | 皮肤表补齐 8 套，"默认"改挂在实际默认的钢青 |
| 卸载不会还原工作台里改过的用户配置 | 还原只认安装时写的时间戳备份，不认工作台写的 `.bak-langyu` | 两种备份都认，取最近一份 |
| 密钥里带竖线时保存错位 | 前后端直接用竖线拼接分段 | 每个字段单独 URL 编码，后端先解码再校验 |
| 明文密钥升级加密失败时没有任何提示 | 迁移路径没走提示 | 加密接口不可用就记一条，保存后在工作台提示 |
| 文档与实现对不上 | — | 版本号统一 v1.5.9；雾凇词库、OpenAI 等待上限、更新开关三处口径改正 |

## 〇-3、v1.5.8 修了什么（升级覆盖与若干遗留项）

| 问题 | 原因 | 现在的做法 |
| --- | --- | --- |
| 升级安装只换掉了主程序，`ime\` 目录还是旧版 | 解压时用 `File.Create` 直接覆盖，任何一个文件被输入法宿主映射住就抛异常，整个安装停在"正在写入文件"，目录里留下半新半旧 | 逐文件容错 + 重试，失败只跳过并记账，安装继续；被跳过的文件在完成页列出来 |
| 改写 `System32\weasel.dll` 失败、安装中断 | 改名失败后异常被吞，紧接着直接覆盖同一个被占用的文件，必然抛 IOException | 改名失败先重试 5 次；仍不行就登记成重启后替换（`MoveFileEx` 延迟替换），安装不再中断，并明确提示"重启后生效" |
| 备份目录里存的是狼语自己的 DLL，小狼毫原件丢失 | 备份只看"备份文件是否存在"，第二次安装起就把已替换过的文件当原件存 | 备份前先比对目标与源文件体积，认得出是自己的就不备份 |
| 卸载提示"已删除"但其实没删掉 | `File.Move` 失败被吞，随后无条件记"已删除" | 只按文件是否真的消失来记录；仍在就登记重启后删除并如实说明 |
| OpenAI 引擎长句一律"识别出错" | 两种引擎共用 9 秒等待，而 OpenAI 是整段上传 | 按音频时长给预算：30 秒 + 音频时长，最长约 88 秒（录音本身有 58 秒上限） |
| 上游 WeaselServer 可能联网检查更新 | 随包的上游二进制自带 WinSparkle，默认周期访问 http 的 appcast | 安装时写注册表关掉自动检查（当时的写法并不生效，v1.5.9 已改为 REG_SZ 的 `CheckForUpdates`） |
| 密钥加密失败时静默明文落盘 | `Protect` 的异常被吞 | 保存后在工作台直接提示"密钥没能加密保存" |
| 改用户 Rime 配置不留底 | 直接覆盖 | 首次改写前留 `*.bak-langyu` 原件，只留一份 |
| 自动上屏会打断用户正按着的 Ctrl/Shift | 对所有修饰键盲发 KEYUP | 只放开此刻真的按住的键 |

---

## 一、本程序基于什么改造

狼语输入法是在 **小狼毫 / Weasel** 基础上改造而来的衍生作品。

| 项 | 内容 |
| --- | --- |
| 上游项目 | 小狼毫 / Weasel — Rime 输入法引擎的 Windows 前端 |
| 上游仓库 | <https://github.com/rime/weasel> |
| 基线版本 | Weasel 0.18.x（上游 tag `0.18.0`） |
| 上游基线源码 | <https://github.com/rime/weasel/tree/0.18.0> |
| 上游许可 | GNU GPL v3 |
| 原始版权 | 归 Rime / Weasel 项目及其各位贡献者所有 |

按 GNU GPL v3 的要求，本程序在此明确声明上述派生关系；原作品的版权、许可与免责声明均予保留，不因本项目的修改而改变。

**本安装包随包分发改造过的上游 Weasel 二进制组件**（`ime\` 目录：`weaselx64.dll`、`weasel.dll`、`WeaselServer.exe`、`rime.dll`、`WinSparkle.dll`、`WeaselDeployer.console.exe` 等），不是"由使用者自行安装上游"。这些文件是在上游 0.18.0 官方发布二进制上做品牌化改造得到的，改造内容与复现方式见第二节、第三节。

## 二、我改了什么（GPLv3 §5a 要求的修改声明）

修改起始时间：**2026 年 12 月**

### 2.1 输入法本体之外的部分（C# 与页面，源码完整随包）

总体方向：**把原来以 C++ 实现的界面与交互层，用 C# 重写为语音输入层与 WebView2 工作台（其间对上游源码做了翻译、改写与删减），输入法内核仍由 Rime 提供。**

| 方面 | 改动 |
| --- | --- |
| 主体实现 | 设置面板、状态窗口、托盘交互由 C++ 自绘改为 **C# (WinForms) + WebView2 工作台** 实现 |
| 语音输入 | **新增**语音输入模块：全局热键、麦克风采集、云端识别（讯飞听写 / OpenAI 兼容双引擎）、文本注入 |
| 文本后处理 | **新增**场景感知与可插拔文本管线（识别纠错、按写作场合决定标点策略） |
| 配置桥接 | **新增** Rime 配置读写层：候选窗配色、自定义短语、热词的落盘与部署（改写前先留 `.bak-langyu` 原件） |
| 界面 | 工作台六页：语音输入 / 识别历史 / 词库 / 皮肤 / 输入法 / 设置 |
| 图标 | 全套图标重制（托盘三态、程序、快捷方式、安装包） |
| 皮肤 | 新增候选窗外观文件 `assets/skin/weasel.custom.yaml`（8 套配色，默认"钢青"），**随包分发**；安装时写入当前用户的 `%APPDATA%\Rime\weasel.custom.yaml`。这是本项目原创的配置文件，不是上游文件。若目标机器已有用户自己的配色，安装器会先备份再升级、或原样保留不动 |
| 安装 | **新增**独立的单文件安装程序（payload 内嵌），把输入法注册进 Windows 的 TSF 输入法列表；安装需要管理员授权 |
| 方案 | **新增**默认输入方案 `langyu_pinyin.schema.yaml`，并把 `default.yaml` 的 `schema_list` 收敛到该方案（上游 data 目录只有词典、没有方案文件，不改的话干净机器装完打不出中文） |

为什么皮肤要随包：Rime 的候选窗外观只由**用户目录**的 `weasel.custom.yaml` 决定，共享目录里那份上游 `weasel.yaml` 的默认值是 `aqua`（竖排、小字、系统蓝条）。这个文件如果不随包铺到用户目录，装到另一台电脑上候选窗就是上游默认样子——所以安装器会把它写进去。

### 2.2 对上游 Weasel 二进制所做的改造

这一层**不是重新编译**，而是对官方 0.18.0 发布二进制做资源与字符串替换：

| 文件 | 上游字节数 | 随包字节数 | 做了什么 |
| --- | --- | --- | --- |
| `weaselx64.dll`（64 位 TSF 组件） | 1 076 736 | 1 111 040 | UTF-16LE 品牌串替换（"小狼毫" → "狼语"）；新增一个 langid=0 的图标组遮蔽原图标组（原有图标组与 id 1–24 仍保留在文件里，外显图标取到的是新的狼耳图标） |
| `weasel.dll`（32 位 TSF 组件） | 935 424 | 969 728 | 同上 |
| `WeaselServer.exe`（输入法服务/托盘） | 2 232 320 | 2 266 112 | 品牌串替换；替换托盘与程序图标资源组 |
| `WeaselDeployer.console.exe` | 1 200 128 | 1 200 128 | **未改动**，上游原版，仅用作 `/deploy` 命令行部署器（用户看不到其界面） |
| `WeaselDeployer.exe` | — | 39 424 | **非上游文件**，狼语自写的桩程序，双击时打开狼语工作台；源码见 `src/LangYu/Tools/WeaselDeployerStub.cs` |
| `rime.dll`（Rime 引擎本体）、`WinSparkle.dll`、`WeaselLanguageProfile.ps1`、`dpi.txt`、`README.txt`、`start_service.bat`、`stop_service.bat` | — | 原样 | 未改动 |
| `data\`（上游 54 个文件，14.3 MB） | — | 原样 + 本项目方案 | Rime 上游输入方案与词典原样随包；另新增 `langyu_pinyin.schema.yaml` 并把 `default.yaml` 的 `schema_list` 收敛到它 |
| `data\cn_dicts\`（4 个文件，约 27 MB） | — | **非上游文件** | 通用拼音字表与词库（`8105` / `base` / `ext` / `others`），取自雾凇拼音 rime-ice，按 GPLv3 随包；`data\langyu.dict.yaml` 是本项目新写的词库总表，把这些表挂到 `langyu_pinyin` 方案下。**不随腾讯词库**（`tencent` 系列约 32 MB），也不随任何个人业务词库 |

**不再随包的上游文件**：`WeaselSetup.exe`（上游设置程序，本产品用自己的工作台替代）、`uninstall.exe`（上游 NSIS 卸载器，本产品有自己的卸载程序）。

改造只动 `.rsrc` 资源段与字符串常量，不改代码段，因此输入法行为与上游 0.18.0 一致；改动的目的是让用户在系统输入法列表、任务栏与语言栏里看到的是"狼语输入法"而不是上游品牌名。

上述修改部分与原始作品一样，均以 GNU GPL v3 授权。

## 三、怎么拿到完整对应源码

GPLv3 要求分发可执行文件时一并提供对应源码（Corresponding Source）。本程序的对应源码由三部分构成：

| 部分 | 内容 |
| --- | --- |
| 1. 本项目源码 | 全部 C# 源码、HTML 界面、构建脚本、`weasel-patch\` 补丁脚本、`LICENSE`、本 `NOTICE.md` |
| 2. 上游 0.18.0 源码 | <https://github.com/rime/weasel/tree/0.18.0> |
| 3. 上游原始文件 | 源码包 `weasel-patch\pristine\` 内：4 个待改造的二进制、`rime.dll` / `WinSparkle.dll` 等原样件、`LICENSE.txt`，以及整套 `data\` 词库（54 个文件，14.3 MB）。用于逐字节比对、作为补丁输入，也保证评审者不装官方小狼毫就能把安装包重建出来 |

获取方式：

- **随安装包同目录提供**：`langyu-src-v1.5.9.zip`
- **公开仓库**：`https://atomgit.com/gcw_8Mf8PeHV/langyu-ime`
- 构建步骤见 `docs/构建说明.md` 与 `weasel-patch/README.md`

关于输入法本体的二进制：它们由"上游 0.18.0 发布二进制 + `weasel-patch\patch-strings.ps1` + `weasel-patch\patch-icons.ps1`"得到，脚本、原始文件、上游源码三者齐备，任何人都可以复现或审计每一处改动。本项目**没有**在源码级重新编译上游（没有复现上游的 MinGW/Boost 构建环境），也不声称是源码编译产物。

源码包内不含以下内容，它们不属于本作品的对应源码：

- 讯飞语音听写服务的密钥与服务端
- Microsoft Edge WebView2 运行时（系统组件，安装包内附带的是可再分发的 SDK 运行时 DLL）
- 上游 Weasel 的**安装包**（如需自行编译上游，请到上面的上游链接取源码）

## 四、第三方组件

| 组件 | 用途 | 许可 / 条款 |
| --- | --- | --- |
| 小狼毫 / Weasel 0.18.0 | 输入法内核与 TSF 组件，**随包分发改造版** | GNU GPL v3 |
| Rime 词库与 `opencc` 数据 | 拼音、笔画、仓颉词典与简繁转换 | GNU GPL v3 / 上游各数据文件自带许可 |
| 雾凇拼音 rime-ice 字表与词库 | 随包分发的通用拼音词库（`cn_dicts\8105` / `base` / `ext` / `others`，约 27 MB） | GNU GPL v3（<https://github.com/iDvel/rime-ice>）。词库本身就是纯文本 YAML，属于其对应源码，随包与公开仓库内均可取得 |
| Microsoft Edge WebView2 SDK | 工作台界面渲染 | 微软软件许可条款，随程序分发运行时 DLL |
| 讯飞开放平台 · 语音听写（大模型） | 语音转文字（可选引擎） | 讯飞服务条款，需使用者自行申请密钥 |
| OpenAI 兼容 /audio/transcriptions 服务 | 语音转文字（可选引擎） | 由使用者自行选择的服务商条款 |
| .NET Framework 4.x | 运行环境 | 系统组件 |

### 关于雾凇拼音（rime-ice）

雾凇拼音（`https://github.com/iDvel/rime-ice`，GNU GPL v3）是 Rime 生态中广受欢迎的输入方案。

**随包分发的是雾凇拼音（rime-ice）的通用词库，不随包分发它的方案文件。** 具体是 `data\cn_dicts\` 下的 4 个词库（`8105` / `base` / `ext` / `others`，约 27 MB），全部取自上游原样文件、逐字节未改，通过本项目新写的 `data\langyu.dict.yaml` 挂到 `langyu_pinyin` 方案下；上游的 `rime_ice.schema.yaml` 等方案文件不在包内。其余随包的是 Rime 官方朙月拼音等词典与 `essay.txt` 词频表，出厂也不预置任何行业短语与热词（均为空，由使用者自行填写）。若使用者已在自己的小狼毫中安装雾凇拼音，狼语输入法会以 Rime 生态的常规方式与之配合，不修改其方案文件。

## 五、与已装小狼毫的关系

狼语输入法复用上游同一套 COM CLSID 与 TSF LanguageProfile 注册点位（这是改造二进制才能做到的，无法另起一套 GUID），因此：

- 安装时会**接管** `HKLM\SOFTWARE\WOW6432Node\Rime\Weasel` 等注册位置，并替换 `System32`/`SysWOW64` 下的 `weasel.dll`；
- 安装程序会在接管前**备份**这些注册表项与系统 DLL，卸载时**还原**；
- 仍然建议：如果你的机器上已经装了官方小狼毫，先卸载小狼毫再装狼语，避免两套服务争同一个命名管道。

## 六、免责声明

本程序不提供任何担保。使用本程序产生的任何后果（包括识别错误、文本误输入、数据丢失）由使用者自行承担。详见 `LICENSE` 第 15、16 条。

## 七、联系

- 作者：EffiSmith
- 仓库：`https://atomgit.com/gcw_8Mf8PeHV/langyu-ime`
