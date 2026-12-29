# 狼语 Weasel 0.18.0 右键菜单源码改造包

## 快速使用（三选一）
1. 源码打补丁（推荐）：在干净的 weasel-0.18.0 根目录运行
   `git apply weasel-0.18.0-langyu-menu.patch`
   （已在原始 0.18.0 目录实测 `git apply --check` 通过）
2. 直接覆盖 5 个源文件：把 `modified-files/` 下的 5 个文件按目录覆盖到源码树
   （`.rc` 保持原 UTF-16LE BOM 编码，切勿用 GBK 转存）。
3. 只审阅改动：打开 `Weasel源码级右键菜单改造报告.md` 或 `改动前后对比.diff`。

## 编译与替换部署
- 详见 `Weasel源码级右键菜单改造报告.md` 第 4、5 节。
- 编译产出 WeaselServer.exe / weaselx64.dll / weasel.dll 后，用管理员 PowerShell 运行：
  `powershell -ExecutionPolicy Bypass -File .\install-weasel-binaries.ps1 -SourceDir <你的编译输出目录>`
  脚本会自动备份、停旧 WeaselServer.exe、改名腾位绕过 DLL 占用、重启服务并执行 `WeaselDeployer.exe /deploy`。