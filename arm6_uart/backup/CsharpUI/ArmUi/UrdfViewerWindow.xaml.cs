using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace ArmUi;

/// <summary>
/// 独立窗口：解析并显示 URDF 模型（内置 WPF 3D），左侧可拖动旋转/滚轮缩放，
/// 右侧用滑块调整各旋转关节角度。
/// </summary>
public partial class UrdfViewerWindow : Window
{
    private UrdfModel? _model;
    private readonly Model3DGroup _rootGroup = new();
    private readonly Dictionary<UrdfVisual, GeometryModel3D> _visualModels = new();
    private readonly Dictionary<string, double> _jointAngles = new();   // 弧度
    private readonly List<Slider> _sliders = new();
    private string _urdfPath = "";

    // 串口同步(URDF 关节角度 -> PCA 计数 -> RAW,<ch>,<ticks>)
    private readonly SerialPortService? _serial;
    private readonly DispatcherTimer _syncTimer;
    private readonly HashSet<int> _dirtyChannels = new();
    private readonly Dictionary<int, int> _latestTicks = new();

    private sealed class JointSyncMap
    {
        public string JointName = "";
        public int Channel;
        public double ZeroTick;      // 0° 对应的 PCA 计数
        public int Dir;              // +1/-1：URDF 角度增大时计数增大/减小
        public double TicksPerDeg;   // 每度对应的计数
        public int MinTick;          // 固件允许范围(用于限幅)
        public int MaxTick;
    }

    // URDF 关节名 -> 机械臂通道/换算参数（沿用原 CAL 标定表，未实测）
    private static readonly JointSyncMap[] JointMaps =
    {
        new() { JointName = "joint5", Channel = 5, ZeroTick = 210, Dir = +1, TicksPerDeg = 2.3333, MinTick = 80, MaxTick = 400 },
        new() { JointName = "joint4", Channel = 4, ZeroTick = 80,  Dir = +1, TicksPerDeg = 1.5556, MinTick = 80, MaxTick = 500 },
        new() { JointName = "joint3", Channel = 3, ZeroTick = 500, Dir = +1, TicksPerDeg = 2.3333, MinTick = 80, MaxTick = 550 },
        new() { JointName = "joint2", Channel = 2, ZeroTick = 172, Dir = -1, TicksPerDeg = 2.3333, MinTick = 20, MaxTick = 280 },
        new() { JointName = "joint1", Channel = 1, ZeroTick = 214, Dir = +1, TicksPerDeg = 2.3333, MinTick = 80, MaxTick = 500 },
        new() { JointName = "r_joint", Channel = 0, ZeroTick = 210, Dir = -1, TicksPerDeg = 8.7257, MinTick = 80, MaxTick = 250 },
    };

    // 相机(球坐标)：目标点、偏航、俯仰、距离
    private readonly Point3D _target = new(0.05, 0.14, 0);
    private double _yawDeg = 35;
    private double _pitchDeg = 20;
    private double _distance = 0.65;
    private Point _lastMouse;
    private bool _dragging;

    public UrdfViewerWindow(string? urdfPath = null, SerialPortService? serial = null)
    {
        InitializeComponent();

        _serial = serial;
        _syncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        _syncTimer.Tick += SyncTimer_Tick;
        _syncTimer.Start();

        Viewport.Children.Add(new ModelVisual3D { Content = _rootGroup });
        UpdateCamera();

        Loaded += (_, _) =>
        {
            string path = string.IsNullOrWhiteSpace(urdfPath) ? FindDefaultUrdf() : urdfPath!;
            LoadUrdf(path);
        };

        Closed += (_, _) => _syncTimer.Stop();
    }

