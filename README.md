# ArkDesu

在 **Desuwa** 桌面壁纸上展示《明日方舟》干员基建小人与动态立绘（核心逻辑移植自 [HelloWRC/ArkSpine](https://github.com/HelloWRC/ArkSpine)）。插件通过原生 SkiaSharp GPU 管线接入 Avalonia / Skia 渲染，兼容所有 Desuwa 修饰器与驱动绑定。

> 本插件为非官方播放器，**不随插件分发任何游戏素材**。干员模型与语音会在首次加载、浏览选择或互动时，按需从 [Ark-Models](https://github.com/isHarryh/Ark-Models) 与 [Ark-Voice](https://github.com/isHarryh/Ark-Voice) 下载并缓存至本地插件数据目录。

## 功能

- **干员基建小人（`arkdesu:chibi`）**：支持自动活动（待机、游走、坐下、22:00–06:00 夜间睡眠、特殊动作）与活跃度调节，或切换为固定动作；支持透明像素穿透点击、左键拎起拖动与松开落回。
- **干员动态立绘（`arkdesu:portrait`）**：支持完整显示 / 等比铺满、缩放倍率与水平 / 垂直取景，支持点击互动与多语种语音。
- **干员与时装选择器**：双栏浏览，支持按名称、外文名、时装名或模型 Key 搜索，按星级与「仅已下载」筛选，显示下载进度并可手动刷新在线索引。
- **互动与右键菜单**：小人支持触发互动、播放 / 停止语音、恢复自动活动或临时切换动作；立绘支持触发互动、播放 / 停止语音与重置取景。
- **全局设置与缓存管理**：在「设置 → ArkDesu」中配置接通电源（默认 60 FPS，10–120）与使用电池（默认 30 FPS，10–60）帧率、默认语音语种（CN / JP / EN / KR），并查看、打开或清理 `cache/` 目录。

## 元素参数

- **基建小人**：干员与时装（默认阿米娅）、缩放（25%–100%）、自动活动与活跃度、动作开关 / 固定动作、点击拖动互动、语音开关、语种与音量；除固定动作与语种外均支持驱动绑定。
- **动态立绘**：干员与时装、等比铺满、缩放倍率（0.25–4.0）、水平 / 垂直取景（0.0–1.0）、点击互动、语音开关、语种与音量；除语种外均支持驱动绑定。

## 兼容性与说明

- 语音播放（`winmm.dll`）与电池状态检测（`kernel32.dll`）基于 Windows API；非 Windows 平台会跳过语音并默认按接通电源处理。
- 互动语音按以下顺序回退：元素语种 → 插件默认语种 → 中文（CN）→ 日语（JP）。
- 使用 Spine 3.8 运行时，仅兼容对应的基建小人与动态立绘资源；已缓存目录与模型可离线读取。

## 许可与致谢

- 本插件目前基于 [PolyForm Noncommercial License 1.0.0](https://polyformproject.org/licenses/noncommercial/1.0.0) 许可（见 `LICENSE.txt`），未经著作权人特别许可不得用于商业行为。
- 核心逻辑移植自 [HelloWRC/ArkSpine](https://github.com/HelloWRC/ArkSpine)（MIT License，见 `LICENSE.ArkSpine.txt`）。
- Spine C# 运行时 3.8 独立许可，详见 `vendor/spine-csharp/ORIGIN.md`、`vendor/spine-csharp/LICENSE` 与 `licenses/Spine-Runtimes.txt`；第三方依赖声明见 `licenses/NOTICES.txt`。
- 《明日方舟》角色、模型、美术与语音权利归其各自权利人所有。
