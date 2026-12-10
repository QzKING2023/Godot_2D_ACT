# ACT Spike（遗迹行者）

基于 **Godot 4.5.1 (.NET 8 / C#)** 的 2D 动作战斗垂直切片，遵循 [ADR-0001](Docs/adr/0001-procedural-geometric-art.md) 采用纯 2D 程序化几何美术（**遗迹几何表现**硬边剪影切面，原生 `1280×720` `canvas_items` / `keep`）与启动时内存 16-bit PCM 音效合成，零外部贴图与音频资产。

## 玩法与视听概览

- **完整流程（16 个场景）**：
  - `Scenes/Title.tscn` 标题页 → **9 关教学**（移动 / 攻击 / 技能 / 格挡 / 闪避 / 完美防御 / **延迟范围** / 时缓 / 实战）→ `FormalRoute` → `FormalEncounter`（3 波锁门遭遇战）→ `CoreLoop` 巨构核心（遗迹守卫）→ `TowerApproachEncounter` 高塔前哨战（4 波立体混编遭遇战）→ `TowerThroneRoom` 高塔王座厅（高塔裁决者）→ `Victory` 通关结算页。
  - 击败遗迹守卫后穿过出口，以满生命、满格挡值和满时缓资源进入高塔前哨战（`TowerApproachEncounter`），清剿 4 波立体混编敌兵后即可踏入高塔王座厅挑战高塔裁决者；击败高塔裁决者后穿过王座出口门柱即可通关。
  - 标题页可选择「挑战遗迹守卫」或「直面高塔裁决者」，直接以满状态开战。结算页选择「再战 Boss」或按 `R` 可重返高塔王座厅。
- **双首领**：遗迹守卫以双阶段过载守住巨构核心。高塔裁决者以架刃、飞刃和地面危险物展开两阶段剑斗，削空架势可创造输出窗口。
- **三类 Boss 攻击前摇信号与应对**：
  - **普通斩击（金色扇形扫掠）**：按住格挡或闪避；在命中前 `0.25s` 内起手格挡可触发**完美格挡**并震慑 Boss。
  - **破防抓取（绯红矩形区 + 收缩 X）**：不可格挡，需使用**闪避**或 **`K` 方向位移技能**避开；完美闪避可返还 `+20` 时缓能量。
  - **延迟范围（紫罗兰收缩倒计时圆环）**：长前摇范围爆发，建议提前移动脱离威胁区或开启**时缓**争取反应窗口。
- **程序化音画表现**：
  - 四层视差荒原高塔背景随关卡主题渐进变化，区域边界与出口以发光几何门柱表达解锁状态。
  - 内置 23 路 22050 Hz 单声道 PCM16 合成音效（斩击、位移、命中、受击、格挡/完美格挡、闪避/完美闪避、三种前摇警报、时缓启停、飞刃与投射物、架势击破和首领阶段转变），支持 8 声部复音与防爆音包络。

## 操作说明（键鼠 / Xbox 手柄）

### 战斗与关卡控制

| 功能 | 键盘 / 鼠标 | Xbox 手柄 | 说明 |
|---|---|---|---|
| 移动 / 瞄准方向 | `W` `A` `S` `D` | 左摇杆（`LS`） | 左右移动；配合 `K` 控制位移方向 |
| 跳跃 | `Space` | `A` | 按住跳高，松键缩短上升。单向台上按下＋跳跃可下穿 |
| 普通攻击 | `J` / 鼠标左键 | `X` | 三段近战连斩 |
| 闪避 | `Left Shift` | `B` | 快速突进躲避（0.15 秒完美窗口，0.25 秒全长，结束后冷却 0.16 秒） |
| 格挡 | `Left Ctrl`（按住） | `RB`（按住） | 举盾格挡（起始 `0.25s` 为完美格挡窗口） |
| 时缓视觉场 | `Q`（按住） | `LB`（按住） | 开启 `0.35x` 慢放（消耗时缓能量，松开或耗尽恢复） |
| 方向位移技能 | `K`（按住 / 配合方向） | `Y` | 快点释放立即穿刺，长按 0.10 秒进入瞄准，成功释放扣 15 时缓能量 |
| 暂停菜单 | `Esc` | `Start` | 打开暂停浮层（继续 / 重置当前关 / 返回标题） |
| 重置当前关 | `R` | `View` (`Back`) | 立即重置当前场景与状态 |
| 调试覆盖层 | `F3` | — | 开关左上角状态机与战斗事件调试面板（默认关闭） |

### 菜单导航（标题页 / 暂停菜单 / 胜利页）

- **选择**：`W` / `S`、方向键上下、手柄十字键/左摇杆上下，或鼠标悬停
- **确认**：`Enter`、`Space`、`J`、Xbox `A`，或鼠标左键点击
- **返回 / 继续**：`Esc` 或 Xbox `B`（胜利页按 `R` 可立即再战 Boss）

## 策划文档与调参

[战斗与关卡策划拆解](Docs/COMBAT_DESIGN_BREAKDOWN.md) 记录动作窗口、资源循环、两名首领的容错与 TTK 模型，以及评级和关卡节奏。在 Godot Inspector 中打开 [Resources/Config](Resources/Config/) 下的 `.tres`，可调整战斗窗口、时缓、高塔裁决者招式与架势、遭遇战阵容与刷新间隔。实机通关在用户目录保存 `combat_telemetry_latest.json`。

## 构建与自动化验证

环境要求：`.NET 8.0+ SDK`、`Godot_v4.5.1-stable_mono_win64_console.exe`（默认路径 `D:\Godot\Godot_v4.5.1-stable_mono_win64_console.exe`，可通过 `$env:GODOT_CONSOLE` 覆盖）。

```powershell
# 首次在干净目录/worktree 构建前还原 NuGet 依赖
dotnet restore "ACT Spike.csproj"

# 0 警告编译校验
dotnet build "ACT Spike.csproj" --no-restore -warnaserror

# 完整自动化验收门（Debug + ExportRelease 双配置 0 警告构建 + ACT_SMOKE=1 全链路 headless 烟测）
powershell -ExecutionPolicy Bypass -File verify.ps1
```

单独运行 headless 烟测：

```powershell
$env:ACT_SMOKE = '1'
& 'D:\Godot\Godot_v4.5.1-stable_mono_win64_console.exe' --headless --path . --log-file '.godot\headless-smoke.log' --quit-after 3600
Remove-Item Env:ACT_SMOKE
```

## Windows 独立导出

仓库已包含 `export_presets.cfg`（预设 `"Windows Desktop"`，`x86_64`；`.builds/` 与 `build/` 均已加入 `.gitignore`）。`Tests/Smoke/` 下的全部烟测代码在 `ExportRelease` 构建配置与导出阶段自动裁剪隔离（`ACT Spike.csproj` 排除 `Tests\**\*.cs`、`#if !EXPORTRELEASE` 剥离 `ACT_SMOKE` 钩子、`export_presets.cfg` 排除 `Tests/` 且关闭调试符号 `dotnet/include_debug_symbols=false`）。

1. **安装匹配的导出模板**：确保安装与引擎版本 **`4.5.1.stable.mono.official.f62fdbde1`** 完全匹配的 Godot 4.5.1 Mono 导出模板（`.tpz` 可在 Godot 编辑器内通过「编辑器 → 管理导出模板 → 从文件安装」导入，或解压至 `%APPDATA%\Godot\export_templates\4.5.1.stable.mono\`）。
2. **执行导出**（可导出至预设默认路径或显式指定目录，如 `build/windows/ACT_Spike.exe`）：

```powershell
New-Item -ItemType Directory -Force build\windows | Out-Null
& 'D:\Godot\Godot_v4.5.1-stable_mono_win64_console.exe' --headless --path . --export-release "Windows Desktop" "build/windows/ACT_Spike.exe"
```

3. **启动验证**：将输出目录（含 `ACT_Spike.exe`、`.pck` 与随附 `data_ACT Spike_windows_x86_64/` 目录）复制到干净目录后双击 `ACT_Spike.exe` 运行（已验收发布记录见 [`Docs/RELEASE_QA_RECORD.md`](Docs/RELEASE_QA_RECORD.md)）。

## 已知限制与手工验收边界

- **无 BGM 与剧情系统**：依据垂直切片范围，仅合成 23 个战斗/前摇/时缓瞬态音效，不含持续背景音乐与多关卡扩展。
- **中文系统字体回退**：运行时通过 `UiFonts` 按顺序查找 `Microsoft YaHei UI` / `Microsoft YaHei` / `Noto Sans CJK SC` / `PingFang SC` / `SimHei` / `Segoe UI`，在精简 Windows 环境中确保保留上述任一中文字体以免退化为系统默认回退字体。
- **headless 烟测静音与渲染隔离**：`ACT_SMOKE=1` / `--headless` 下音频控制器进入安全静音模式且不进行实际像素听感/视觉验收；实机听感、无 `F3` 视觉可读性、真实手柄连机与导出包双击运行须按 [`Docs/RELEASE_QA_RECORD.md`](Docs/RELEASE_QA_RECORD.md) 手工确认。
