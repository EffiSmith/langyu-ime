# winget 收录说明（EffiSmith.LangYu）

`winget install EffiSmith.LangYu` 这条入口带来的长期曝光，比任何一次发帖都稳。清单已经写好，剩下是提 PR。

## 文件

| 文件 | 作用 |
| --- | --- |
| `EffiSmith.LangYu.yaml` | 版本清单 |
| `EffiSmith.LangYu.installer.yaml` | 安装器清单（x64、`/S` 静默、machine 作用域） |
| `EffiSmith.LangYu.locale.zh-CN.yaml` | 中文默认语言清单 |
| `EffiSmith.LangYu.locale.en-US.yaml` | 英文语言清单 |

## 前置条件（都已在安装器里具备）

- **静默安装**：`langyu-setup.exe /S` 已验证可用（`Setup.cs` 第 47 行读 `/S`）
- **静默卸载**：`/uninstall /S`
- **稳定下载地址**：GitHub Release 资产直链
- **SHA256**：`39025C53C23386F04E69BF9B8629CA1400C418ACB23E1385121A31C9FC86E553`

## 提交流程

1. Fork `microsoft/winget-pkgs`
2. 把四个文件放到 `manifests/e/EffiSmith/LangYu/1.5.15/`
3. 本地校验（装了 winget 的 Win11 直接可用）：
   ```powershell
   winget validate --manifest manifests\e\EffiSmith\LangYu\1.5.15
   ```
4. 提交 PR，标题固定格式：
   ```
   New package: EffiSmith.LangYu version 1.5.15
   ```
5. PR 正文按模板勾选：已测试 `winget install`、已确认静默安装、已确认卸载。

## 已知可能被驳回的点

| 风险 | 说明 | 处理 |
| --- | --- | --- |
| 安装器未签名 | winget 允许未签名，但评审会问 | PR 里说明「无代码签名证书，SmartScreen 提示属预期」 |
| `Scope: machine` | 安装器自己会提权到 HKLM / System32 | 保持 machine，不要改成 user |
| 首次部署耗时 | 装完词库编译要 30 秒到 2 分钟 | 在 PR 说明里写清，避免评审误判为安装失败 |
| 版本号重复 | 每次发版都要新目录 `1.5.x` | 用 `wingetcreate update EffiSmith.LangYu --version x.y.z --urls <新链接>` 自动生成 |

## 发版后怎么更新

```powershell
wingetcreate update EffiSmith.LangYu --version 1.5.15 --urls "https://github.com/EffiSmith/langyu-ime/releases/download/v1.5.15/langyu-setup-v1.5.15.exe" --submit
```
