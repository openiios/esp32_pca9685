# PYUI —— Python 串口通信类

## 文件

- `arm_serial.py`：`ArmSerialClient`，Python 版的机械臂串口通信类（与 C# 的 `SerialPortService` 功能对应）

## 依赖

```bash
pip install pyserial
```

## 快速使用

```python
from arm_serial import ArmSerialClient

print(ArmSerialClient.list_ports())          # ['COM3', ...]

with ArmSerialClient("COM3") as arm:
    print(arm.status())                      # STATUS gripper=... pca=OK idle
    arm.home()                               # HOME
    arm.send_raw(5, 210)                     # RAW,5,210
    arm.send_raw(2, 180)                     # RAW,2,180
    arm.send_grip(50)                        # GRIP,50
    print(arm.i2c_scan())                    # I2C
```

## API 说明

| 方法/属性 | 说明 |
|---|---|
| `list_ports()` | 列出系统可用串口 |
| `open(port, baudrate=115200)` / `close()` | 打开/关闭串口（DTR/RTS 关闭，避免打开时复位 ESP32） |
| `is_open` | 串口是否已打开 |
| `send_line(cmd)` | 发送一条原始命令（自动追加 `\n`） |
| `wait_line(timeout=2.0)` | 等待下一条返回行，超时返回 `None` |
| `drain_lines()` | 取出所有已收到的返回行 |
| `lines` | 所有返回行的 `queue.Queue`（供 UI 或线程读取） |
| `on_line` | 可选回调，在接收线程中触发（UI 需自行切回主线程） |
| `home()` | 发送 `HOME` 并等待响应 |
| `status()` | 发送 `STATUS` 并返回状态行 |
| `i2c_scan()` | 发送 `I2C` 并收集扫描输出 |
| `send_raw(ch, ticks, check_range=True)` | 发送 `RAW,<ch>,<ticks>`，本地按通道范围预校验 |
| `send_grip(pct, check_range=True)` | 发送 `GRIP,<pct>`，0..100 |

通道计数范围（`CHANNEL_TICK_RANGES`，与固件 `control.cpp` 一致）：

| 通道 | 范围 |
|---|---|
| CH0 gripper | 80..250 |
| CH1 joint1 | 80..500 |
| CH2 joint2 | 20..280 |
| CH3 joint3 | 80..550 |
| CH4 joint4 | 80..500 |
| CH5 joint5 | 80..400 |

## 命令行测试

```bash
python arm_serial.py COM3
```

会列出可用串口并依次发送 `STATUS`、`RAW,5,210`、`GRIP,50`。
