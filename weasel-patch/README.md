# weasel-patch —— 改造版 Weasel 组件是怎么来的

这个目录回答一个问题：**安装包 `ime\` 目录里那些二进制，被改了什么，怎么改的，能不能被第三方复现。**

狼语输入法的输入法本体不是自己从零写的 TSF 组件，而是拿 **上游小狼毫 / Weasel 0.18.0** 的官方二进制做品牌化改造后随包分发。按 GNU GPL v3 的要求，这里把改造方法、原始文件和构建脚本一并公开。

## 一、上游

| 项 | 内容 |
| --- | --- |
| 项目 | 小狼毫 / Weasel（Rime 的 Windows 前端） |
| 仓库 | <https://github.com/rime/weasel> |
| 基线 | tag `0.18.0` |
| 源码 | <https://github.com/rime/weasel/tree/0.18.0> |
| 许可 | GNU GPL v3（见 `pristine/LICENSE.txt`） |

## 二、改了什么

改造方式是对**官方发布二进制**做资源与字符串替换，不重新编译。所以每个文件都能和 `pristine\` 里的原件逐字节比对（`fc /b a.dll b.dll`）。

> 另附：源码包根目录的 `weasel-menu-patch/` 存放同一套右键菜单清理目标的 **C++ 源码级实现**（基于上游 `0.18.0` 源码：删 5 项、封死 TSF 本地 `rime.im/docs/` 与 `rime.im/discuss/` 跳转、保留项改为狼语品牌文案，含 `.patch`、修改后 5 个源文件、diff 与测试报告）。当前安装包默认走上述二进制补丁路径以保证一键复现；从源码编译 Weasel 时使用 `weasel-menu-patch/` 即可得到同样的菜单效果。

| 文件 | 上游大小 | 发布大小 | 改动 |
| --- | --- | --- | --- |
| `weaselx64.dll` | 1 076 736 | 1 110 528 | 品牌串替换（小狼毫→狼语）、内嵌图标组替换、右键菜单重写为狼语 6 项（TSF 7 项）并清除 `rime.im` 链接 |
| `weasel.dll`（32 位） | 935 424 | 969 216 | 同上 |
| `WeaselServer.exe` | 2 232 320 | 2 266 112 | 品牌串替换、托盘/程序图标组替换、右键菜单重写为狼语 6 项并清除 appcast / `rime.im` 链接 |
| `WeaselDeployer.console.exe` | 1 200 128 | 1 200 128 | **未改**，上游原版，只当成命令行部署器用 `/deploy` |
| `WeaselDeployer.exe` | — | 39 424 | **不是上游文件**，是狼语自己的桩程序，源码见 `src/LangYu/Tools/WeaselDeployerStub.cs` |

三个二进制改完均比原版净增 33 280 B：新增 9 尺寸档位的狼语图标组，同时精简了右键菜单资源（菜单变小抵消了一部分增量），并把二进制内嵌的 `https://rime.im/`、`https://rime.im/docs/`、`https://rime.im/discuss/` 与两个 appcast URL 原地替换为 `about:blank`（补零至原串长度）。代码段（`.text`）一个字节没动；窗口类名 `WeaselTray` 属于内部标识保留，不再出现在任何菜单文字里。

