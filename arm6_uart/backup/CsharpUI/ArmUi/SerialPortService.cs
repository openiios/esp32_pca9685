using System.IO.Ports;
using System.Text;

namespace ArmUi;

/// <summary>
/// 串口通信类：负责打开/关闭串口、按行发送命令、按行接收响应。
/// 与界面无关，可单独复用。
/// </summary>
public sealed class SerialPortService : IDisposable
{
    private readonly object _sync = new();
    private readonly StringBuilder _rxBuffer = new();
    private SerialPort? _port;

    /// <summary>串口是否已打开</summary>
    public bool IsOpen
    {
        get { lock (_sync) { return _port is { IsOpen: true }; } }
    }

    /// <summary>当前串口名，未打开时为 null</summary>
    public string? PortName
    {
        get { lock (_sync) { return _port?.PortName; } }
    }

    /// <summary>收到完整一行时触发（已去掉行尾换行符），在后台线程回调</summary>
    public event Action<string>? LineReceived;

    /// <summary>获取系统当前可用的串口名（按名称排序）</summary>
    public static string[] GetPortNames()
    {
        string[] names = SerialPort.GetPortNames();
        Array.Sort(names, StringComparer.OrdinalIgnoreCase);
        return names;
    }

    /// <summary>打开串口，默认 115200 8N1，无流控</summary>
    public void Open(string portName, int baudRate = 115200)
    {
        if (string.IsNullOrWhiteSpace(portName))
            throw new ArgumentException("串口名不能为空", nameof(portName));

        lock (_sync)
        {
            CloseCore();

            var port = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.One)
            {
                Handshake = Handshake.None,
                NewLine = "\n",              // 固件以 \n 作为一行结束
                Encoding = Encoding.ASCII,
                DtrEnable = false,           // 避免打开串口时触发板子复位
                RtsEnable = false,
                ReadTimeout = 500,
                WriteTimeout = 500
            };

            try
            {
                port.Open();
            }
            catch
            {
                port.Dispose();
                throw;
            }

            port.DataReceived += OnDataReceived;
            _rxBuffer.Clear();
            _port = port;
        }
    }

    /// <summary>关闭串口</summary>
    public void Close()
    {
        lock (_sync)
        {
            CloseCore();
        }
    }

    /// <summary>发送一条命令（自动追加 \n）</summary>
    public void SendLine(string command)
    {
        if (string.IsNullOrWhiteSpace(command))
            throw new ArgumentException("命令不能为空", nameof(command));

        string line = command.Trim();
        lock (_sync)
        {
            if (_port is null || !_port.IsOpen)
                throw new InvalidOperationException("串口未打开");
            _port.WriteLine(line);   // WriteLine 追加 NewLine = "\n"
        }
    }

    private void OnDataReceived(object sender, SerialDataReceivedEventArgs e)
    {
        var lines = new List<string>();

        try
        {
            lock (_sync)
            {
                if (_port is null || !_port.IsOpen) return;

                _rxBuffer.Append(_port.ReadExisting());

                while (true)
                {
                    string s = _rxBuffer.ToString();
                    int idx = s.IndexOf('\n');
                    if (idx < 0) break;

                    string line = s.Substring(0, idx).TrimEnd('\r');
                    _rxBuffer.Remove(0, idx + 1);
                    lines.Add(line);
                }
            }
        }
        catch
        {
            return;
        }

        // 在锁外触发事件，避免界面线程回调时死锁
        foreach (string line in lines)
            LineReceived?.Invoke(line);
    }

    private void CloseCore()
    {
        if (_port is null) return;

        _port.DataReceived -= OnDataReceived;
        try
        {
            if (_port.IsOpen) _port.Close();
        }
        catch
        {
            // 忽略关闭时的异常
        }
        _port.Dispose();
        _port = null;
        _rxBuffer.Clear();
    }

    public void Dispose() => Close();
}
