# MECH-GZC 工站初始化

运行 StationSetup.exe。需要 Windows x64 和 Microsoft Edge WebView2 Runtime。窗口可以独立放大、缩小和拖动。

每次打开时同步 GZC 已保存的浅色／深色、玻璃材质和透明度。首次使用且本机没有 GZC 外观设置时，使用深色玻璃。

打开时读取本机 IPv4 网卡。选中直连设备的网卡后，可检查可达地址，选择或手填 PLC、机器人 IP。首次设地址提供候选 IP，当设备支持相应厂商工具时，在该工具里写入后回本页核对。设备清单可登记多台不同品牌的 PLC 和机器人。

软件可通过 Modbus TCP 读支持设备标识的 PLC，并读取线圈与离散输入。其他协议可登记地址和做 Ping 核验。当前支持保存 Viz 映射草稿，应用和 Viz 两端验收仍待接入。配置草稿保存在当前 Windows 用户目录。

开发时运行 build.ps1，使用 .NET Framework 编译器构建并执行本机回环自检。WebView2 组件随目录提供。
