using System.Windows;
using System.Windows.Controls;

namespace ArmUi;

public partial class MainWindow : Window
{
    private readonly SerialPortService _serial = new();
    private UrdfViewerWindow? _urdfWindow;

    public MainWindow()
    {
        InitializeComponent();

        _serial.LineReceived += OnLineReceived;
        Loaded += (_, _) => RefreshPorts();
        Closing += (_, _) => _serial.Dispose();
    }

    // ==================== 串口连接 ====================

    private void RefreshPorts()
    {
        string? current = PortCombo.SelectedItem as string;
        string[] ports = SerialPortService.GetPortNames();

        PortCombo.ItemsSource = ports;
        if (current != null && ports.Contains(current))
            PortCombo.SelectedItem = current;
        else if (ports.Length > 0)
            PortCombo.SelectedIndex = 0;
    }

    private void RefreshPorts_Click(object sender, RoutedEventArgs e)
    {
        RefreshPorts();
    }

    private void OpenClose_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_serial.IsOpen)
            {
                _serial.Close();
                OpenCloseButton.Content = "打开串口";
                StatusText.Text = "未连接";
                AppendLog("串口已关闭");
                return;
            }

            if (PortCombo.SelectedItem is not string port || port.Length == 0)
            {
                AppendLog("请先选择串口（可点刷新）");
                return;
            }

            int baud = 115200;
            if (BaudCombo.SelectedItem is ComboBoxItem item &&
                int.TryParse(item.Content?.ToString(), out int b))
            {
                baud = b;
            }

            _serial.Open(port, baud);
            OpenCloseButton.Content = "关闭串口";
            StatusText.Text = $"已连接 {port} @ {baud}";
            AppendLog($"串口已打开: {port}, {baud}, 8N1");
        }
        catch (Exception ex)
        {
            AppendLog("串口操作失败: " + ex.Message);
        }
    }

    // ==================== 接收 ====================

    private void OnLineReceived(string line)
    {
        Dispatcher.BeginInvoke(new Action(() => AppendLog("RX< " + line)));
    }

    private void AppendLog(string text)
    {
        LogBox.AppendText($"[{DateTime.Now:HH:mm:ss.fff}] {text}{Environment.NewLine}");
        LogBox.ScrollToEnd();
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e)
    {
        LogBox.Clear();
    }

    // ==================== 发送 ====================

    private void Send(string command)
    {
        if (!_serial.IsOpen)
        {
            AppendLog("串口未打开，无法发送: " + command);
            return;
        }

        try
        {
            _serial.SendLine(command);
            AppendLog("TX> " + command);
        }
        catch (Exception ex)
        {
            AppendLog("发送失败: " + ex.Message);
        }
    }

    private void Home_Click(object sender, RoutedEventArgs e) => Send("HOME");

    private void Status_Click(object sender, RoutedEventArgs e) => Send("STATUS");

    private void I2c_Click(object sender, RoutedEventArgs e) => Send("I2C");

    private void SendRaw_Click(object sender, RoutedEventArgs e)
    {
        int ch = RawChCombo.SelectedIndex;
        string text = RawTicksBox.Text.Trim();

        if (ch < 0)
        {
            AppendLog("请选择通道");
            return;
        }
        if (!int.TryParse(text, out int ticks))
        {
            AppendLog("ticks 必须是整数");
            return;
        }

        Send($"RAW,{ch},{ticks}");
    }

    private void GripSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (GripValueText != null)
            GripValueText.Text = ((int)Math.Round(e.NewValue)).ToString();
    }

    private void SendGrip_Click(object sender, RoutedEventArgs e)
    {
        int pct = (int)Math.Round(GripSlider.Value);
        Send($"GRIP,{pct}");
    }

    private void UrdfPreview_Click(object sender, RoutedEventArgs e)
    {
        if (_urdfWindow is { IsVisible: true })
        {
            _urdfWindow.Activate();
            return;
        }

        _urdfWindow = new UrdfViewerWindow(null, _serial);
        _urdfWindow.Show();
    }

    private void SendManual_Click(object sender, RoutedEventArgs e)
    {
        string cmd = ManualBox.Text.Trim();
        if (cmd.Length == 0)
        {
            AppendLog("命令为空");
            return;
        }
        Send(cmd);
    }
}
