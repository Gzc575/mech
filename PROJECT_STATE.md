# MECH-GZC 开发交接 · 2026-12-16

**当前状态**　桌面目标版 v3.81.0.80，分支 `codex/station-select-connect`。保留 v3.81.0.78 问题画布。IO 总表已内嵌，工程 IO 保留原方案与 Viz 功能。

## 接手先看

1. 从仓库根目录核对分支、工作树、`版本信息源码.cs` 和本机安装目录的「本版更新与核验.json」。文档提交可晚于桌面程序版本。
2. [开发与验收备忘](docs/page-review.txt) 是 12 月 16 日桌面 TXT 的快照。按当前任务查相关章节，验收统一用第八节。备忘写的是要求，已验证范围见下表。
3. 一次改一页。对照配置区按钮、IO 直连输入行、调试工作区浮窗。每步只保留一个主操作，沿用当前方案和选择。明确要求先看时，用隔离预览，保留桌面版。

## 近期交付和边界

| 代码 | 已核对 | 仍需区分 |
| --- | --- | --- |
| `c1c0e73` | 左键新建或切回组，Ctrl＋左键增减面，同组共用厚度。两版窗口通过分组预览检查，四项加厚测试通过 | 未在现场模型上执行覆盖 |
| `c222cd0` | 单个 Viz 实例中，资源树选中的场景物体能解析到 STL 并加载网格。原位更新在临时文件上验证了备份和外部改动拦截 | GZC 刷新和 Viz 热重载分开核对。大模型保留原网格并追加封闭厚片 |
| `cfdd763` | 运行包可排除回放数据，保留源工程采集设置。转移校验通过再发布副本 | 保留原方案。复制完成不代表新工作站已实机验证 |

## 改动与验证入口

- 选面和原位更新查 `StlFaces/Thickness.cs`、`StlFaces/worker.py`、`tests/test_stl_per_face.py`。跟随 Viz 查 `NativeConvexVizFollow.cs`、`程序/viz_scene_reader.py`。
- 界面复用 WPF 主题。核对悬停、按压复位、动效关闭、壁纸取景、浮窗重叠和跨屏缩放。下拉展开前、中、后实测同排高度，避免白底和整行拉伸。动态效果用实际交互或录屏验收。
- 编译入口为 `build.ps1` 和 `StlFaces/build.ps1`。桌面程序可用 `--validate` 检查初始化。真实窗口、安装后复验和实机结果分开记录。未获明确授权不得运行设备或改现场工程。空白包检查见 [README](README.md)。
- Viz 热重载、碰撞定位、异常跳转等仅为候选建议。下一步先核对用户指定页面和验收目标。

## v3.81.0.80 内嵌 IO 总表

- 左侧 IO 总表默认选中新总表。原方案入口改为工程 IO。IO 直连的点位映射只切换标签页，空闲时会带入机器人参数。映射保存到 v1.2 同一后台，不自动改工作站工程。
- NativeEmbeddedIo.cs 和 IoBoard/ui.cs 共用原生控件。主程序构建定义 IO_EMBEDDED。全新检出先运行 python IoBoard/prepare.py，再运行根目录 build.ps1。主程序只需要后台运行时，发布清单排除独立前端。
- WPF 隔离窗口已验证深浅色、模拟连接、应用、联调面板和跨页返回。工程 IO 三按钮在 125% 下高度均为 38.4 DIP，中心线同高。实际硬件和混合屏未测。

## v3.81.0.79 珞石直连与 IO 总表（历史）

- 主程序入口为 IO 总表 → IO 直连 → 机器人 · 珞石。直接采集仅支持只读，设备地址与映射窗口分别管理。点位映射启动独立 IO 总表 v1.2，修改后通过独立后台 RPC 读回，不自动同步到主程序、PLC、机器人或 Viz。
- 直连实现见 NativeDirectIo.cs、程序/direct_io.py、程序/rokae_direct.py。使用定位运行环境中的 CPython 3.12 x64 启动程序/rokae/read_io.py。SDK 来自 https://github.com/RokaeRobot/xCoreSDK-Python/releases/tag/v0.7.1 的 Windows 压缩包，原始 SHA256 为 ab6050740aeafd50925825ef4836ce3d9f01a5cb1e6ff5a509e56f560e582de5。许可见程序/rokae/RokaeLicense.txt。
- 独立版从新检出目录构建时先运行 python IoBoard/prepare.py 下载并校验依赖，再运行 .\IoBoard\build.ps1。也可使用 v1.2 交付包内的 runtime 目录放到根目录 IO总表 下再构建。先构建独立版再生成主程序交付包，清单见 IoBoard/runtime-files.txt。
- 编译和 --validate 通过。真实 WPF 窗口下切换设备、机型下拉高度、模拟板 2 端口 8～11 及只读限制通过。tests/test_rokae_direct.py 覆盖错误重试和写入拒绝。现场 SDK 通信、实际 Hub/Viz、跨屏和混合 DPI 未测。

## 交接记录

编号 PH-20261216-GZC-01　状态为材料已核对，等待接手核验。范围为当前仓库的上下文整理与提交。源任务编号与接手编号留空。
