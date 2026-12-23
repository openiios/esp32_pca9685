#include "control.h"

#include <Wire.h>
#include <Adafruit_PWMServoDriver.h>
#include <math.h>
#include <stdlib.h>

// =====================================
// 1. PCA9685 配置
// =====================================

namespace {

// 实测板子 I2C 接在 GPIO8(SDA)/GPIO9(SCL),PCA9685 应答地址 0x40(另有 0x70 全呼叫地址)
const int SDA_PIN = 8;
const int SCL_PIN = 9;

const uint8_t PCA9685_ADDR = 0x40;
const float SERVO_FREQ = 50;

Adafruit_PWMServoDriver pwm(PCA9685_ADDR);

// PCA 计数有效范围(与主机协议一致)
const int MIN_TICKS = 80;
const int MAX_TICKS = 500;

// 每通道有效计数范围(默认 80..500，joint0 上限 250，joint2 为 20..280，joint3 上限 550，joint5 为 80..400)
const int CHANNEL_MIN_TICKS[ARM_CHANNEL_COUNT] = {
    MIN_TICKS, MIN_TICKS, 20, MIN_TICKS, MIN_TICKS, 80
};
const int CHANNEL_MAX_TICKS[ARM_CHANNEL_COUNT] = {
    250, MAX_TICKS, 280, 550, MAX_TICKS, 400
};

// 参考姿态(HOME)计数，顺序 CH0–CH5
const int REFERENCE_TICKS[ARM_CHANNEL_COUNT] = {
    200, 214, 172, 500, 80, 210
};

// 夹爪 GRIP 指令端点
const int GRIPPER_CLOSED_TICKS = 210;
const int GRIPPER_OPEN_TICKS = 80;

// 插值速度：约 400 计数/秒；全行程 420 计数约 1.05s
const float INTERP_SPEED_TICKS_PER_SEC = 400.0f;

const char* const CHANNEL_LABEL[ARM_CHANNEL_COUNT] = {
    "gripper", "joint1", "joint2", "joint3", "joint4", "joint5"
};

// =====================================
// 2. 通道状态
// =====================================

struct ChannelState {
    int output;               // 当前已写入 PCA9685 的计数；0 = 未初始化
    int target;               // 目标计数
    int start;                // 本次插值起点
    unsigned long startMs;    // 本次插值开始时间
    unsigned long durationMs; // 本次插值时长
    bool moving;              // 是否正在插值
};

ChannelState channels[ARM_CHANNEL_COUNT];

bool armReady = false;
bool pcaConfigured = false;   // PCA9685 是否已完成唤醒与 50Hz 配置

// =====================================
// 3. 范围检查与插值运动
// =====================================

bool ticksInRange(int ch, int ticks) {
    return ticks >= CHANNEL_MIN_TICKS[ch] && ticks <= CHANNEL_MAX_TICKS[ch];
}

void applyPwm(int ch) {
    pwm.setPWM(ch, 0, channels[ch].output);
}

// 探测 PCA9685 是否在 I2C 总线上应答
bool pca9685Probe() {
    Wire.beginTransmission(PCA9685_ADDR);
    return Wire.endTransmission() == 0;
}

// 配置 PCA9685(唤醒 + 50Hz)，并把已初始化通道的当前输出重新写一遍
void configurePca9685() {
    pwm.begin();
    pwm.setPWMFreq(SERVO_FREQ);
    pcaConfigured = true;

    for (int ch = 0; ch < ARM_CHANNEL_COUNT; ch++) {
        if (channels[ch].output != 0) applyPwm(ch);
    }
}

// PCA9685 上电可能晚于 ESP32：未配置时反复探测，一旦在线就补做初始化
void ensurePca9685() {
    if (pcaConfigured) return;
    if (!pca9685Probe()) return;

    configurePca9685();
    Serial.printf("PCA9685 @0x%02X: configured (SDA=GPIO%d, SCL=GPIO%d)\n",
                  PCA9685_ADDR, SDA_PIN, SCL_PIN);
}

void setTarget(int ch, int ticks, unsigned long now) {
    ChannelState& c = channels[ch];

    c.target = ticks;

    // 该通道尚未初始化：直接输出目标(不从未知位置插值)
    if (c.output == 0) {
        c.output = ticks;
        c.start = ticks;
        c.durationMs = 0;
        c.moving = false;
        applyPwm(ch);
        return;
    }

    if (ticks == c.output) {
        c.moving = false;
        c.durationMs = 0;
        return;
    }

    c.start = c.output;
    c.startMs = now;

    float ms = fabsf((float)(ticks - c.output)) * 1000.0f /
               INTERP_SPEED_TICKS_PER_SEC;

    c.durationMs = (ms < 1.0f) ? 1 : (unsigned long)(ms + 0.5f);
    c.moving = true;
}

bool anyMoving() {
    for (int ch = 0; ch < ARM_CHANNEL_COUNT; ch++) {
        if (channels[ch].moving) return true;
    }
    return false;
}

void updateChannels(unsigned long now) {
    for (int ch = 0; ch < ARM_CHANNEL_COUNT; ch++) {
        ChannelState& c = channels[ch];

        if (!c.moving) continue;

        unsigned long elapsed = now - c.startMs;
        int next;

        if (elapsed >= c.durationMs) {
            next = c.target;
            c.moving = false;
        } else {
            float t = (float)elapsed / (float)c.durationMs;
            next = c.start + (int)lroundf((c.target - c.start) * t);
        }

        if (next != c.output) {
            c.output = next;
            applyPwm(ch);
        }
    }
}

} // namespace

