# 狼语输入法 · LangYu IME

面向 Windows 的中文输入法，内置**双引擎语音输入**（讯飞听写 / OpenAI 兼容协议），基于小狼毫（Weasel）分发形态改造，采用独立的前端工作台与模块化的识别管线。

![狼语输入法](docs/promo/png/hero-16x9.png)

![工作台巡览：语音输入 / 词库 / 输入法 / 设置](docs/promo/png/langyu-workbench.gif)

- 作者：EffiSmith
- 许可：[GPLv3](LICENSE)
- 派生声明：[NOTICE.md](NOTICE.md)
- English：[README.en.md](README.en.md)
- 下载：[Releases](https://github.com/EffiSmith/langyu-ime/releases)

---

## 这是什么

狼语输入法的目标是解决"中文输入法在办公与长文本场景下的实际摩擦"：

- 候选词位置记忆，常用字自动提前
- 语音说话直接上屏，不切窗口
- 设置、词库、皮肤全部集中在一个本地工作台里
- 无账号、无云同步、无遥测

它不是"套壳输入法"：语音识别、文本管线、场合感知都是独立实现，可单独阅读与替换；候选词学习沿用 Rime 上游的 user_dict 机制。

---

## 核心特性

| 模块 | 能力 |
|---|---|
| 语音输入 | 讯飞听写（流式 WebSocket）与 OpenAI 兼容协议（整段上传）双引擎，界面上切换 |
| 文本管线 | 空白与中英边界规范化、句尾补句号（不改写你的原话） |
| 场合感知 | 按前台进程识别写作场合（办公 / 聊天 / 代码 / 终端 / 文档 / 邮件），调整输出风格 |
| 候选词学习 | 沿用 Rime 上游的 user_dict：选过的词下次靠前，零额外体积 |
| 工作台 | 6 个页面：语音 / 历史 / 词库 / 皮肤 / 输入法 / 设置，WebView2 渲染 |
| 输入方案 | 随包自带 `langyu_pinyin`（雾凇通用词库 89 万条，每台机器都一样）；若你本机已经配过别的方案，安装时会把狼语拼音插到方案列表第一位，原方案照样留着 |
| 皮肤 | 极简白、钢青等多套配色 |
| 隐私 | 配置与历史只落本机 `%APPDATA%\狼语输入法\`，不上传 |

---

## 快速开始

### 安装

1. 下载 `狼语输入法安装程序.exe`
2. 双击安装（装到 `C:\Program Files\狼语输入法`，会弹一次管理员确认）
3. 装完 `Win+Space` 里选「狼语输入法」打拼音；按 Alt 说话上屏
4. 桌面会出现「狼语输入法」快捷方式，双击打开工作台

> 输入法本体要写 `System32\weasel.dll` 和 `HKLM` 注册表，所以安装必须管理员权限。装前会备份原文件，卸载时自动还原。

### 说话

1. 打开工作台 →「设置」→「语音引擎」，选择讯飞听写或 OpenAI 兼容
2. 填入你自己的密钥，点「保存密钥」，看到绿字「已配置」即可
3. 默认热键是 **Alt**（左、右都认）：按一下开始说话，再按一下结束并上屏
4. 热键可在「设置」里改成别的键，也可设为"Alt 左右都行"

> 密钥只写在本机 `%APPDATA%\狼语输入法\config.ini`，不随安装包分发，不上传任何服务器。
> 你说话时的音频只发给你自己填的那家语音服务商。另外，随包的上游输入法服务（WeaselServer）本身带一个更新检查组件，安装时已把它的自动检查关死（`HKCU\Software\Rime\Weasel\Updates` 下 `CheckForUpdates` 字符串值设为 `0`；这是 WinSparkle 唯一认的值名和类型）。上游那个默认托盘图标也一并关掉了；输入法本体三个二进制的右键菜单资源已在二进制里重写：删掉「用户词典管理 / 用户资料同步 / 帮助文档 / 参加讨论 / 检查新版本」五项，保留狼语品牌的 6 项（托盘）/ 7 项（语言栏），内嵌的 `rime.im`、`rime.github.io` 链接全部清零。狼语自己的托盘里也有「检查新版本」，点开的是 GitHub 发布页（与下文公开仓库一致），后台不发任何请求。

---

## 语音引擎配置

### 选项一：讯飞听写

- 到讯飞开放平台开通「语音听写（流式版）」，拿到 APPID / APIKey / APISecret
- 在工作台填入三项，保存即可
- 采用 `spark_asr_v2` 域，16kHz / 16bit / 单声道，边录边发

### 选项二：OpenAI 兼容协议

任何实现了 `POST {base}/audio/transcriptions` 的服务都能接：

| 服务 | 接口地址示例 | 模型名示例 |
|---|---|---|
| OpenAI 官方 | `https://api.openai.com/v1` | `gpt-4o-transcribe` |
| 硅基流动 | `https://api.siliconflow.cn/v1` | 见其控制台 |
| 阿里百炼兼容模式 | `https://dashscope.aliyuncs.com/compatible-mode/v1` | `paraformer-v2` |

工作台上填「接口地址 / 模型名 / API Key」三项。这条链路是**整段上传**：录音期间不发请求，说完一次性把 WAV 上传上去，适合说长句。

---

## 从源码构建

需要 .NET Framework 4.0（Windows 自带）与 WebView2 Runtime。

编译要引用两个 WebView2 托管 DLL：`Microsoft.Web.WebView2.Core.dll`、`Microsoft.Web.WebView2.WinForms.dll`；运行还需要原生 `WebView2Loader.dll`。三者未随仓库分发（体积大且有独立许可）。`lib/WebView2/` 下要凑齐四个文件：上面两个托管 DLL、`WebView2Loader.dll`、`runtimes/win-x64/native/WebView2Loader.dll`。获取途径：

- NuGet 包 `Microsoft.Web.WebView2` 解压后的 `lib/net45/` 目录
- 已安装 WebView2 应用的安装目录

```powershell
pwsh -File build.ps1
```

产物在 `build\out\`：

- `狼语输入法.exe` — 主程序
- `狼语输入法安装程序.exe` — 单文件安装器（payload 内嵌）
- `langyu.ico` — 图标

编译只用 `csc.exe`，不依赖 MSBuild / NuGet，方便审计。

---

## 目录结构

```
src/LangYu/
  Engine/InputEngine.cs    主程序、AsrClient、工作台宿主、热键与录音循环
  Core/Settings.cs         配置读写与密钥校验
  Core/OpenAiAsr.cs        OpenAI 兼容协议的整段上传实现
  Core/AppProfile.cs       前台应用场合识别
  Core/TextPipeline.cs     空白/中英边界规范化与句尾补句号
  Core/ImeBridge.cs        输入法桥接（皮肤、短语、词库规模、部署）
  Setup/Setup.cs           安装器
  UI/workbench.html        工作台界面
build.ps1                  一键构建（在仓库根，不在 build/ 下）
build/                     构建产物目录（payload/、out/）
assets/                    图标、出厂皮肤、随包 Rime 方案与词库
weasel-patch/              上游二进制补丁脚本与 pristine 原件
```

---

## 隐私

- 不收集任何使用数据，无遥测、无崩溃上报
- 语音音频只在内存里流转，不落盘（OpenAI 路径例外：内存中的 WAV 会直接上传到你指定的服务商）
- 识别历史默认只存本机，可在工作台里清空
- `config.ini` 里的密钥用当前 Windows 账户的 DPAPI 加密后存放（`enc:v1:` 前缀），换账户或换电脑要重填；请勿提交到任何仓库，`.gitignore` 已排除

---

## 派生声明

本项目是在 [小狼毫 Weasel](https://github.com/rime/weasel)（GNU GPLv3）基础上改造而来的**衍生作品**：

| 项 | 内容 |
| --- | --- |
| 上游基线 | Weasel 0.18.x（tag `0.18.0`） |
| 上游基线源码 | <https://github.com/rime/weasel/tree/0.18.0> |
| 改造方向 | 把 C++ 实现的界面与交互层，改写为独立的 C# 语音输入层 + WebView2 工作台；输入法内核仍由 Rime 提供 |
| 新增部分 | 语音输入（双引擎）、文本管线、场合感知、Rime 配置桥接、单文件安装器 |
| 分发边界 | 随包分发**改造过的上游 Weasel 二进制组件**（含 `rime.dll` 引擎、`WinSparkle.dll`、托盘服务进程与词库）；改造方法与对应源码全部公开在 `weasel-patch\` |

按 GPLv3 要求，本项目的完整对应源码随二进制一同提供（同一 Release 中的 `langyu-src-v1.5.16.zip` 与公开仓库 <https://github.com/EffiSmith/langyu-ime>（镜像 <https://atomgit.com/gcw_8Mf8PeHV/langyu-ime>）），步骤见 [docs/构建说明.md](docs/构建说明.md)。完整声明见 [NOTICE.md](NOTICE.md)，许可全文见 [LICENSE](LICENSE)。源码包另附 `weasel-menu-patch/`：针对上游 tag `0.18.0` 的 C++ 源码级右键菜单补丁（删 5 项、封死 `rime.im/docs/`、保留项狼语品牌化），供从源码编译上游时使用。

可复现性说明（别把它理解成“安装包能逐字节复现”）：

- **逐字节一致**：输入法本体的全部文件 —— `weaselx64.dll`（1 110 528 B）、`weasel.dll`（969 216 B）、`WeaselServer.exe`（2 266 112 B）、`rime.dll`、`WinSparkle.dll`、`data\` 整个目录。它们由 `weasel-patch\pristine\` 里的上游原样件跑 `patch-strings.ps1` + `patch-icons.ps1` + `patch-menu.ps1` 现场生成，SHA256 可对。
- **体积一致、字节不同**：`狼语输入法.exe`与部署器桩（39 424 B）。两次编译差 48 个字节（主程序）、18 个字节（桩），位置在 COFF 时间戳、程序集 MVID 及由 MVID 派生的 GUID，代码段完全相同——这是 `csc` 的必然行为，不代表内容有差异。
- **会浮动**：`狼语输入法安装程序.exe` 发布版 22220800 B，重建通常浮动几百字节（ZIP 压缩流时间戳所致），来自 `payload.zip` 压缩流。
- **前提**：`weasel-patch\pristine\` 必须完整（源码包里带齐了，删了就得从 Weasel 0.18.0 官方安装包补回，见 `weasel-patch\README.md` 的清单）。

---

## 如果它帮到你

- **点个 Star**：仓库右上角的 ⭐ 是这类小众工具唯一能被更多人看到的途径
- **报个问题**：装完打不出字、候选不出现、语音上屏失败，这类反馈最有用，请走 [Issue](https://github.com/EffiSmith/langyu-ime/issues/new/choose)
- **拿去分享**：`docs/promo/` 下有 4 张竖版介绍图和 1 张横版首图，可直接用于帖子或视频封面

---

## 许可

GNU General Public License v3.0，详见 [LICENSE](LICENSE)。
