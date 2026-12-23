#include <Arduino.h>
#include <stdlib.h>
#include <string.h>

#include "control.h"

// =====================================
// ESP32 六轴机械臂最简控制
//
// 串口(115200，一行一条，以 \n 结束)：
//   HOME                 所有关节回到参考姿态
//   RAW,<ch>,<ticks>     单关节按 PCA 计数(80..500)运动，如 RAW,5,210
//                        ch: 0=夹爪 1=joint1 2=joint2 3=joint3 4=joint4 5=joint5
//   GRIP,<pct>           夹爪 0=闭合 100=张开
//   STATUS               打印各通道当前计数
// =====================================

static char lineBuf[64];
static size_t lineLen = 0;
static bool lineOverflow = false;

static void printStatus() {
    Serial.print("STATUS");
    for (uint8_t ch = 0; ch < ARM_CHANNEL_COUNT; ch++) {
        Serial.printf(" %s=%d", armChannelLabel(ch), armGetTicks(ch));
    }
    Serial.printf(" pca=%s %s\n",
                  armPca9685Present() ? "OK" : "NOT_FOUND",
                  armIsMoving() ? "moving" : "idle");
}

static void handleLine(char* line) {
    // 去掉首尾空白
    while (*line == ' ' || *line == '\t') line++;
    size_t n = strlen(line);
    while (n > 0 && (line[n - 1] == ' ' || line[n - 1] == '\t')) {
        line[--n] = '\0';
    }
    if (*line == '\0') return;

    if (strcmp(line, "HOME") == 0) {
        Serial.println(armMoveHome() ? "OK,HOME" : "ERR,LIMIT");
        return;
    }

    if (strcmp(line, "STATUS") == 0) {
        printStatus();
        return;
    }

    if (strcmp(line, "I2C") == 0) {
        armScanI2C();
        return;
    }

    unsigned int ch = 0;
    int ticks = 0;
    if (sscanf(line, "RAW,%u,%d", &ch, &ticks) == 2) {
        if (ch >= ARM_CHANNEL_COUNT) {
            Serial.println("ERR,CHANNEL");
        } else {
            Serial.println(armSetTicks((uint8_t)ch, ticks) ? "OK,RAW"
                                                           : "ERR,LIMIT");
        }
        return;
    }

    int pct = 0;
    if (sscanf(line, "GRIP,%d", &pct) == 1) {
        Serial.println(armSetGripPercent(pct) ? "OK,GRIP" : "ERR,LIMIT");
        return;
    }

    Serial.println("ERR,FORMAT");
}

void setup() {
    Serial.begin(115200);
    delay(300);

    armInit();

    Serial.println();
    Serial.println("=== 6-DOF arm control ===");
    Serial.println("Commands: HOME | RAW,<ch>,<ticks> | GRIP,<pct> | STATUS | I2C");
    Serial.println("ch: 0=gripper 1=joint1 2=joint2 3=joint3 4=joint4 5=joint5");
    Serial.println("ESP32_READY");
}

void loop() {
    // 接收串口命令
    while (Serial.available() > 0) {
        char c = (char)Serial.read();

        if (c == '\r') continue;

        if (c == '\n') {
            if (lineOverflow) {
                Serial.println("ERR,LONG");
            } else {
                lineBuf[lineLen] = '\0';
                if (lineLen > 0) handleLine(lineBuf);
            }
            lineLen = 0;
            lineOverflow = false;
        } else if (lineLen < sizeof(lineBuf) - 1) {
            lineBuf[lineLen++] = c;
        } else {
            lineOverflow = true;
        }
    }

    // 推进插值运动(每 20ms 一次)
    static unsigned long lastUpdate = 0;
    unsigned long now = millis();
    if (now - lastUpdate >= 20) {
        lastUpdate = now;
        armUpdate();
    }
}
