#include <Wire.h>
#include <Adafruit_PWMServoDriver.h>
#include <math.h>
#include <stdlib.h>

// =====================================
// 1. PCA9685 配置
// =====================================

#define SDA_PIN 21
#define SCL_PIN 20

#define PCA9685_ADDR 0x40
#define SERVO_FREQ 50

Adafruit_PWMServoDriver pwm =
    Adafruit_PWMServoDriver(PCA9685_ADDR);

// =====================================
// 2. 舵机通道分配
// =====================================

// CH0: 左前腿
// CH1: 右前腿
// CH2: 左后腿
// CH3: 右后腿

const int SERVO_CHANNEL[4] = {
    0, 1, 2, 3
};

// 每个舵机的中立角度
const float SERVO_NEUTRAL[4] = {
    90, 90, 90, 90
};

// 舵机机械安装方向
// 如果某条腿动作方向相反，修改对应的 1 或 -1
const int SERVO_DIR[4] = {
    1, -1, 1, -1
};

// =====================================
// 3. 步态参数
// =====================================

const float SERVO_AMPLITUDE = 25.0;

const unsigned long GAIT_CYCLE_MS = 800;

const unsigned long UPDATE_INTERVAL = 20;

// 每个完整步态周期的估算前进距离
// 必须通过实际测试标定
const float STRIDE_PER_CYCLE_M = 0.10;

// 舵机脉冲范围：需要根据实际舵机校准
const int SERVO_MIN = 150;
const int SERVO_MAX = 600;

// 对角步态相位
const float PHASE_OFFSET[4] = {
    0.0,
    PI,
    PI,
    0.0
};

// =====================================
// 4. 运动状态
// =====================================

bool isMoving = false;

unsigned long lastUpdate = 0;
unsigned long startTime = 0;

uint32_t currentCommandId = 0;

int travelDirection = 1;

unsigned long totalCycles = 0;
unsigned long totalDuration = 0;

// =====================================
// 5. 舵机控制函数
// =====================================

void setServo(int channel, float degree) {

    degree = constrain(degree, 0.0, 180.0);

    int pulse = map(
        (int)degree,
        0,
        180,
        SERVO_MIN,
        SERVO_MAX
    );

    pwm.setPWM(
        channel,
        0,
        pulse
    );
}

// =====================================
// 6. 所有舵机回到中立位置
// =====================================

void neutralPosition() {

    for (int i = 0; i < 4; i++) {

        setServo(
            SERVO_CHANNEL[i],
            SERVO_NEUTRAL[i]
        );
    }
}

// =====================================
// 7. 初始化
// =====================================

void setup() {

    Serial.begin(115200);

    Serial.setTimeout(20);

    Wire.begin(SDA_PIN, SCL_PIN);

    pwm.begin();

    pwm.setPWMFreq(SERVO_FREQ);

    delay(100);

    neutralPosition();

    Serial.println("ESP32_READY");
}

// =====================================
// 8. 开始运动
// =====================================

void startMotion(
    uint32_t commandId,
    String direction,
    float distance
) {

    if (isMoving) {

        Serial.print("ERR,");
        Serial.print(commandId);
        Serial.println(",BUSY");

        return;
    }

    if (distance <= 0 || distance > 5) {

        Serial.print("ERR,");
        Serial.print(commandId);
        Serial.println(",DISTANCE");

        return;
    }

    if (direction != "front" &&
        direction != "back") {

        Serial.print("ERR,");
        Serial.print(commandId);
        Serial.println(",DIRECTION");

        return;
    }

    currentCommandId = commandId;

    // 前进：相位正向
    // 后退：相位反向
    travelDirection =
        (direction == "front") ? 1 : -1;

    // 计算步态周期数
    totalCycles = (unsigned long)ceil(
        distance / STRIDE_PER_CYCLE_M
    );

    totalDuration =
        totalCycles * GAIT_CYCLE_MS;

    startTime = millis();

    lastUpdate = 0;

    isMoving = true;

    Serial.print("ACK,");
    Serial.println(currentCommandId);
}

// =====================================
// 9. 执行步态
// =====================================

void updateGait() {

    if (!isMoving) {
        return;
    }

    unsigned long now = millis();

    if (now - lastUpdate < UPDATE_INTERVAL) {
        return;
    }

    lastUpdate = now;

    unsigned long elapsed = now - startTime;

    // 判断运动是否结束
    if (elapsed >= totalDuration) {

        neutralPosition();

        isMoving = false;

        Serial.print("DONE,");
        Serial.println(currentCommandId);

        return;
    }

    // 当前步态相位
    float phase =
        2.0 * PI *
        ((float)(elapsed % GAIT_CYCLE_MS) /
        GAIT_CYCLE_MS);

    // 四个舵机分别计算角度
    for (int i = 0; i < 4; i++) {

        float angle =
            SERVO_NEUTRAL[i] +
            SERVO_DIR[i] *
            SERVO_AMPLITUDE *
            sin(
                travelDirection * phase +
                PHASE_OFFSET[i]
            );

        setServo(
            SERVO_CHANNEL[i],
            angle
        );
    }
}

// =====================================
// 10. 解析串口指令
// =====================================

void processCommand(String data) {

    data.trim();

    // STOP,id
    if (data.startsWith("STOP,")) {

        uint32_t id = strtoul(
            data.substring(5).c_str(),
            nullptr,
            10
        );

        isMoving = false;

        neutralPosition();

        Serial.print("STOPPED,");
        Serial.println(id);

        return;
    }

    // MOVE,id,direction,distance
    if (!data.startsWith("MOVE,")) {

        Serial.println("ERR,0,FORMAT");

        return;
    }

    int comma1 = data.indexOf(',');

    int comma2 = data.indexOf(',', comma1 + 1);

    int comma3 = data.indexOf(',', comma2 + 1);

    if (comma1 < 0 || comma2 < 0 || comma3 < 0) {

        Serial.println("ERR,0,FORMAT");

        return;
    }

    uint32_t id = strtoul(
        data.substring(
            comma1 + 1,
            comma2
        ).c_str(),
        nullptr,
        10
    );

    String direction = data.substring(
        comma2 + 1,
        comma3
    );

    String distanceText = data.substring(
        comma3 + 1
    );

    char* endPtr = nullptr;

    float distance = strtof(
        distanceText.c_str(),
        &endPtr
    );

    if (endPtr == distanceText.c_str() ||
        *endPtr != '\0' ||
        !isfinite(distance)) {

        Serial.print("ERR,");
        Serial.print(id);
        Serial.println(",DISTANCE");

        return;
    }

    startMotion(
        id,
        direction,
        distance
    );
}

// =====================================
// 11. 主循环
// =====================================

void loop() {

    // 接收串口命令
    if (Serial.available()) {

        String data = Serial.readStringUntil('\n');

        processCommand(data);
    }

    // 持续更新步态
    updateGait();
}