原样随包、未做任何改动的上游文件（`pristine\` 里都有原件可比）：

| 文件 | 大小 | 作用 |
| --- | --- | --- |
| `rime.dll` | 4 098 560 | **Rime 输入法引擎本体**，缺了装上去只能打字母 |
| `WinSparkle.dll` | 2 865 664 | 上游的更新检查组件 |
| `WeaselLanguageProfile.ps1` | 5 583 | 往系统语言列表注册输入法 |
| `dpi.txt` | 100 | 上游 DPI 配置 |
| `README.txt` | 4 642 | 上游说明 |
| `start_service.bat` / `stop_service.bat` | 37 / 33 | 起停服务进程 |
| `data\`（pristine 原件 54 个、14.3 MB；最终组装后 60 个、41.6 MB） | — | 上游 Rime 输入方案与词典（luna_pinyin、cangjie5、stroke、terra_pinyin、zhuyin、essay 等），叠加本项目自带的 `langyu_pinyin.schema.yaml`、`langyu.dict.yaml`、收敛后的 `default.yaml` 以及 `cn_dicts` 雾凇通用词库（4 个文件、约 27 MB） |

不再随包的文件：`WeaselSetup.exe`（上游设置程序，本产品用工作台替代）、`uninstall.exe`（上游 NSIS 卸载器，本产品有自己的卸载程序）。

## 三、脚本

| 脚本 | 作用 |
| --- | --- |
| `patch-strings.ps1` | 按 UTF-16LE 字节模式替换中文品牌串；替换串不长于原串，余位补 `0x0000`，不改文件结构 |
| `patch-icons.ps1` | 用 `BeginUpdateResource / UpdateResource` 把 `assets\langyu.ico` 的 9 个尺寸写进 `RT_ICON` + `RT_GROUP_ICON` |
| `patch-menu.ps1` | 重写右键菜单资源为狼语 6/7 项（删除上游命令 ID `40010` `40012` `40009` `40004` `40003`），并将二进制内 `rime.im` / `rime.github.io` 链接原地等长替换为 `about:blank` |
| `build-ime.ps1` | 组装整个 `ime\` 目录：取原始件 → 依次跑上面三个补丁脚本 → 放桩程序 → 铺词库与方案 → 放注册表模板 → 自检 |

`build-ime.ps1` 里任何上游原样件缺失都会**直接报错中止**，不会静默跳过后打出一个装上去不能用的包。

## 四、怎么复现

不需要另装官方小狼毫：源码包里的 `pristine\` 已经带齐了上游 0.18.0 的全部原样件（二进制 + `rime.dll` + 脚本 + 整套 `data` 词库）。

```powershell
cd langyu-ime
pwsh -File weasel-patch\build-ime.ps1 `
     -BaselineDir ".\weasel-patch\pristine" `
     -OutDir ".\build\payload\ime" `
     -StubExe ".\build\out\WeaselDeployer.exe"
```

或者更省事，直接跑仓库根的 `build.ps1`，它默认就用 `weasel-patch\pristine\` 当基线并从原件重打补丁。

检查点：

- `ime\` 下必须有 12 个文件，其中最关键的三个是 `rime.dll`、`weaselx64.dll`、`weasel.dll`
- `ime\weaselx64.dll` 里能搜到 `狼语` 的 UTF-16LE 字节，搜不到 `小狼毫`，UTF-16 与 ASCII 都搜不到 `rime.im`
- `ime\WeaselServer.exe` 的图标在资源管理器里是狼耳朵
- `ime\data\` 有 60 个文件，`data\langyu_pinyin.schema.yaml` 在位，`data\default.yaml` 的 `schema_list` 只有 `langyu_pinyin`

**关于体积**：上面表格里的「发布大小」就是用当前 `pristine\` + 当前 `assets\langyu.ico` 跑一遍脚本得到的字节数，可以逐字节复现（v1.5.5 起本机构建也走这条路径，不再沿用旧包里的二进制）。早期版本（v1.5.3 及以前）的 `ime\` 是在已经改造过的文件上二次打补丁得到的，图标组叠了多轮，体积偏大 1 MB 左右，功能一样但属于脏产物，已在 v1.5.5 清理。

## 五、为什么不做源码级重建

上游是 C++ + MinGW 工程，本项目的构建环境是 .NET Framework 自带的 `csc.exe`，没有 MSYS2 / Boost / GLib 工具链。要在源码级重建上游，需要先复现全部上游构建环境——这一点本项目没有做，也不声称做了：**分发的确实是「上游二进制 + 补丁」，而不是「上游源码重新编译」的产物。** 所以对应源码由三部分构成，三者合起来足以得到与发布版一致的文件：

1. 上游 0.18.0 源码（上面的链接）
2. 本目录的三个补丁脚本（`patch-strings.ps1`、`patch-icons.ps1`、`patch-menu.ps1`——唯一改动了文件内容的东西）
3. `pristine\` 里的原始二进制、原样件与词库（补丁的输入，也是比对基准）

如果你只接受「源码就地编译出来的二进制」，那这条路走不通，请不要使用本项目分发的输入法本体，改用官方小狼毫，然后把狼语当作语音输入辅助工具使用。
