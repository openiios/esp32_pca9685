"""
机械臂串口通信类 (ESP32 + PCA9685 六轴机械臂固件)

依赖: pyserial
    pip install pyserial

基本用法:
    from arm_serial import ArmSerialClient

    with ArmSerialClient("COM3") as arm:
        print(arm.status())
        arm.send_raw(5, 210)
        arm.send_grip(50)
        arm.home()

协议说明:
    115200 8N1，一条命令一行，以 "\\n" 结尾，ASCII。
    固件返回以 "OK," 或 "ERR," 开头的行。
"""

from __future__ import annotations

import threading
import time
from queue import Empty, Queue
from typing import Callable, Optional

try:
    import serial
    from serial.tools import list_ports as _list_ports
except ImportError:  # pragma: no cover
    serial = None       # type: ignore[assignment]
    _list_ports = None  # type: ignore[assignment]


# 固件各通道允许的 PCA 计数范围 (与 src/control.cpp 的 CHANNEL_MIN/MAX_TICKS 一致)
CHANNEL_TICK_RANGES: dict[int, tuple[int, int]] = {
    0: (80, 250),
    1: (80, 500),
    2: (20, 280),
    3: (80, 550),
    4: (80, 500),
    5: (80, 400),
}

CHANNEL_NAMES: dict[int, str] = {
    0: "gripper",
    1: "joint1",
    2: "joint2",
    3: "joint3",
    4: "joint4",
    5: "joint5",
}


class ArmSerialError(RuntimeError):
    """串口通信相关异常"""

