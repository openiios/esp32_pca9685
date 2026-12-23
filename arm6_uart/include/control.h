#ifndef CONTROL_H
#define CONTROL_H

#include <Arduino.h>

// ESP32 + PCA9685 六轴机械臂最简控制接口(直接按 PCA 计数控制，不含角度换算)
//
// 通道分配(与 caresp32/src/main.cpp 的六轴固件一致):
//   CH0  gripper  夹爪        210=闭合，80=张开
//   CH1  joint1   腕部滚转
//   CH2  joint2   腕部俯仰
//   CH3  joint3   小臂俯仰
//   CH4  joint4   大臂俯仰
//   CH5  joint5   底座偏航
//
// 计数范围: 默认 80..500(PCA9685 在 50Hz 下的 12 位计数)，
//           通道0(gripper) 上限 250，joint2 为 20..280，joint3 上限 550，joint5 为 80..400

#define ARM_CHANNEL_COUNT 6

// 通道编号
enum ArmChannel {
    ARM_CH_GRIPPER = 0,
    ARM_CH_JOINT1  = 1,
    ARM_CH_JOINT2  = 2,
    ARM_CH_JOINT3  = 3,
    ARM_CH_JOINT4  = 4,
    ARM_CH_JOINT5  = 5
};

// 初始化 I2C(SDA=GPIO8, SCL=GPIO9) 与 PCA9685(0x40, 50Hz)。
// 上电不主动输出 PWM，收到第一条运动指令后对应通道才开始输出。
void armInit();

// 在主循环中周期性调用，推进各通道的插值运动(建议每 20ms 调用一次)
void armUpdate();

// 单通道按 PCA 计数运动，超出该通道范围返回 false
bool armSetTicks(uint8_t ch, int ticks);

// 夹爪开合：0 = 闭合(210)，100 = 张开(80)
bool armSetGripPercent(int percent);

// 所有通道回到参考姿态
bool armMoveHome();

// 是否有通道正在运动
bool armIsMoving();

// 探测 PCA9685 是否在 I2C 总线上应答(true = 在线)
bool armPca9685Present();

// I2C 诊断：打印 SDA/SCL 空闲电平并扫描总线上的设备
void armScanI2C();

// 当前输出计数(0 表示该通道尚未初始化)
int armGetTicks(uint8_t ch);

// 通道名称，如 "joint5"
const char* armChannelLabel(uint8_t ch);

#endif // CONTROL_H