// =====================================
// 4. 对外接口
// =====================================

void armInit() {
    Wire.begin(SDA_PIN, SCL_PIN);

    for (int ch = 0; ch < ARM_CHANNEL_COUNT; ch++) {
        channels[ch].output = 0;
        channels[ch].target = 0;
        channels[ch].start = 0;
        channels[ch].startMs = 0;
        channels[ch].durationMs = 0;
        channels[ch].moving = false;
    }

    pcaConfigured = false;
    armReady = true;

    // 启动时探测一次 PCA9685；若未上电，主循环会继续重试
    bool present = pca9685Probe();
    Serial.printf("PCA9685 @0x%02X: %s (SDA=GPIO%d, SCL=GPIO%d)\n",
                  PCA9685_ADDR, present ? "OK" : "NOT FOUND, will retry",
                  SDA_PIN, SCL_PIN);

    if (present) configurePca9685();
}

void armUpdate() {
    if (!armReady) return;
    ensurePca9685();
    updateChannels(millis());
}

bool armSetTicks(uint8_t ch, int ticks) {
    if (!armReady || ch >= ARM_CHANNEL_COUNT) return false;
    if (!ticksInRange((int)ch, ticks)) return false;

    setTarget((int)ch, ticks, millis());
    return true;
}

bool armSetGripPercent(int percent) {
    if (!armReady || percent < 0 || percent > 100) return false;

    int ticks = (int)lroundf(
        GRIPPER_CLOSED_TICKS +
        (GRIPPER_OPEN_TICKS - GRIPPER_CLOSED_TICKS) * (float)percent / 100.0f
    );

    if (!ticksInRange(ARM_CH_GRIPPER, ticks)) return false;

    setTarget(ARM_CH_GRIPPER, ticks, millis());
    return true;
}

bool armMoveHome() {
    if (!armReady) return false;

    // 参考姿态必须落在有效计数范围内，先整组校验
    for (int ch = 0; ch < ARM_CHANNEL_COUNT; ch++) {
        if (!ticksInRange(ch, REFERENCE_TICKS[ch])) {
            Serial.printf("HOME limit: ch=%d (%s) ref=%d range=%d..%d\n",
                          ch, CHANNEL_LABEL[ch], REFERENCE_TICKS[ch],
                          CHANNEL_MIN_TICKS[ch], CHANNEL_MAX_TICKS[ch]);
            return false;
        }
    }

    unsigned long now = millis();
    for (int ch = 0; ch < ARM_CHANNEL_COUNT; ch++) {
        setTarget(ch, REFERENCE_TICKS[ch], now);
    }
    return true;
}

bool armIsMoving() {
    return anyMoving();
}

bool armPca9685Present() {
    if (!armReady) return false;
    return pca9685Probe();
}

void armScanI2C() {
    if (!armReady) {
        Serial.println("ERR,NOT_INIT");
        return;
    }

    // 候选 SDA/SCL 引脚对：先查当前配置，再查常见接法，方便发现接错脚
    static const uint8_t PAIRS[][2] = {
        { SDA_PIN, SCL_PIN },
        { SCL_PIN, SDA_PIN },   // SDA/SCL 接反
        { 8, 9 },   { 9, 8 },   // ESP32-S3 Arduino 默认 I2C
        { 4, 5 },   { 5, 4 },
        { 1, 2 },   { 2, 1 },
        { 6, 7 },   { 7, 6 },
        { 10, 11 }, { 11, 10 },
        { 17, 18 }, { 18, 17 },
        { 41, 42 }, { 42, 41 },
        { 39, 40 }, { 40, 39 },
    };

    int found = 0;

    for (size_t p = 0; p < sizeof(PAIRS) / sizeof(PAIRS[0]); p++) {
        int sda = PAIRS[p][0];
        int scl = PAIRS[p][1];

        Wire.end();
        pinMode(sda, INPUT_PULLUP);
        pinMode(scl, INPUT_PULLUP);
        delay(2);
        int sdaIdle = digitalRead(sda);
        int sclIdle = digitalRead(scl);

        Wire.begin(sda, scl);
        Wire.setClock(100000);

        if (p == 0) {
            Serial.printf("I2C idle: SDA=GPIO%d=%d SCL=GPIO%d=%d\n",
                          sda, sdaIdle, scl, sclIdle);
        }

        for (uint8_t addr = 0x08; addr < 0x78; addr++) {
            Wire.beginTransmission(addr);
            if (Wire.endTransmission() == 0) {
                Serial.printf("  found 0x%02X on SDA=GPIO%d SCL=GPIO%d (idle %d/%d)\n",
                              addr, sda, scl, sdaIdle, sclIdle);
                found++;
            }
        }
    }

    if (found == 0) {
        Serial.println("I2C scan: no device on any tested pin pair");
    } else {
        Serial.printf("I2C scan done: %d device(s)\n", found);
    }

    // 恢复默认引脚
    Wire.end();
    Wire.begin(SDA_PIN, SCL_PIN);
    Wire.setClock(100000);
}

int armGetTicks(uint8_t ch) {
    if (ch >= ARM_CHANNEL_COUNT) return 0;
    return channels[ch].output;
}

const char* armChannelLabel(uint8_t ch) {
    if (ch >= ARM_CHANNEL_COUNT) return "?";
    return CHANNEL_LABEL[ch];
}
