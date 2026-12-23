"""
六轴机械臂串口调试界面 (Tkinter)

依赖: pyserial (arm_serial.py)
运行: python arm_ui.py

功能:
  - 选择/刷新串口，打开/关闭 (115200 8N1)
  - 快捷指令: HOME / STATUS / I2C
  - RAW,<ch>,<ticks>: 选择通道和 ticks 后发送
  - GRIP,<pct>: 滑块 0..100 发送夹爪百分比
  - 手动命令: 任意命令直接发送
  - 右侧收发日志: TX> 发送, RX< 接收
"""

from __future__ import annotations

import queue
import tkinter as tk
from datetime import datetime
from tkinter import scrolledtext, ttk

# 从 arm_serial.py 导入串口通信类 ArmSerialClient 及相关常量
# CHANNEL_TICK_RANGES: 各通道允许的 ticks 范围(用于界面本地校验)
# CHANNEL_NAMES: 通道编号 -> 名称(如 5 -> "joint5")
# ArmSerialError: 串口通信异常
from arm_serial import (
    CHANNEL_NAMES,
    CHANNEL_TICK_RANGES,
    ArmSerialClient,
    ArmSerialError,
)


class ArmControlApp:
    """机械臂串口调试主界面：管理串口连接、指令发送和收发日志显示。"""

    def __init__(self, root: tk.Tk) -> None:
        """初始化应用：创建串口客户端、构建界面、启动接收轮询和关闭处理。"""
        self.root = root
        self.root.title("六轴机械臂串口调试 (Python)")
        self.root.geometry("980x640")

        self._rx_queue: queue.Queue[str] = queue.Queue()
        # 创建 arm_serial.py 中的串口客户端：
        # on_line 回调会在接收线程中把收到的每一行放入队列，
        # 界面线程随后在 _poll_rx() 中从队列取出并显示到日志区
        self.arm = ArmSerialClient(on_line=self._rx_queue.put)

        self._build_ui()
        self.refresh_ports()

        self.root.protocol("WM_DELETE_WINDOW", self._on_close)
        self.root.after(50, self._poll_rx)

    # ------------------------------------------------------------------
    # 界面
    # ------------------------------------------------------------------

    def _build_ui(self) -> None:
        """构建界面布局：顶部串口栏、左侧指令控制区、右侧收发日志区。"""
        top = ttk.Frame(self.root, padding=(8, 8, 8, 4))
        top.pack(side=tk.TOP, fill=tk.X)

        ttk.Label(top, text="串口:").pack(side=tk.LEFT)
        self.port_var = tk.StringVar()
        self.port_combo = ttk.Combobox(top, textvariable=self.port_var, width=10, state="readonly")
        self.port_combo.pack(side=tk.LEFT, padx=4)
        ttk.Button(top, text="刷新", width=6, command=self.refresh_ports).pack(side=tk.LEFT, padx=2)

        ttk.Label(top, text="波特率:").pack(side=tk.LEFT, padx=(12, 0))
        self.baud_var = tk.StringVar(value="115200")
        ttk.Combobox(top, textvariable=self.baud_var, width=9, state="readonly",
                     values=("115200", "9600")).pack(side=tk.LEFT, padx=4)

        self.open_btn = ttk.Button(top, text="打开串口", width=10, command=self.toggle_open)
        self.open_btn.pack(side=tk.LEFT, padx=(12, 0))
        self.conn_label = ttk.Label(top, text="未连接")
        self.conn_label.pack(side=tk.LEFT, padx=8)

        body = ttk.Frame(self.root, padding=(8, 4, 8, 8))
        body.pack(side=tk.TOP, fill=tk.BOTH, expand=True)

        left = ttk.Frame(body)
        left.pack(side=tk.LEFT, fill=tk.Y, padx=(0, 8))

        # 快捷指令
        quick = ttk.LabelFrame(left, text="快捷指令", padding=6)
        quick.pack(fill=tk.X, pady=(0, 8))
        for text, cmd in (("HOME", "HOME"), ("STATUS", "STATUS"), ("I2C", "I2C")):
            ttk.Button(quick, text=text, width=10,
                       command=lambda c=cmd: self.send_command(c)).pack(side=tk.LEFT, padx=2)

        # RAW
        raw_frame = ttk.LabelFrame(left, text="RAW,<ch>,<ticks>（按 PCA 计数运动）", padding=6)
        raw_frame.pack(fill=tk.X, pady=(0, 8))

        row1 = ttk.Frame(raw_frame)
        row1.pack(fill=tk.X, pady=2)
        ttk.Label(row1, text="通道 ch:").pack(side=tk.LEFT)
        self.ch_var = tk.StringVar()
        self.ch_combo = ttk.Combobox(row1, textvariable=self.ch_var, width=16, state="readonly")
        self.ch_combo["values"] = [f"{ch} - {CHANNEL_NAMES[ch]}" for ch in sorted(CHANNEL_NAMES)]
        self.ch_combo.current(0)
        self.ch_combo.pack(side=tk.LEFT, padx=6)

        row2 = ttk.Frame(raw_frame)
        row2.pack(fill=tk.X, pady=2)
        ttk.Label(row2, text="ticks:").pack(side=tk.LEFT)
        self.ticks_var = tk.StringVar(value="210")
        ttk.Entry(row2, textvariable=self.ticks_var, width=16).pack(side=tk.LEFT, padx=6)

        ttk.Button(raw_frame, text="发送 RAW", command=self.send_raw).pack(fill=tk.X, pady=(6, 2))
        ranges = "，".join(
            f"CH{ch} {lo}..{hi}" for ch, (lo, hi) in sorted(CHANNEL_TICK_RANGES.items())
        )
        ttk.Label(raw_frame, text="范围: " + ranges, foreground="gray",
                  wraplength=250, justify=tk.LEFT).pack(fill=tk.X)

        # GRIP
        grip_frame = ttk.LabelFrame(left, text="GRIP,<pct>（夹爪 0=闭合 100=张开）", padding=6)
        grip_frame.pack(fill=tk.X, pady=(0, 8))

        grip_row = ttk.Frame(grip_frame)
        grip_row.pack(fill=tk.X)
        self.grip_var = tk.DoubleVar(value=50.0)
        self.grip_scale = ttk.Scale(grip_row, from_=0, to=100, variable=self.grip_var,
                                    orient=tk.HORIZONTAL, length=210,
                                    command=self._on_grip_changed)
        self.grip_scale.pack(side=tk.LEFT)
        self.grip_label = ttk.Label(grip_row, text="50", width=4)
        self.grip_label.pack(side=tk.LEFT, padx=6)
        ttk.Button(grip_frame, text="发送 GRIP", command=self.send_grip).pack(fill=tk.X, pady=(6, 0))

        # 手动命令
        manual_frame = ttk.LabelFrame(left, text="手动命令", padding=6)
        manual_frame.pack(fill=tk.X)
        self.manual_var = tk.StringVar(value="STATUS")
        manual_entry = ttk.Entry(manual_frame, textvariable=self.manual_var)
        manual_entry.pack(fill=tk.X, pady=(0, 4))
        manual_entry.bind("<Return>", lambda _e: self.send_manual())
        ttk.Button(manual_frame, text="发送", command=self.send_manual).pack(fill=tk.X)

        # 日志
        right = ttk.LabelFrame(body, text="收发日志", padding=6)
        right.pack(side=tk.LEFT, fill=tk.BOTH, expand=True)

        bar = ttk.Frame(right)
        bar.pack(side=tk.TOP, fill=tk.X, pady=(0, 4))
        ttk.Button(bar, text="清空", width=8, command=self.clear_log).pack(side=tk.RIGHT)

        self.log_text = scrolledtext.ScrolledText(right, wrap=tk.WORD, state=tk.DISABLED,
                                                  font=("Consolas", 10))
        self.log_text.pack(side=tk.LEFT, fill=tk.BOTH, expand=True)

    # ------------------------------------------------------------------
    # 串口连接
    # ------------------------------------------------------------------

    def refresh_ports(self) -> None:
        """刷新串口下拉框：列出系统可用串口并尽量保留当前选择。"""
        try:
            # 调用 ArmSerialClient.list_ports() 获取系统可用串口列表
            ports = ArmSerialClient.list_ports()
        except ArmSerialError as exc:
            ports = []
            self.append_log(str(exc))

        current = self.port_var.get()
        self.port_combo["values"] = ports
        if current in ports:
            self.port_var.set(current)
        elif ports:
            self.port_var.set(ports[0])
        else:
            self.port_var.set("")

    def toggle_open(self) -> None:
        """“打开/关闭串口”按钮处理：已打开则关闭，否则按所选端口和波特率打开。"""
        try:
            # arm.is_open: 查询 arm_serial.py 里串口是否已打开
            if self.arm.is_open:
                # 关闭串口并停止接收线程
                self.arm.close()
                self.open_btn.config(text="打开串口")
                self.conn_label.config(text="未连接")
                self.append_log("串口已关闭")
                return

            port = self.port_var.get().strip()
            if not port:
                self.append_log("请先选择串口（可点刷新）")
                return
            baud = int(self.baud_var.get())
            # 调用 ArmSerialClient.open() 打开串口(115200 8N1，不触发 ESP32 复位)
            self.arm.open(port, baud)
            self.open_btn.config(text="关闭串口")
            self.conn_label.config(text=f"已连接 {port} @ {baud}")
            self.append_log(f"串口已打开: {port}, {baud}, 8N1")
        except (ArmSerialError, ValueError) as exc:
            self.append_log("串口操作失败: " + str(exc))

    # ------------------------------------------------------------------
    # 发送
    # ------------------------------------------------------------------

    def send_command(self, command: str) -> None:
        """发送一条命令（调用 arm_serial 的 send_line），并在日志区记录 TX 和错误信息。"""
        # 串口是否打开(arm_serial.py 的 is_open 属性)
        if not self.arm.is_open:
            self.append_log("串口未打开，无法发送: " + command)
            return
        try:
            # 调用 ArmSerialClient.send_line()：发送一条命令，自动追加 "\n"
            sent = self.arm.send_line(command)
            self.append_log("TX> " + sent)
        except (ArmSerialError, ValueError) as exc:
            self.append_log("发送失败: " + str(exc))

    def send_raw(self) -> None:
        """发送 RAW,<ch>,<ticks>：读取通道和 ticks，本地校验范围后发送。"""
        ch = self.ch_combo.current()
        try:
            ticks = int(self.ticks_var.get().strip())
        except ValueError:
            self.append_log("ticks 必须是整数")
            return

        lo, hi = CHANNEL_TICK_RANGES[ch]
        if not (lo <= ticks <= hi):
            self.append_log(f"ticks 超出 CH{ch}({CHANNEL_NAMES[ch]}) 范围 {lo}..{hi}")
            return

        self.send_command(f"RAW,{ch},{ticks}")

    def _on_grip_changed(self, _value: str) -> None:
        """GRIP 滑块拖动回调：把当前滑块数值四舍五入后显示在数值标签上。"""
        self.grip_label.config(text=str(int(round(float(self.grip_var.get())))))

    def send_grip(self) -> None:
        """发送 GRIP,<pct>：取当前滑块百分比并发送。"""
        pct = int(round(float(self.grip_var.get())))
        self.grip_label.config(text=str(pct))
        self.send_command(f"GRIP,{pct}")

    def send_manual(self) -> None:
        """发送手动命令输入框中的内容（回车键或“发送”按钮触发）。"""
        cmd = self.manual_var.get().strip()
        if not cmd:
            self.append_log("命令为空")
            return
        self.send_command(cmd)

    # ------------------------------------------------------------------
    # 接收与日志
    # ------------------------------------------------------------------

    def _poll_rx(self) -> None:
        """定时(50ms)从接收队列取出固件返回行并显示到日志区，然后继续调度下一次轮询。"""
        try:
            while True:
                line = self._rx_queue.get_nowait()
                self.append_log("RX< " + line)
        except queue.Empty:
            pass
        self.root.after(50, self._poll_rx)

    def append_log(self, text: str) -> None:
        """向日志文本框追加一条带时间戳(mmm 毫秒)的记录，并自动滚动到底部。"""
        stamp = datetime.now().strftime("%H:%M:%S.%f")[:-3]
        self.log_text.config(state=tk.NORMAL)
        self.log_text.insert(tk.END, f"[{stamp}] {text}\n")
        self.log_text.see(tk.END)
        self.log_text.config(state=tk.DISABLED)

    def clear_log(self) -> None:
        """清空日志文本框内容。"""
        self.log_text.config(state=tk.NORMAL)
        self.log_text.delete("1.0", tk.END)
        self.log_text.config(state=tk.DISABLED)

    def _on_close(self) -> None:
        """窗口关闭回调：释放串口后销毁主窗口。"""
        try:
            # 关闭窗口前调用 arm_serial.py 的 close() 释放串口
            self.arm.close()
        except Exception:
            pass
        self.root.destroy()


def main() -> None:
    """程序入口：创建 Tk 根窗口、实例化界面并进入事件主循环。"""
    root = tk.Tk()
    ArmControlApp(root)
    root.mainloop()


if __name__ == "__main__":
    main()
