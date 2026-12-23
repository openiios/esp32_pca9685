pio device monitor --echo


pca=OK 说明 I2C 已经通了，PCA9685 能正常通信了。

ERR,FORMAT 是发送了程序不认识的指令（可能格式不对或有拼写问题）。全 0 的 STATUS 是正常的，因为程序按原固件设计，上电后要先收到第一条运动指令才会输出 PWM。

现在发送：


HOME
应该返回 OK,HOME，六个舵机开始动（第一条指令是直接到位，没有缓动，发出前确认机械臂周围没障碍物）。然后再发 STATUS，应该看到：


STATUS gripper=200 joint1=214 joint2=172 joint3=500 joint4=80 joint5=210 pca=OK idle
如果舵机动了，就说明整个控制链路跑通了；之后可以用 ANGLE,<通道>,<角度> 单独控制关节，比如 ANGLE,5,10。

CH5
RAW,5,350
RAW,5,400
RAW,5,80

GRIP,0
GRIP,50
GRIP,100
GRIP,101 err


CH4
RAW,5,350
RAW,5,400
RAW,5,80
RAW,5,

5 80~400 ticks
4 80~350 ticks 两头相反方向水平位置
3 80~



0 0~100度