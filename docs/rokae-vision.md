# 珞石 RL 与 Mech-Vision 单点接口

## 使用范围

在 RobotAssist 导出的本机模块内编辑。程序运行在珞石控制器上，Vision 每轮返回一个 TCP。GZC 不启动 Viz，不写控制器，不代替机器人程序的运动、夹具和异常处理。环境须有匹配控制器的梅卡 RL 接口库和已初始化的 Socket。核对库中的 Pos_Num、Last_Data、MM_J、MM_Get_Pose 等符号，检查 EXIT 是否符合本站异常处理。保留现场程序副本。

## 操作

1. 标准接口选珞石 xCore，进入 RL 程序，打开本机 .mod。事先在项目声明抓取和派生点 robtarget。已有固定点可按变量名引用。
2. 将光标放在主循环内空行，点「Vision 取点 / 相对点」。选择单点抓取，填写工程号、结果点和位姿类型。默认类型 1，类型 0 仅用于无需传位姿的固定相机。检查预览后插入。
3. 在后面的空行引用抓取点，选择工件系 Offs、工具系 RelTool 或绝对 Z 平面。平面相对当前工件系，保留参考点其余分量。允许引用前一结果点。不要把绝对 Z 与增量混用。需单独核对坐标系、TCP、姿态、路径、干涉和范围。
4. 光标放回生成段即可调整参数。改过正文时不会自动替换。另存本机生成副本，在 RobotAssist 编译确认。所有动作与 IO 联锁由现场 RL 程序定义。

## 跨页核验

连接珞石 xCore 后，在标准接口、示教程序、IO 总表和调试工作区比对运行、伺服及报警。IO 总表选择设备直连的珞石，填同一 IP 并连接，确认置位项。切页沿用该采集会话，不会自动连接设备。异址、无反馈、断开或采样超过三秒时不应显示旧值。置位信号最多展示四项，完整列表看总表。控制器未提供当前行号，不能用运行标志推断抓取进度。

## 验证

Windows 按项目说明准备 IO 依赖并构建，运行 MECH-GZC.exe --validate。检查字段校验、手改保护、回读、切换品牌、断开及重新连接。现场版本尚需 Windows 编译、RobotAssist 核验和设备验收。

- [Mech-Mind 珞石接口](https://docs.mech-mind.net/zh/robot-integration/latest/standard-interface-robot/rokae-interface-commands.html)
- [珞石 xCore SDK](https://github.com/RokaeRobot/xCoreSDK-CPP)
