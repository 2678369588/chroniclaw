# Chroniclaw 史钳 · 安装与测试（v0.1 探针版）

> 这一版的唯一任务：**验证接口、验证落盘、验证窗口**。
> 不做三级卷册、不做神鉴、不做世界线——那些等这版跑通再上。

---

## 第 1 步 · 装 NeoModLoader（必须）

游戏原生只支持 asset mod（`StreamingAssets/mods` 里放贴图和 JSON），
**代码 mod 必须靠 NML**，而且必须开实验模式。

1. 下载 `NeoModLoader.dll`（当前稳定版 **1.2.1.1**，2026-10 发布）：
   https://github.com/WorldBoxOpenMods/ModLoader/releases/latest
2. 放进：
   ```
   E:\steam\steamapps\common\worldbox\worldbox_Data\StreamingAssets\mods\
   ```
3. 启动游戏 → 设置 → 打开 **实验模式 / experimental mode**。
4. 确认加载：游戏主界面能看到模组入口，或日志里有 `[NML]` 字样。

> NML 自己的代码里写死：`Paths.ModsPath = 游戏根目录\Mods`，
> 所以**第三方 mod 放 `GAMEPATH\Mods\<模组名>\`**，不是 StreamingAssets 里。
> `build.bat` 已按这个路径输出。

## 第 2 步 · .NET SDK ✅ 已就绪

已检测到 SDK **10.0.404**，这一步不用再做。

## 第 3 步 · 编译

双击：

```
.workbuddy\mod\build.bat
```

它会做三件事：`dotnet build` → 复制 dll → 复制 `mod.json` 到 `Mods\Chroniclaw\`。

编译失败就把控制台里整段报错发我，多长都行。

## 第 4 步 · 进游戏测

1. 进一张地图（新世界或旧存档都行）。
2. 让世界跑一会儿（正常或高倍速），产生一些事件。
3. 按 **F9**，出现「Chroniclaw 史钳 · 世界编年史」小窗。
4. 看三样东西：

| 看什么 | 正常表现 | 不对说明 |
|---|---|---|
| 世界名 | 你存档的世界名 | 取不到 MapStats |
| 年份 | 跟着游戏变 | `history_current_year` 读不到 |
| 日志缓冲 | 0–2000 之间变化 | 日志容器没找到 |

5. 再看磁盘：

```
E:\steam\steamapps\common\worldbox\Chroniclaws\
  _selfcheck.txt                 ← 自检报告，最有用
  <世界名>\line_01\events.jsonl   ← 一行一条
  <世界名>\line_01\chronicle.md   ← 人能读的正文
```

## 第 5 步 · 把这三样发我

1. `Chroniclaws\_selfcheck.txt` 全文
2. `events.jsonl` 前 5 行
3. 小窗截图（或游戏日志里 `[Chroniclaw]` 的行）

有这三样，我就能把 23 个事件的中文模板和 `special1/2/3` 的真实含义全部校准——
这是猜不出来的，必须看真实数据。

---

## v0.1 已知的粗糙处（不是 bug，是故意的）

- **首次运行不灌历史**：只从装上那一刻开始记，历史交给后续的「首次补录」。
- **只有 8 条高置信模板**，其余显示为 `[未分类] 原始名 · s2 · s3`。
- **卷册不分章**：全写进 `chronicle.md`，按年加 `##` 标题。
- **世界线只有 `line_01`**：读档回退的判定还没接。
- **窗口是 IMGUI 占位**：不是书页 UI，只为验证数据流。

## 卸载

删 `Mods\Chroniclaw\` 整个文件夹即可。`Chroniclaws\` 里的记录不会跟着删——
删存档不该删记忆。
