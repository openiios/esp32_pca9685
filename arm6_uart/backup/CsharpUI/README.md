# ArmUi —— 六轴机械臂串口调试上位机 (WPF / C#)

用于通过串口向 ESP32 机械臂固件发送指令并显示返回。

## 文件说明

- `ArmUi.csproj`：工程文件（.NET 8，WPF）
- `SerialPortService.cs`：串口通信类（独立封装）：打开/关闭串口、按行发送（自动追加 `\n`）、按行接收并触发 `LineReceived` 事件
- `MainWindow.xaml` / `MainWindow.xaml.cs`：简单 WPF 界面

## 界面功能

- 串口选择、刷新、打开/关闭（默认 115200 8N1，无流控，DTR/RTS 关闭避免复位板子）
- 快捷按钮：`HOME`、`STATUS`、`I2C`
- `RAW,<ch>,<ticks>`：选择通道 0~5 和 ticks 后发送
  - 范围：CH0 为 80..250，CH2 为 20..280，CH3 为 80..550，CH5 为 80..400，其余通道为 80..500
- `GRIP,<pct>`：滑块 0~100 选择夹爪百分比后发送（0=闭合，100=张开）
- 手动命令：任意一行命令直接发送
- 右侧收发日志：`TX>` 为发送的命令，`RX<` 为固件返回

## URDF 预览窗口

主窗口顶部点击“URDF 预览”打开独立 3D 窗口，显示 `urdf/arm_preview.urdf`：

- 左键拖动旋转视角，滚轮或“放大 + / 缩小 −”按钮缩放，“重置视角”恢复
- 右侧滑块按 URDF `<limit>` 范围调整各关节角度，模型实时更新
- 勾选“拖动时同步机械臂(串口)”后，拖动滑块会把关节角度换算成 tick，
  每 60ms 节流发送一次 `RAW,<ch>,<ticks>` 给已打开的串口，实物跟随模型运动
- 换算沿用原 CAL 标定表（未实测，方向/零位以实机为准），并按固件各通道
  允许范围限幅：CH0 80..250、CH1 80..500、CH2 20..280、CH3 80..550、
  CH4 80..500、CH5 80..400
- `joint1..joint5` 分别对应 CH1..CH5，`r_joint`（手指/夹爪）对应 CH0

## 运行

需要 .NET 8 SDK（Windows）：

```bash
cd backup/CsharpUI/ArmUi
dotnet run
```

或者用 Visual Studio 2022 打开 `ArmUi.csproj` 运行（首次会自动还原 NuGet 包 `System.IO.Ports`）。

## 使用步骤

1. 关闭其它占用串口的程序（如 `pio device monitor`）
2. 选择串口（如 COM3），点击“打开串口”
3. 等接收区出现启动信息（`ESP32_READY`）后发送指令
4. 发送后查看日志中的 `RX<` 返回，例如：
   - `STATUS` -> `STATUS gripper=0 ... pca=OK idle`
   - `RAW,0,200` -> `OK,RAW`
   - `GRIP,50` -> `OK,GRIP`

## 注意

- 命令里的逗号必须是英文逗号，命令需大写
- `OK,RAW` / `OK,GRIP` 只表示指令已写入 PCA9685，程序为开环控制，不代表舵机实际到位