## 1) 只传端口，之后手动 open
## arm = ArmSerialClient("COM3")            # port="COM3"，其余用默认值
# 2) 界面里常用：构造时不传端口，把收到的行放到队列
## self.arm = ArmSerialClient(on_line=self._rx_queue.put)
# 等价于 ArmSerialClient(port=None, baudrate=115200, on_line=..., timeout=0.5)
class ArmSerialClient:
    """机械臂串口客户端：发送指令、按行接收返回。

    - send_line() / send_raw() 等：发送一条指令（自动追加换行符）
    - lines：所有收到的完整行都会放进这个 Queue（可用 wait_line() 取出）
    - on_line：可选回调，在接收线程中调用（UI 中请自行切回主线程）
    """

    def __init__(
        self,
        port: Optional[str] = None,
        baudrate: int = 115200,
        on_line: Optional[Callable[[str], None]] = None,
        timeout: float = 0.5,
    ) -> None:
        if serial is None:
            raise ArmSerialError("缺少 pyserial，请先执行: pip install pyserial")

        self.port = port
        self.baudrate = baudrate
        self.timeout = timeout
        self.on_line = on_line

        self.lines: Queue[str] = Queue()
        self._serial: Optional[serial.Serial] = None
        self._reader: Optional[threading.Thread] = None
        self._stop = threading.Event()
        self._write_lock = threading.Lock()

    # ------------------------------------------------------------------
    # 端口查询 / 打开 / 关闭
    # ------------------------------------------------------------------

    @staticmethod
    def list_ports() -> list[str]:
        """返回系统当前可用串口名，如 ['COM3', 'COM4']"""
        if _list_ports is None:
            raise ArmSerialError("缺少 pyserial，请先执行: pip install pyserial")
        return sorted(p.device for p in _list_ports.comports())

    @property
    def is_open(self) -> bool:
        s = self._serial
        return s is not None and s.is_open

    def open(self, port: Optional[str] = None, baudrate: Optional[int] = None) -> None:
        """打开串口。port 省略时使用构造时传入的端口。"""
        port = port or self.port
        if not port:
            raise ArmSerialError("未指定串口名")
        if baudrate:
            self.baudrate = baudrate
        if self.is_open:
            self.close()

        try:
            # 先设置参数(含 DTR/RTS=False)再 open，避免打开串口时把 ESP32 复位
            s = serial.Serial()
            s.port = port
            s.baudrate = self.baudrate
            s.bytesize = serial.EIGHTBITS
            s.parity = serial.PARITY_NONE
            s.stopbits = serial.STOPBITS_ONE
            s.timeout = self.timeout
            s.write_timeout = 1.0
            s.dtr = False
            s.rts = False
            s.open()
        except serial.SerialException as exc:
            raise ArmSerialError(f"打开串口 {port} 失败: {exc}") from exc

        self.port = port
        self._serial = s
        self._stop.clear()
        self._reader = threading.Thread(
            target=self._reader_loop, name="ArmSerialReader", daemon=True
        )
        self._reader.start()

    def close(self) -> None:
        """关闭串口并停止接收线程"""
        self._stop.set()
        s, self._serial = self._serial, None
        if s is not None:
            try:
                if s.is_open:
                    s.close()
            except Exception:
                pass
        reader, self._reader = self._reader, None
        if reader is not None and reader is not threading.current_thread():
            reader.join(timeout=1.0)

    def __enter__(self) -> "ArmSerialClient":
        if not self.is_open:
            self.open()
        return self

    def __exit__(self, exc_type, exc, tb) -> None:
        self.close()

    # ------------------------------------------------------------------
    # 收发
    # ------------------------------------------------------------------

    def send_line(self, command: str) -> str:
        """发送一条原始指令（自动追加 '\\n'），返回实际发送的文本。"""
        if not self.is_open:
            raise ArmSerialError("串口未打开")

        cmd = command.strip()
        if not cmd:
            raise ValueError("命令不能为空")

        data = (cmd + "\n").encode("ascii", errors="strict")
        with self._write_lock:
            try:
                self._serial.write(data)  # type: ignore[union-attr]
                self._serial.flush()      # type: ignore[union-attr]
            except serial.SerialException as exc:
                raise ArmSerialError(f"发送失败: {exc}") from exc
        return cmd

    def wait_line(self, timeout: Optional[float] = 2.0) -> Optional[str]:
        """等待下一条返回行；超时返回 None。"""
        try:
            return self.lines.get(timeout=timeout)
        except Empty:
            return None

    def drain_lines(self) -> list[str]:
        """取出当前已收到的全部返回行。"""
        result: list[str] = []
        while True:
            try:
                result.append(self.lines.get_nowait())
            except Empty:
                return result

    # ------------------------------------------------------------------
    # 常用指令封装
    # ------------------------------------------------------------------

    def home(self) -> str:
        """所有关节回到参考姿态，返回固件响应（超时返回 None）"""
        return self._send_and_wait("HOME")

    def status(self) -> Optional[str]:
        """查询状态，返回 STATUS 行"""
        self.send_line("STATUS")
        return self.wait_line(timeout=1.0)

    def i2c_scan(self, timeout: float = 5.0) -> list[str]:
        """I2C 诊断扫描，返回过程中收到的所有行（直到 scan 结束或超时）"""
        self.send_line("I2C")
        out: list[str] = []
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            line = self.wait_line(timeout=0.2)
            if line is None:
                if out:
                    break
                continue
            out.append(line)
            if "I2C scan" in line:
                break
        return out

    def send_raw(
        self, ch: int, ticks: int, check_range: bool = True
    ) -> Optional[str]:
        """单关节按 PCA 计数运动: RAW,<ch>,<ticks>

        check_range=True 时本地先按固件的通道范围校验（固件仍会再校验一次）。
        返回固件响应（OK,RAW / ERR,LIMIT / ERR,CHANNEL），超时返回 None。
        """
        if ch not in CHANNEL_TICK_RANGES:
            raise ValueError(f"通道号必须在 0..5，收到 {ch}")
        if check_range:
            lo, hi = CHANNEL_TICK_RANGES[ch]
            if not (lo <= ticks <= hi):
                raise ValueError(
                    f"通道 {ch}({CHANNEL_NAMES[ch]}) 的 ticks 必须在 {lo}..{hi}，收到 {ticks}"
                )
        return self._send_and_wait(f"RAW,{ch},{ticks}")

    def send_grip(self, percent: int, check_range: bool = True) -> Optional[str]:
        """夹爪开合: GRIP,<pct>，0=闭合 100=张开"""
        if check_range and not (0 <= percent <= 100):
            raise ValueError(f"夹爪百分比必须在 0..100，收到 {percent}")
        return self._send_and_wait(f"GRIP,{percent}")

    def _send_and_wait(self, command: str, timeout: float = 1.0) -> Optional[str]:
        self.send_line(command)
        return self.wait_line(timeout=timeout)

    # ------------------------------------------------------------------
    # 接收线程
    # ------------------------------------------------------------------

    def _reader_loop(self) -> None:
        while not self._stop.is_set():
            s = self._serial
            if s is None or not s.is_open:
                break
            try:
                raw = s.readline()  # 超时返回 b""
            except Exception:
                break
            if not raw:
                continue

            line = raw.decode("ascii", errors="replace").strip("\r\n")
            if not line:
                continue

            self.lines.put(line)
            if self.on_line is not None:
                try:
                    self.on_line(line)
                except Exception:
                    pass


def _demo() -> None:  # pragma: no cover
    """命令行简单测试: python arm_serial.py COM3"""
    import sys

    ports = ArmSerialClient.list_ports()
    print("可用串口:", ports)
    if len(sys.argv) < 2:
        print("用法: python arm_serial.py <串口名，如 COM3>")
        return

    with ArmSerialClient(sys.argv[1]) as arm:
        print("已打开", arm.port)
        print("STATUS ->", arm.status())
        print("RAW,5,210 ->", arm.send_raw(5, 210))
        print("GRIP,50 ->", arm.send_grip(50))


if __name__ == "__main__":  # pragma: no cover
    _demo()
