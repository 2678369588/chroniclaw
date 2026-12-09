# Chroniclaw · WorldBox 世界编年史 Mod

> **这是游戏《WorldBox》的 Mod，不是独立游戏。** 需先拥有游戏本体并安装 NeoModLoader。
> **A mod for [WorldBox](https://store.steampowered.com/app/1206560/WorldBox/), not a standalone game.** Requires WorldBox and NeoModLoader.

它把世界变迁写成一部可翻阅的三语编年史，游戏内按 **F9** 打开。
It turns a world's history into a browsable trilingual chronicle. Press **F9** in game.

![WorldBox Mod](https://img.shields.io/badge/WorldBox-Mod-orange)
![Game Version](https://img.shields.io/badge/game-0.51.2-orange)
![Unity](https://img.shields.io/badge/Unity-2022.3.60f1-blue)
![Loader](https://img.shields.io/badge/loader-NeoModLoader-blue)
![License](https://img.shields.io/badge/license-MIT-green)

---

## 简介 / About

史钳挂在 [NeoModLoader](https://github.com/WorldBoxOpenMods/ModLoader) 上，记录游戏里的王国兴亡、王位更替、战争外交、城市建毁、法则、神力、灾变与神之编辑，按年月写成分卷编年史。书页可翻阅、检索，点条目能把镜头跳到事件发生地。

Chroniclaw hooks into [NeoModLoader](https://github.com/WorldBoxOpenMods/ModLoader) and records kingdoms rising and falling, successions, wars, cities, world laws, god powers, disasters and divine edits — written volume by volume. Entries are searchable, and clicking one moves the camera to where it happened.

### 设计哲学 / Design principles

- **不丢 / Never lose**：补录装 Mod 之前的历史，缺卷留说明，崩溃后从 WAL 恢复。
  *Backfill events from before the mod was installed, annotate gaps, recover from WAL after a crash.*
- **不回改 / Never rewrite**：`events.jsonl` 一旦落盘永不改写，切换语言只影响显示与导出。
  *`events.jsonl` is append-only; changing the display language never touches stored data.*
- **显示层翻译 / Display-time translation**：中文是唯一原始语言，外语在书页、神鉴、设置与导出时即时翻译。
  *Chinese is the canonical language; other languages are rendered on the fly.*

---

## 名字 / The name

**Chroniclaw 不是 "chronic law"，是 chronicle（编年史）+ claw（蟹钳）**，两词共用中间的 `cl`：
`chroni·cl·e` + `cl·aw`。执笔的蟹用钳夹着笔，「编年史」与「蟹钳」本就是同一个动作。

**Not "chronic law"** — it is **chronicle + claw**, overlapping on `cl`. A crab writing history holds the brush in its claw.

<details>
<summary>三语构词 / the wordplay in three languages</summary>

| 语言 | 名字 | 拆解 |
|---|---|---|
| 中文 | **史钳** | 史（史官、历史）+ 钳（蟹钳，夹笔而书）；又与「史前」同音 |
| English | **Chroniclaw** | chronicle + claw，共用 `cl` |
| Русский | **Хроноклеш** | хроно-（时间）+ клешня（蟹螯、钳子） |

之所以读起来像 "chronic law"，是因为 `claw` 里正好嵌着 `law`。正式名称始终带着副题
`Chroniclaw · World Chronicle`——"World Chronicle" 本身就把「律法」的读法排除掉了。

`claw` happens to contain `law`, which is why the name reads like "chronic law". The subtitle
`Chroniclaw · World Chronicle` rules out the legal reading on its own.

</details>

---

## 功能 / Features

| 功能 | Feature |
|---|---|
| 分卷编年史（按纪元/百年，长纪元拆卷） | Volumes by era/century, with splitting |
| 首次补录 + 缺卷说明 | First-time backfill + gap annotations |
| 结构化事件（实体 ID / 坐标 / 模板） | Structured events (entity id / coords / template) |
| 搜索 + 点条目跳地图 | Search and jump-to-location |
| 神鉴（王国/城市/群体/人物志） | Gazetteer with biographies |
| 五组设置，全局 + 本世界两级 | 41 settings in 5 groups, two scopes |
| 归档 / 抹除（三步）/ 导出 md·txt·jsonl | Archive / three-step erase / export |
| WAL + 异步刷写 + 崩溃恢复 | WAL, async flushing, crash recovery |
| 百年快照 + 千年索引 | Century snapshots + millennium index |
| **三语（中 / EN / RU），一键切换** | **Three languages (Chinese / English / Russian), one-click toggle** |

---

## 语言 / Languages

WorldBox 作者 Maxim Karpenko 出生于俄罗斯，游戏原生支持俄语且俄语玩家众多，因此本 Mod 提供 **中文 / English / Русский**。

游戏左侧「史钳」入口下方常驻一个 **Language: ZH / EN / RU** 按钮（书页页眉也有一个），点击按顺序循环切换，状态存于 `Chroniclaws/lang.txt`。按钮直接写出 "Language:"，任何语言的玩家都能认出这是语言切换。

**首次运行会跟随你的游戏语言**：读取游戏自身的本地化文本，判断是中文、俄文还是其他拉丁字母语言（一律按英文），直接把书页开成对应语言。之后以你的手动选择为准，不再自动改动。

- 每种语言覆盖全部界面文案、事件正文、月份、设置项、状态栏与导出文件。
- **`events.jsonl` 与卷册始终保持中文原文**，切换语言绝不改写历史。
- 外文模式下窗口与面板自动加宽，避免长文本溢出。

WorldBox's creator Maxim Karpenko is Russian-born and the game natively supports Russian, so this mod ships with **Chinese / English / Russian**. A persistent **Language: ZH / EN / RU** button sits below the launcher and in the book header. On first run the book opens in your game's own language; afterwards your manual choice always wins. Stored history is never rewritten, and panels auto-widen in foreign-language modes.

---

## 安装 / Installation

1. 安装 [NeoModLoader](https://github.com/WorldBoxOpenMods/ModLoader/releases/latest)。
2. 把 `Chroniclaw/` 目录复制到 `WorldBox/worldbox_Data/StreamingAssets/mods/`（或按 NML 要求的位置）。
3. 启动游戏，进入世界后按 **F9** 打开编年史。

详见 [INSTALL.md](Chroniclaw/INSTALL.md)。

---

## 构建 / Build

```bash
cd Chroniclaw
dotnet build Chroniclaw.csproj -c Release
cp bin/Release/Chroniclaw.dll <WorldBox>/Mods/Chroniclaw/
```

需要 .NET SDK，目标框架 **.NET Framework 4.8**，C# 7.3。
编译后必须**完全退出游戏再启动**，NML 只在启动时加载 DLL。

---

## 项目结构 / Structure

```
Chroniclaw/        Mod C# source (GameBridge = reflection layer, I18n = translation, UI = GUI wrapper)
mod-tools/         Python tooling (audit, self-check, automation, string extraction)
docs/              Design document and handover notes
```

---

## AI 使用声明 / AI Disclosure

本项目的**代码、文档与三语词表在 AI 辅助下完成**，界面图像（执笔蟹 `crab*.png`、`icon.png`）为 **AI 生成**。

| 内容 | AI 参与方式 |
|---|---|
| 代码（`Chroniclaw/*.cs`） | AI 编码助手按作者的设计意图与逐条反馈编写；架构取舍、功能设计与验收标准由作者决定 |
| 文档（README、INSTALL、设计文档） | AI 起草，作者审校 |
| 多语言词表（中文 → 英文 / 俄文） | AI 生成，作者审阅 |
| 界面图像（执笔蟹、图标） | AI 图像生成 |

未复制其他 mod 的代码或素材；仓库不含游戏本体二进制（`Assembly-CSharp.dll` 等），仅在编译期引用本机游戏程序集，与游戏的交互全部通过反射读取公开接口实现。

> The **code, documentation and trilingual string tables were produced with AI assistance**, and the interface artwork is **AI-generated**. Architecture, feature decisions and acceptance criteria were set by the author, who reviewed every result. No code or assets were copied from other mods; the repository contains no game binaries — game assemblies are referenced only at build time.

---

## 环境 / Environment

WorldBox 0.51.2 / Unity 2022.3.60f1 / NeoModLoader