    /// <summary>查找默认 URDF 文件位置</summary>
    public static string FindDefaultUrdf()
    {
        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "urdf", "arm_preview.urdf"),
            Path.Combine(Environment.CurrentDirectory, "urdf", "arm_preview.urdf"),
            Path.Combine(Environment.CurrentDirectory, "backup", "CsharpUI", "ArmUi", "urdf", "arm_preview.urdf"),
        };

        foreach (string c in candidates)
        {
            if (File.Exists(c)) return c;
        }
        return candidates[0];
    }

    // ==================== 加载与构建 ====================

    private void LoadUrdf(string path)
    {
        _urdfPath = path;
        try
        {
            if (!File.Exists(path))
            {
                StatusText.Text = "未找到 URDF 文件:\n" + path;
                return;
            }

            _model = UrdfModel.Load(path);
            BuildScene();
            BuildJointPanel();
            StatusText.Text = $"已加载: {Path.GetFileName(path)}\n{path}";
        }
        catch (Exception ex)
        {
            StatusText.Text = "URDF 加载失败: " + ex.Message;
        }
    }

    private void BuildScene()
    {
        _rootGroup.Children.Clear();
        _visualModels.Clear();
        _jointAngles.Clear();
        _sliders.Clear();

        if (_model == null) return;

        foreach (var kv in _model.Links)
        {
            foreach (UrdfVisual vis in kv.Value)
            {
                Material mat = MakeMaterial(vis.Color);
                var gm = new GeometryModel3D(UrdfMeshBuilder.Build(vis), mat)
                {
                    BackMaterial = mat
                };
                _visualModels[vis] = gm;
                _rootGroup.Children.Add(gm);
            }
        }

        AddAxes();

        foreach (UrdfJoint j in _model.Joints)
        {
            if (j.IsRevolute && j.MimicJoint == null)
                _jointAngles[j.Name] = 0;
        }

        UpdateTransforms();
    }

    private static Material MakeMaterial(Color color)
    {
        var group = new MaterialGroup();
        group.Children.Add(new DiffuseMaterial(new SolidColorBrush(color)));
        group.Children.Add(new SpecularMaterial(
            new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), 25));
        return group;
    }

    /// <summary>绘制坐标轴：X 红、Y(URDF Z 向上) 蓝、Z 绿（WPF 坐标）</summary>
    private void AddAxes()
    {
        AddAxisBox(new Size3D(0.10, 0.0015, 0.0015), Mat4.Translation(0.05, 0, 0), Colors.Red);
        AddAxisBox(new Size3D(0.0015, 0.10, 0.0015), Mat4.Translation(0, 0.05, 0), Colors.Blue);
        AddAxisBox(new Size3D(0.0015, 0.0015, 0.10), Mat4.Translation(0, 0, 0.05), Colors.Green);
    }

    private void AddAxisBox(Size3D size, Mat4 transform, Color color)
    {
        var visual = new UrdfVisual
        {
            Kind = UrdfGeometryKind.Box,
            Size = new[] { size.X, size.Y, size.Z }
        };
        var mat = new DiffuseMaterial(new SolidColorBrush(color));
        var gm = new GeometryModel3D(UrdfMeshBuilder.Build(visual), mat)
        {
            BackMaterial = mat,
            Transform = new MatrixTransform3D(transform.ToMatrix3D())
        };
        _rootGroup.Children.Add(gm);
    }

    private void BuildJointPanel()
    {
        JointPanel.Children.Clear();
        _sliders.Clear();
        if (_model == null) return;

        foreach (UrdfJoint j in _model.Joints)
        {
            if (!j.IsRevolute || j.MimicJoint != null) continue;

            double loDeg = j.Type == "continuous" ? -180 : j.Lower * 180.0 / Math.PI;
            double hiDeg = j.Type == "continuous" ? 180 : j.Upper * 180.0 / Math.PI;

            var label = new TextBlock
            {
                Text = FormatJointLabel(j.Name, 0, loDeg, hiDeg),
                Margin = new Thickness(0, 8, 0, 0)
            };

            var slider = new Slider
            {
                Minimum = loDeg,
                Maximum = hiDeg,
                Value = 0,
                SmallChange = 0.5,
                LargeChange = 5,
                TickFrequency = 0.5,
                Margin = new Thickness(0, 2, 0, 0)
            };

            slider.ValueChanged += (_, e) =>
            {
                double deg = e.NewValue;
                _jointAngles[j.Name] = deg * Math.PI / 180.0;
                label.Text = FormatJointLabel(j.Name, deg, loDeg, hiDeg);
                UpdateTransforms();
                QueueJointSync(j.Name, deg);
            };

            JointPanel.Children.Add(label);
            JointPanel.Children.Add(slider);
            _sliders.Add(slider);
        }
    }

    private static string FormatJointLabel(string name, double deg, double lo, double hi)
    {
        return $"{name}: {deg:F1}°  [{lo:F1}..{hi:F1}]";
    }

    // ==================== 串口同步 ====================

    private static JointSyncMap? FindSyncMap(string jointName)
    {
        foreach (JointSyncMap m in JointMaps)
        {
            if (m.JointName == jointName) return m;
        }
        return null;
    }

    /// <summary>滑块变化：换算为 tick 并记入待发送队列（由定时器节流发送）</summary>
    private void QueueJointSync(string jointName, double deg)
    {
        JointSyncMap? map = FindSyncMap(jointName);
        if (map == null) return;

        double raw = map.ZeroTick + map.Dir * deg * map.TicksPerDeg;
        int tick = (int)Math.Round(raw);
        tick = Math.Clamp(tick, map.MinTick, map.MaxTick);

        if (_latestTicks.TryGetValue(map.Channel, out int last) && last == tick)
            return;

        _latestTicks[map.Channel] = tick;
        _dirtyChannels.Add(map.Channel);
    }

    /// <summary>每 60ms 发送一次积压的通道目标，避免拖动滑块时刷爆串口</summary>
    private void SyncTimer_Tick(object? sender, EventArgs e)
    {
        if (_dirtyChannels.Count == 0) return;

        if (SyncCheckBox.IsChecked != true)
        {
            _dirtyChannels.Clear();
            SyncStatusText.Text = "已关闭同步";
            return;
        }

        if (_serial is null || !_serial.IsOpen)
        {
            _dirtyChannels.Clear();
            SyncStatusText.Text = "串口未打开，不同步（在主窗口打开串口后重试）";
            return;
        }

        foreach (int ch in _dirtyChannels.ToList())
        {
            if (!_latestTicks.TryGetValue(ch, out int tick)) continue;

            try
            {
                string cmd = $"RAW,{ch},{tick}";
                _serial.SendLine(cmd);
                SyncStatusText.Text = "已同步: " + cmd;
            }
            catch (Exception ex)
            {
                SyncStatusText.Text = "发送失败: " + ex.Message;
            }
        }

        _dirtyChannels.Clear();
    }

    private void SyncCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (SyncStatusText == null) return;
        if (SyncCheckBox.IsChecked == true)
        {
            SyncStatusText.Text = _serial is { IsOpen: true }
                ? "同步已开启"
                : "串口未打开，不同步（在主窗口打开串口后重试）";
        }
        else
        {
            _dirtyChannels.Clear();
            SyncStatusText.Text = "已关闭同步";
        }
    }

    // ==================== 正向运动学 ====================

    private void UpdateTransforms()
    {
        if (_model == null) return;

        // URDF 是 Z 向上，WPF 视图按 Y 向上显示：整体绕 X 轴转 -90°
        Mat4 baseMat = Mat4.RotX(-Math.PI / 2.0);
        var matrices = new Dictionary<UrdfVisual, Mat4>();
        ComputeLink(_model.RootLink, baseMat, matrices);

        foreach (var kv in _visualModels)
        {
            if (matrices.TryGetValue(kv.Key, out Mat4 m))
                kv.Value.Transform = new MatrixTransform3D(m.ToMatrix3D());
        }
    }

    private void ComputeLink(string linkName, Mat4 parentWorld, Dictionary<UrdfVisual, Mat4> result)
    {
        if (_model == null) return;
        if (!_model.Links.TryGetValue(linkName, out var visuals)) return;

        foreach (UrdfVisual vis in visuals)
        {
            result[vis] = parentWorld
                        * Mat4.Translation(vis.Xyz)
                        * Mat4.Rpy(vis.Rpy);
        }

        if (!_model.JointsByParent.TryGetValue(linkName, out var joints)) return;

        foreach (UrdfJoint j in joints)
        {
            Mat4 local = Mat4.Translation(j.Xyz) * Mat4.Rpy(j.Rpy);

            if (j.IsRevolute)
            {
                double angle = 0;
                if (j.MimicJoint != null)
                {
                    double mimicAngle = _jointAngles.TryGetValue(j.MimicJoint, out double a) ? a : 0;
                    angle = mimicAngle * j.MimicMultiplier + j.MimicOffset;
                }
                else
                {
                    _jointAngles.TryGetValue(j.Name, out angle);
                }
                local *= Mat4.AxisAngle(j.Axis, angle);
            }

            ComputeLink(j.Child, parentWorld * local, result);
        }
    }

    // ==================== 相机交互 ====================

    private void UpdateCamera()
    {
        double yaw = _yawDeg * Math.PI / 180.0;
        double pitch = _pitchDeg * Math.PI / 180.0;

        var dir = new Vector3D(Math.Sin(yaw) * Math.Cos(pitch),
                               Math.Sin(pitch),
                               Math.Cos(yaw) * Math.Cos(pitch));

        Camera.Position = _target + dir * _distance;
        Camera.LookDirection = _target - Camera.Position;
        Camera.UpDirection = new Vector3D(0, 1, 0);
    }

    private void Viewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragging = true;
        _lastMouse = e.GetPosition(ViewportBorder);
        ViewportBorder.CaptureMouse();
    }

    private void Viewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragging = false;
        ViewportBorder.ReleaseMouseCapture();
    }

    private void Viewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;

        Point p = e.GetPosition(ViewportBorder);
        double dx = p.X - _lastMouse.X;
        double dy = p.Y - _lastMouse.Y;
        _lastMouse = p;

        _yawDeg -= dx * 0.4;
        _pitchDeg = Math.Clamp(_pitchDeg + dy * 0.4, -85, 85);
        UpdateCamera();
    }

    private void Viewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        Zoom(e.Delta > 0 ? 0.9 : 1.1);
        e.Handled = true;
    }

    private void Zoom(double factor)
    {
        _distance = Math.Clamp(_distance * factor, 0.12, 3.0);
        UpdateCamera();
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Zoom(0.85);

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Zoom(1.0 / 0.85);

    // ==================== 按钮 ====================

    private void ResetPose_Click(object sender, RoutedEventArgs e)
    {
        foreach (Slider s in _sliders)
            s.Value = 0;
    }

    private void ResetView_Click(object sender, RoutedEventArgs e)
    {
        _yawDeg = 35;
        _pitchDeg = 20;
        _distance = 0.65;
        UpdateCamera();
    }

    private void LoadUrdf_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择 URDF 文件",
            Filter = "URDF 文件 (*.urdf)|*.urdf|所有文件 (*.*)|*.*",
            InitialDirectory = File.Exists(_urdfPath) ? Path.GetDirectoryName(_urdfPath) ?? "" : ""
        };

        if (dialog.ShowDialog(this) == true)
            LoadUrdf(dialog.FileName);
    }
}
