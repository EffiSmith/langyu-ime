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

| 文件 | 上游大小 | 发布大小 | 改动 |
| --- | --- | --- | --- |
| `weaselx64.dll` | 1 076 736 | 2 126 336 | 品牌串替换（小狼毫→狼语）、内嵌图标组替换 |
| `weasel.dll`（32 位） | 935 424 | 1 985 024 | 同上 |
| `WeaselServer.exe` | 2 232 320 | 3 836 928 | 品牌串替换、托盘/程序图标组替换 |
| `WeaselDeployer.console.exe` | 1 200 128 | 1 200 128 | **未改**，上游原版，只当成命令行部署器用 `/deploy` |
| `WeaselDeployer.exe` | — | 39 424 | **不是上游文件**，是狼语自己的桩程序，源码见 `src/LangYu/Tools/WeaselDeployerStub.cs` |
| `rime.dll` / `WinSparkle.dll` / `dpi.txt` / `README.txt` / `start_service.bat` | — | 原样 | 未改 |

不再随包的文件：`WeaselSetup.exe`（上游设置程序，本产品用工作台替代）、`uninstall.exe`（上游 NSIS 卸载器，本产品有自己的卸载程序）。

## 三、脚本

| 脚本 | 作用 |
| --- | --- |
| `patch-strings.ps1` | 按 UTF-16LE 字节模式替换中文品牌串；替换串不长于原串，余位补 `0x0000`，不改文件结构 |
| `patch-icons.ps1` | 用 `BeginUpdateResource / UpdateResource` 把 `assets\langyu.ico` 的全部尺寸写进 `RT_ICON` + `RT_GROUP_ICON` |
| `build-ime.ps1` | 组装整个 `ime\` 目录：取原始件 → 跑上面两个脚本 → 放桩程序 → 铺词库与方案 → 放注册表模板 |

## 四、怎么复现

前提：一台装过官方 Weasel 0.18.0 的 Windows（目录一般是 `C:\Program Files\Rime\weasel-0.18.0`），或者直接解压官方 0.18.0 安装包到任意目录。

```powershell
cd langyu-ime
pwsh -File weasel-patch\build-ime.ps1 `
     -BaselineDir "C:\Program Files\Rime\weasel-0.18.0" `
     -OutDir ".\build\payload\ime"
```

检查点：

- `ime\weaselx64.dll` 里能搜到 `狼语输入法` 的 UTF-16LE 字节，搜不到 `小狼毫`
- `ime\WeaselServer.exe` 的图标在资源管理器里是狼耳
- `ime\data\langyu_pinyin.schema.yaml` 在位，`data\default.yaml` 的 `schema_list` 只有 `langyu_pinyin`

**关于体积**：上面表格里的「发布大小」是实际发布文件的字节数，不等于用当前 `assets\langyu.ico` 重放得到的大小。改造过程中换过几版图标套图（尺寸档位不同），后打的图标组比现在这张 ico 大，所以重新执行脚本得到的文件在体积上会和发布版不同，功能与外观一致。要逐字节复现发布版，用 `-NoRepatch` 直接沿用构建机里已经改造好的那份：

```powershell
pwsh -File weasel-patch\build-ime.ps1 -BaselineDir "C:\Program Files\Rime\weasel-0.18.0" -OutDir ".\build\payload\ime" -NoRepatch
```

## 五、为什么不做源码级重建

上游是 C++ + MinGW 工程，本项目的构建环境是 .NET Framework 自带的 `csc.exe`，没有 MSYS2 / Boost / GLib 工具链。要在源码级重建上游，需要先复现全部上游构建环境——这一点本项目没有做，也不声称做了：**分发的确实是「上游二进制 + 补丁」，而不是「上游源码重新编译」的产物。** 所以对应源码由三部分构成，三者合起来足以得到与发布版一致的文件：

1. 上游 0.18.0 源码（上面的链接）
2. 本目录的两个补丁脚本（唯一改动了文件内容的东西）
3. `pristine\` 里的原始二进制（用于比对与作为补丁输入）

如果你只接受「源码就地编译出来的二进制」，那这条路走不通，请不要使用本项目分发的输入法本体，改用官方小狼毫，然后把狼语当作语音输入辅助工具使用。
