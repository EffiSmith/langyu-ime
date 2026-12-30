# LangYu IME (狼语输入法)

A Chinese input method for Windows with **built-in dual-engine voice dictation** (iFlytek Spark ASR / any OpenAI-compatible transcription API). It is a derivative work built on the Weasel (小狼毫) distribution lineage, with its own C# front end, WebView2 workbench and modular recognition pipeline.

![LangYu IME](docs/promo/png/hero-16x9.png)

![Workbench tour: voice input, dictionary, keyboard, settings](docs/promo/png/langyu-workbench.gif)

- Author: EffiSmith
- License: [GPLv3](LICENSE)
- Derivative-work notice: [NOTICE.md](NOTICE.md) (Chinese)
- 中文说明: [README.md](README.md)

**Download**: [Releases on GitHub](https://github.com/EffiSmith/langyu-ime/releases) · mirror on [AtomGit](https://atomgit.com/gcw_8Mf8PeHV/langyu-ime/releases). Windows 10/11 x64 only — there is no Android build.

---

## What it is

LangYu targets the everyday friction of Chinese typing in office work and long-form writing:

- Candidate ranking that remembers position and promotes the characters you actually use
- Speak and it goes straight into the focused text box — no window switching
- Settings, dictionaries and skins all live in one local workbench
- No account, no cloud sync, no telemetry

It is not a rebadged upstream installer: voice recognition, text pipeline and context awareness are implemented independently and can be read or replaced separately. Candidate learning reuses Rime's upstream `user_dict` mechanism.

---

## Features

| Module | Capability |
|---|---|
| Voice input | Two engines, switchable in the UI: iFlytek Spark ASR (streaming WebSocket) and OpenAI-compatible `POST /audio/transcriptions` (whole-utterance upload) |
| Text pipeline | Whitespace and CJK/Latin boundary normalisation, optional sentence-final punctuation — never rewrites your wording |
| Context awareness | Detects the foreground application (office / chat / code / terminal / document / mail) and adjusts output style |
| Candidate learning | Upstream Rime `user_dict`; words you picked move up, no extra footprint |
| Workbench | Six pages — Voice / History / Dictionary / Skin / IME / Settings — rendered with WebView2 |
| Input schema | Ships `langyu_pinyin` with an 890k-entry general dictionary (identical on every machine). If you already configured other schemas, LangYu Pinyin is inserted first and yours are kept |
| Skins | Minimal-white, steel-teal and more |
| Privacy | Config and history stay in `%APPDATA%\狼语输入法\`; nothing is uploaded |

---

## Quick start

### Install

1. Download `langyu-setup-v1.5.15.exe` from Releases
2. Run it (installs to `C:\Program Files\狼语输入法`, one UAC prompt)
3. Press `Win+Space` and pick 狼语输入法, then type pinyin; hold-to-talk uses **Alt**
4. A desktop shortcut opens the workbench

> The IME core must write `System32\weasel.dll` and `HKLM`, so admin rights are required. Existing files are backed up and restored on uninstall.

### Dictation

1. Open the workbench → Settings → Voice engine, choose iFlytek or OpenAI-compatible
2. Paste your own key, click Save; a green “configured” appears
3. Default hotkey is **Alt** (left or right): press once to start, press again to stop and insert
4. Any other key can be bound in Settings

> Keys are stored only in `%APPDATA%\狼语输入法\config.ini` (DPAPI-encrypted per Windows account), never bundled and never uploaded. Audio goes only to the provider you configured.

### Upstream links and menus are removed

The bundled Weasel service (`WeaselServer.exe`) ships with an auto-update component; the installer disables it (`HKCU\Software\Rime\Weasel\Updates` → `CheckForUpdates` = `0`) and hides the upstream tray icon. In all three IME binaries the context-menu resources are rewritten:

- Removed: Dictionary management, User data sync, Help, Discussion forum, Check for updates (command IDs `40010` `40012` `40009` `40004` `40003`)
- Kept: six LangYu-branded items in the tray (Settings / User data folder / Install folder / Logs / Redeploy / Exit) and seven in the language bar (adds Restart input service), in Simplified Chinese, Traditional Chinese and English
- All embedded `rime.im`, `rime.im/docs/`, `rime.im/discuss/`, `rime.github.io` and WinSparkle appcast URLs are zeroed out — verified residual count 0

LangYu's own “Check for updates” simply opens the GitHub Releases page; nothing is sent in the background.

---

## Voice engine setup

### Option 1 — iFlytek Spark ASR

- Enable “语音听写（流式版）” on the iFlytek open platform; take APPID / APIKey / APISecret
- Fill all three in the workbench and save
- Uses the `spark_asr_v2` domain, 16 kHz / 16-bit / mono, streamed while recording

### Option 2 — OpenAI-compatible API

Anything implementing `POST {base}/audio/transcriptions` works:

| Provider | Base URL example | Model example |
|---|---|---|
| OpenAI | `https://api.openai.com/v1` | `gpt-4o-transcribe` |
| SiliconFlow | `https://api.siliconflow.cn/v1` | see their console |
| Alibaba DashScope (compatible mode) | `https://dashscope.aliyuncs.com/compatible-mode/v1` | `paraformer-v2` |

Enter base URL, model and API key in the workbench. This path uploads the whole utterance after you stop talking — best for long sentences.

---

## Build from source

Requires .NET Framework 4.0 (ships with Windows) and the WebView2 Runtime.

Compilation references two managed WebView2 DLLs (`Microsoft.Web.WebView2.Core.dll`, `Microsoft.Web.WebView2.WinForms.dll`) and needs the native `WebView2Loader.dll` at runtime. They are not in the repo (large, separately licensed). `lib/WebView2/` must contain four files: the two managed DLLs, `WebView2Loader.dll`, and `runtimes/win-x64/native/WebView2Loader.dll` — take them from the `Microsoft.Web.WebView2` NuGet package (`lib/net45/`) or an installed WebView2 app.

```powershell
pwsh -File build.ps1
```

Output in `build\out\`:

- `狼语输入法.exe` — main app
- `狼语输入法安装程序.exe` — single-file installer (self-contained payload)
- `langyu.ico` — icon

Only `csc.exe` is used — no MSBuild, no NuGet, which keeps the build auditable.

---

## Repository layout

```
src/LangYu/
  Engine/InputEngine.cs    main app, AsrClient, workbench host, hotkey and recording loop
  Core/Settings.cs         config and key validation
  Core/OpenAiAsr.cs        OpenAI-compatible whole-utterance upload
  Core/AppProfile.cs       foreground-app context detection
  Core/TextPipeline.cs     whitespace / CJK-Latin normalisation, final punctuation
  Core/ImeBridge.cs        IME bridge (skins, phrases, dictionary size, deploy)
  Setup/Setup.cs           installer
  UI/workbench.html        workbench UI
build.ps1                  one-shot build (repo root, not under build/)
assets/                    icon, factory skins, bundled Rime schema and dictionary
weasel-patch/              binary patch scripts plus pristine upstream inputs
weasel-menu-patch/         C++ source-level context-menu patch for upstream 0.18.0
docs/                      build and install notes (Chinese)
```

---

## Privacy

- No usage data collected, no telemetry, no crash reporting
- Audio stays in memory and is not written to disk (OpenAI path excepted: the in-memory WAV is uploaded to the provider you chose)
- Recognition history is local and can be cleared in the workbench
- Keys in `config.ini` are DPAPI-encrypted for the current Windows account (prefix `enc:v1:`); changing account or machine means re-entering them. `.gitignore` already excludes the file

---

## Derivative work notice

This project is a **derivative work** of [Weasel (小狼毫)](https://github.com/rime/weasel) under GNU GPLv3:

| Item | Detail |
| --- | --- |
| Upstream baseline | Weasel 0.18.x (tag `0.18.0`) |
| Upstream source | <https://github.com/rime/weasel/tree/0.18.0> |
| Direction of change | The C++ UI/interaction layer is replaced by an independent C# voice layer plus a WebView2 workbench; the IME core is still Rime |
| Added by this project | Voice input (two engines), text pipeline, context awareness, Rime config bridge, single-file installer |
| Distribution boundary | Bundles **patched upstream Weasel binaries** (`rime.dll`, `WinSparkle.dll`, tray service, dictionaries); the patch method and corresponding source are published in `weasel-patch\` |

Under GPLv3 the complete corresponding source is provided alongside the binaries: `langyu-src-v1.5.15.zip` in the same Release, plus the public repositories <https://github.com/EffiSmith/langyu-ime> (mirror <https://atomgit.com/gcw_8Mf8PeHV/langyu-ime>). See [docs/构建说明.md](docs/构建说明.md) for steps, [NOTICE.md](NOTICE.md) for the full statement and [LICENSE](LICENSE) for the licence text. The source archive also ships `weasel-menu-patch/` — a C++ source-level patch against upstream tag `0.18.0` (removes the five upstream entries, kills `rime.im/docs/`, rebrands the rest), for anyone compiling upstream from source.

Reproducibility (do not read this as “the installer is byte-identical”):

- **Byte-identical**: every IME-core file — `weaselx64.dll` (1,110,528 B), `weasel.dll` (969,216 B), `WeaselServer.exe` (2,266,112 B), `rime.dll`, `WinSparkle.dll`, the whole `data\` tree. Generated from `weasel-patch\pristine\` by `patch-strings.ps1` + `patch-icons.ps1` + `patch-menu.ps1`; SHA-256 matches.
- **Same size, different bytes**: `狼语输入法.exe` and the deployer stub (39,424 B) — 48 and 18 bytes of COFF timestamp / assembly MVID drift; code sections are identical.
- **Drifts**: the installer (22,220,800 B) moves by a few hundred bytes because of ZIP stream timestamps.
- **Prerequisite**: `weasel-patch\pristine\` must be intact (the source archive includes it; see `weasel-patch\README.md`).

---

## If it helps you

- **Star the repo** — the ⭐ in the top-right corner is how a niche tool like this reaches anyone at all
- **Report a problem** — “installed but no candidates show up”, “voice text doesn't insert”, that kind of report is the most useful; open an [issue](https://github.com/EffiSmith/langyu-ime/issues/new/choose)
- **Share it** — `docs/promo/` holds four portrait posters and one landscape hero image, free to reuse in posts or video covers

---

## License

GNU General Public License v3.0 — see [LICENSE](LICENSE).
