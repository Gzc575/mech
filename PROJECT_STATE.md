# MECH-GZC 开发交接 · 2026-12-17

**当前状态**　桌面目标版 v3.81.0.86，分支 `codex/viz-rokae-rl`。包含 .85 的 Viz 场景与 RL 草稿生成，以及 .86 的珞石工作区。操作说明见 [珞石工作区](docs/rokae-86.md)。

## v3.81.0.86 珞石工作区

- 标准接口 → 珞石 xCore → RL 程序。TCP 连接仍为只读。显式接入 SDK 可能重置运动，工程导入、加载、回 Main 和运行会影响真实控制器。单步仅在本地查看文本，跟随文件只读磁盘文件。控制器侧单步和源码回读尚未接入。
- 桌面更新需同步主程序、程序/robot_control.py、程序/rokae_xcore.py、程序/rokae_session.py 和程序/viz_rokae_rl.py。SDK 子进程使用 IO总表/runtime/rokae 中的 Python 和 SDK。
- 离线检查包含 tests/test_rokae_session.py、tests/test_rokae_linked.py、tests/test_rokae_direct.py、tests/test_viz_rokae_rl.py 及两组在线程序回归。WPF 隔离窗口已验证文件冲突保护、ZIP 读取、执行行和断开清除。实机及混合 DPI 未测。

## v3.81.0.85 读取 Viz 与生成 RL

- 复用当前 Viz 只读场景及已保存流程。纯六轴关节链可生成运动草稿。视觉分支交由 Viz 规划，草稿只取单包路径。实际工程场景加载已验，未做 RobotAssist 编译与真实机器人运行。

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

## v3.81.0.82 本机方案 IO

- 默认读取配置区当前方案的 IO 和 Viz 绑定。方案切换时清理上一方案地址和映射，不从历史 Viz 根路径回退。无方案时选择方案。StationRobot、设备直连按需切换。
- IO 总表的模拟来源、示例数据、模拟输出已移除。旧 mode 0 禁止连接。主程序原有授权输出和工程联动保留，独立后台只读。硬件联调未测。

## v3.81.0.81 合并 IO 控制台（历史）

- 主入口只有 IO 总表和 IO 联动。工程点位在数据来源「工作站 / Viz」，单点 IO 在卡片视图，旧直连的手动测试在「设备直连 → 设备测试」。配置入口保留 IO 配置。总表设备采集与原手动测试有各自的权限和通信路径，切换前先断开。
- 模拟联动和只读观察使用当前点表，模拟写入需先应用映射。工作站联动继续使用原工作站连接与工程映射，不接受本地模拟映射。联动临时勾选不会保存为工作站动作。
- NativeEmbeddedIo.cs 管理导航，IoBoard/ui.cs 共用表格与卡片，IoBoard/runtime/service.py 的 demo_group 仅允许有效模拟会话。切换版本后需使用更新后的后台。编译、窗口切换和离线读回已测，现场设备未测。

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
