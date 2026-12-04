# MECH-GZC v3.81.0.43

这是 GZC 桌面版的源码基线，供本地和云端接续开发。包含 WPF 界面、Python 后端、机器人程序示教页、GP12 模型和在线程序回归测试。

在 Windows PowerShell 运行 `./build.ps1` 可生成桌面主程序，需要 .NET Framework 4.x 编译器及仓库内的 WebView2 引用。运行桌面 UI 需要 Microsoft Edge WebView2 Runtime。完整设备功能还需要对应的 Mech-Mind 通信组件、设备 SDK 和本机 Python 运行环境。安川实时六轴助手需要 .NET 8。定位运行环境和现场相机模型需要在本机另行配置。

交付时在 Windows 上运行 `./build.ps1 -CleanPackage 'D:\发布\MECH-GZC.zip' -RuntimeArchive 'D:\发布\上一版完整包.zip'`。目标父目录须已存在。打包只从完整包取「运行环境」与「定位运行环境」。空白包仅收录运行文件，示教页和程序窗口初次打开为空。每个交付包及其解压位置使用独立的本机配置目录，重复打开同一份解压保留自己的设置。

管理员密码的 SHA-256 校验值由本机环境变量 `GZC_ADMIN_PASSWORD_SHA256` 提供，多个值用逗号分隔。现场账号、配置、Viz/Vision 工程、日志和桌面发布包保存在本机。

GP12 已实机验证位姿和脉冲回读。两点作业及解除 PC 保持已做模拟验证。现场执行和更多型号的同步仍待实机验收。
