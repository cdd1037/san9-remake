# 改良决策目录

本目录保存 `DEC-*`，新增条件见[规格维护](../README.md#规格维护)。

新增决策使用[改良决策模板](../templates/improvement-decision.md)。决策被替代时保留原文件并标为“已废弃”，同时链接替代决策。

## 已确认决策

- [DEC-PERSON-0001：登用失败扣减所属势力忠诚](DEC-PERSON-0001-recruit-failure-affiliation-loyalty.md)

- [DEC-AI-0001：确定性 AI 规划与观察边界](DEC-AI-0001-deterministic-planning-boundary.md)
- [DEC-AI-0002：按目标规划战役，按资源冲突选择方案](DEC-AI-0002-campaign-allocation.md)（P4 目标架构，分阶段迁移）
- [DEC-PROJECT-0001：Godot 表现层与纯 C# 模拟核心分离](DEC-PROJECT-0001-layered-architecture.md)
- [DEC-PROJECT-0002：选择性继承核心体验与现代重组](DEC-PROJECT-0002-selective-inheritance.md)
- [DEC-DATA-0001：JSON 内容源包与本地生成缓存](DEC-DATA-0001-content-pipeline.md)
- [DEC-SIM-0001：确定性结算与显式保存边界](DEC-SIM-0001-determinism-and-saves.md)
- [DEC-SCOPE-0001：最小可玩版本的剧本范围](DEC-SCOPE-0001-scenario-scope.md)
- [DEC-EVENT-0001：神兽事件采用连续的武力成功率参数](DEC-EVENT-0001-shenshou-probability.md)
- [DEC-DUEL-0001：单挑低武力胜者成长采用攻略书与非 PK 版行为](DEC-DUEL-0001-duel-low-martial-winner-growth.md)
- [DEC-RENDER-0001：地图渲染采用现代高精度颜色](DEC-RENDER-0001-high-color-map-rendering.md)
- [DEC-UI-0008：桌面宽屏与固定内容区域布局](DEC-UI-0008-desktop-widescreen-layout.md)（动态地图视口与公共宿主已接入，后续阶段待实施）
- [DEC-UI-0002：用现代方式对齐原作文字效果](DEC-UI-0002-modern-text-effects.md)
- [DEC-RENDER-0004：静态纹理图集与 GPU 缓存](DEC-RENDER-0004-texture-atlases-and-gpu-cache.md)
- [DEC-RENDER-0002：MVP 四季彩色纹理与标准透明混合](DEC-RENDER-0002-seasonal-textures-and-standard-alpha.md)
- [DEC-UI-0003：地图窗口仅做连续边界限制](DEC-UI-0003-continuous-map-camera-boundary.md)

- [DEC-UI-0004：设施名单按原作行为、用原生控件实现](DEC-UI-0004-facility-list-interaction.md)

- [DEC-UI-0006：全图导航与悬停反馈](DEC-UI-0006-overview-navigation.md)

- [DEC-UI-0007：情报浏览的运行态与交互](DEC-UI-0007-information-browser.md)
- [DEC-RENDER-0003：四维图采用固定坐标的程序渐变](DEC-RENDER-0003-procedural-officer-radar.md)

## 已废弃决策

- [DEC-UI-0005：原版文本统一解码与简体显示](DEC-UI-0005-officer-name-normalization.md)（已废弃，由[文字与翻译规范](../text-and-translation.md)取代）

- [DEC-UI-0001：MVP 采用固定 4:3 逻辑画布](DEC-UI-0001-fixed-four-by-three-mvp-canvas.md)（由 DEC-UI-0008 替代）
