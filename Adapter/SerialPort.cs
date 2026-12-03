using Serilog;
using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using System.Management;
using System.Threading;
using System.Threading.Tasks;

namespace Testbench.Adapter
{
    /// <summary>
    /// Modbus-RTU 主站适配器：负责串口收发、成帧、CRC 校验与请求-响应配对。
    /// 所有事务串行执行，避免轮询与控制在同一条 485 总线上冲突。
    /// </summary>
    public class SerialPortAdapter : IDisposable
    {
        private const int MAX_FRAME_LENGTH = 256;

        private readonly object _bufferLock = new object();
        private readonly List<byte> _buffer = new List<byte>(512);
        private readonly SemaphoreSlim _busLock = new SemaphoreSlim(1, 1);

        private SerialPort? _port;
        private PendingTransaction? _pending;

        private string? _portName;
        private int _baudrate = 57600;
        private int _dataBits = 8;
        private byte _stopBits = 1;

        private readonly Dictionary<string, string> _devInfos = new Dictionary<string, string>();
        public Dictionary<string, string> DevInfos
        {
            get => _devInfos;
            set { foreach (var kv in value) _devInfos[kv.Key] = kv.Value; }
        }

        public string? PortName { get => _portName; set => _portName = value; }
        public int Baudrate { get => _baudrate; set => _baudrate = value; }
        public int DataBits { get => _dataBits; set => _dataBits = value; }
        public byte StopBits { get => _stopBits; set => _stopBits = value; }

        /// <summary>从站地址，用于过滤总线上的其他帧。</summary>
        public byte SlaveId { get; set; } = 0x01;

        /// <summary>单次事务超时时间，单位 ms。</summary>
        public int TimeoutMs { get; set; } = 150;

        /// <summary>失败重试次数。</summary>
        public int Retries { get; set; } = 2;

        public bool IsOpen => _port?.IsOpen == true;

        /// <summary>是否把每一帧收发落到报文日志（%LOCALAPPDATA%\Testbench\logs\Data-*.txt）。</summary>
        public bool LogFrames { get; set; } = true;

        /// <summary>写报文日志：时间 方向 十六进制。任何异常都吞掉，绝不影响通讯。</summary>
        private static void WriteFrameLog(string direction, byte[] frame)
        {
            try
            {
                var logger = App.specialLogger;
                if (logger == null) return;
                string hex = BitConverter.ToString(frame).Replace("-", " ");
                logger.Information("{Time} {Direction} {Hex}", DateTime.Now.ToString("HH:mm:ss.fff"), direction, hex);
            }
            catch { }
        }

        public string? LastError { get; private set; }

        /// <summary>发送一帧（含 CRC）。</summary>
        public event Action<byte[]>? FrameSent;

        /// <summary>收到一帧（已通过 CRC 校验）。</summary>
        public event Action<byte[]>? FrameReceived;

        public SerialPortAdapter(string? portName = null, int baudrate = 57600, int dataBits = 8, byte stopBits = 1)
        {
            _portName = portName;
            _baudrate = baudrate;
            _dataBits = dataBits;
            _stopBits = stopBits;
        }

        /// <summary>扫描可用串口。</summary>
        public int ScanPort()
        {
            DevInfos.Clear();
            try
            {
                foreach (var name in SerialPort.GetPortNames().OrderBy(n => n))
                {
                    DevInfos[name] = name;
                }
                return 0;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "枚举串口失败");
                return -1;
            }
        }

        public int Open()
        {
            if (string.IsNullOrWhiteSpace(PortName))
            {
                LastError = "端口名称为空";
                return -1;
            }

            const int retryCount = 3;
            for (int i = 0; i < retryCount; i++)
            {
                try
                {
                    ClosePort();

                    _port = new SerialPort
                    {
                        PortName = PortName,
                        BaudRate = Baudrate,
                        DataBits = DataBits,
                        StopBits = (StopBits)StopBits,
                        Parity = Parity.None,
                        ReceivedBytesThreshold = 1,
                        ReadTimeout = 200,
                        WriteTimeout = 500
                    };
                    _port.DataReceived += OnDataReceived;
                    _port.Open();

                    if (_port.IsOpen)
                    {
                        lock (_bufferLock) { _buffer.Clear(); }
                        LastError = null;
                        Log.Information("串口 {Port} 打开成功，波特率 {Baud}", PortName, Baudrate);
                        return 0;
                    }
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    Log.Error(ex, "串口 {Port} 第 {N} 次打开失败", PortName, i + 1);
                    ClosePort();
                    Thread.Sleep(100);
                }
            }

            return -1;
        }

        public void Stop()
        {
            ClosePort();
        }

        private void ClosePort()
        {
            try
            {
                if (_port != null)
                {
                    _port.DataReceived -= OnDataReceived;
                    if (_port.IsOpen) _port.Close();
                    _port.Dispose();
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "关闭串口时出现异常");
            }
            finally
            {
                _port = null;
                lock (_bufferLock) { _buffer.Clear(); }
            }
        }

        // ======================= 数据接收与成帧 =======================

        private void OnDataReceived(object sender, SerialDataReceivedEventArgs e)
        {
            try
            {
                var port = _port;
                if (port == null || !port.IsOpen) return;

                int count = port.BytesToRead;
                if (count <= 0) return;

                byte[] chunk = new byte[count];
                int read = port.Read(chunk, 0, count);

                lock (_bufferLock)
                {
                    _buffer.AddRange(chunk.Take(read));
                    ExtractFramesLocked();
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "串口接收异常");
            }
        }

        /// <summary>从接收缓冲中切出完整且 CRC 正确的帧（调用方需持有 _bufferLock）。</summary>
        private void ExtractFramesLocked()
        {
            while (_buffer.Count >= 5)
            {
                // 帧头对齐：丢掉不属于本从站的前导字节
                if (_buffer[0] != SlaveId)
                {
                    _buffer.RemoveAt(0);
                    continue;
                }

                int frameLength = GetExpectedLengthForBuffer();
                if (frameLength < 0)
                {
                    _buffer.RemoveAt(0);
                    continue;
                }
                if (_buffer.Count < frameLength)
                {
                    return; // 等待剩余字节
                }

                byte[] frame = _buffer.Take(frameLength).ToArray();
                if (!CheckCrc(frame))
                {
                    _buffer.RemoveAt(0);
                    continue;
                }

                _buffer.RemoveRange(0, frameLength);
                Dispatch(frame);
            }

            // 缓冲过长说明数据异常，防止无限增长
            if (_buffer.Count > MAX_FRAME_LENGTH * 4)
            {
                _buffer.Clear();
            }
        }

        private static int GetExpectedLength(byte functionCode)
        {
            if ((functionCode & 0x80) != 0) return 5; // 异常响应
            switch (functionCode)
            {
                case 0x03:
                case 0x04:
                    return -1; // 需要读字节数后才能确定，见下方
                case 0x06:
                case 0x10:
                case 0x05:
                case 0x0F:
                    return 8;
                default:
                    return -1;
            }
        }

        private void Dispatch(byte[] frame)
        {
            var pending = _pending;

            // 部分 485 转换器会把发送帧回显，先剔除，避免把请求当响应。
            // 例外：功能码 0x06（写单个寄存器）的正确应答本身就是请求帧的原样回显，
            // 按内容比较剔除会把真实应答一起丢掉，表现为“写控制字/故障复位 通讯超时”。
            if (pending != null && pending.Function != 0x06 && pending.Request != null &&
                frame.Length == pending.Request.Length &&
                frame.SequenceEqual(pending.Request))
            {
                if (LogFrames) WriteFrameLog("ECHO", frame);
                return;
            }

            if (LogFrames) WriteFrameLog("RX", frame);

            FrameReceived?.Invoke(frame);

            if (pending == null) return;

            byte fc = frame[1];
            if (fc == pending.Function || fc == (byte)(pending.Function | 0x80))
            {
                pending.Completion.TrySetResult(frame);
            }
        }

        // 读响应长度依赖第 3 字节（字节数），单独处理
        private int GetExpectedLengthForBuffer()
        {
            byte fc = _buffer[1];
            if ((fc & 0x80) != 0) return 5;
            if (fc == 0x03 || fc == 0x04)
            {
                if (_buffer.Count < 3) return 3;
                return 3 + _buffer[2] + 2;
            }
            return GetExpectedLength(fc);
        }

        // ======================= 事务 =======================

        private async Task<byte[]?> TransactAsync(byte[] frame, byte function, CancellationToken ct)
        {
            if (!IsOpen)
            {
                LastError = "串口未打开";
                return null;
            }

            await _busLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                int attempts = Math.Max(1, Retries + 1);
                for (int attempt = 0; attempt < attempts; attempt++)
                {
                    ct.ThrowIfCancellationRequested();

                    byte[] built = AppendCrc(frame);
                    var completion = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _pending = new PendingTransaction(function, completion, built);

                    lock (_bufferLock) { _buffer.Clear(); }

                    try
                    {
                        _port!.Write(built, 0, built.Length);
                        if (LogFrames) WriteFrameLog("TX", built);
                        FrameSent?.Invoke(built);
                    }
                    catch (Exception ex)
                    {
                        LastError = ex.Message;
                        _pending = null;
                        Log.Error(ex, "串口发送失败");
                        continue;
                    }

                    using var timeoutCts = new CancellationTokenSource(TimeoutMs);
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
                    try
                    {
                        byte[] resp = await completion.Task.WaitAsync(linked.Token).ConfigureAwait(false);
                        if ((resp[1] & 0x80) != 0)
                        {
                            LastError = $"从站返回异常码 0x{resp[2]:X2}（功能码 0x{resp[1]:X2}）";
                            Log.Warning(LastError);
                            return null;
                        }
                        return resp;
                    }
                    catch (OperationCanceledException)
                    {
                        LastError = ct.IsCancellationRequested ? "操作已取消" : $"通讯超时（{TimeoutMs}ms）";
                        if (ct.IsCancellationRequested) throw;
                    }
                    finally
                    {
                        _pending = null;
                    }
                }

                return null;
            }
            finally
            {
                _busLock.Release();
            }
        }

        /// <summary>读保持寄存器（功能码 0x03）。</summary>
        public async Task<ushort[]?> ReadHoldingRegistersAsync(ushort startAddress, ushort count, CancellationToken ct = default)
        {
            if (count == 0 || count > 120) return null;

            byte[] frame =
            {
                SlaveId, 0x03,
                (byte)(startAddress >> 8), (byte)(startAddress & 0xFF),
                (byte)(count >> 8), (byte)(count & 0xFF)
            };

            byte[]? resp = await TransactAsync(frame, 0x03, ct).ConfigureAwait(false);
            if (resp == null) return null;

            int byteCount = count * 2;
            if (resp[2] != byteCount) return null;

            var regs = new ushort[count];
            for (int i = 0; i < count; i++)
            {
                regs[i] = (ushort)((resp[3 + i * 2] << 8) | resp[4 + i * 2]);
            }
            return regs;
        }

        /// <summary>写单个保持寄存器（功能码 0x06）。</summary>
        public async Task<bool> WriteSingleRegisterAsync(ushort address, ushort value, CancellationToken ct = default)
        {
            byte[] frame =
            {
                SlaveId, 0x06,
                (byte)(address >> 8), (byte)(address & 0xFF),
                (byte)(value >> 8), (byte)(value & 0xFF)
            };
            byte[]? resp = await TransactAsync(frame, 0x06, ct).ConfigureAwait(false);
            if (resp == null) LastError = $"写 0x{address:X4}=0x{value:X4}：{LastError}";
            return resp != null && resp.Length >= 8;
        }

        /// <summary>写多个保持寄存器（功能码 0x10）。</summary>
        public async Task<bool> WriteMultipleRegistersAsync(ushort address, ushort[] values, CancellationToken ct = default)
        {
            if (values == null || values.Length == 0 || values.Length > 60) return false;

            var frame = new List<byte>(9 + values.Length * 2)
            {
                SlaveId, 0x10,
                (byte)(address >> 8), (byte)(address & 0xFF),
                (byte)(values.Length >> 8), (byte)(values.Length & 0xFF),
                (byte)(values.Length * 2)
            };
            foreach (var v in values)
            {
                frame.Add((byte)(v >> 8));
                frame.Add((byte)(v & 0xFF));
            }

            byte[]? resp = await TransactAsync(frame.ToArray(), 0x10, ct).ConfigureAwait(false);
            if (resp == null) LastError = $"写 0x{address:X4} 起 {values.Length} 个字：{LastError}";
            return resp != null && resp.Length >= 8;
        }

        // ======================= 工具 =======================

        private static byte[] AppendCrc(byte[] data)
        {
            var crc = ModbusCrc16(data);
            var result = new byte[data.Length + 2];
            Buffer.BlockCopy(data, 0, result, 0, data.Length);
            result[data.Length] = crc[0];
            result[data.Length + 1] = crc[1];
            return result;
        }

        private static bool CheckCrc(byte[] frame)
        {
            if (frame.Length < 4) return false;
            var crc = ModbusCrc16(frame.Take(frame.Length - 2).ToArray());
            return crc[0] == frame[frame.Length - 2] && crc[1] == frame[frame.Length - 1];
        }

        /// <summary>标准 Modbus-RTU CRC16，返回 [低字节, 高字节]。</summary>
        public static byte[] ModbusCrc16(byte[] data)
        {
            ushort crc = 0xFFFF;
            foreach (byte b in data)
            {
                crc ^= b;
                for (int j = 0; j < 8; j++)
                {
                    crc = (crc & 0x0001) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
                }
            }
            return new byte[] { (byte)(crc & 0xFF), (byte)(crc >> 8) };
        }

        public void Dispose()
        {
            ClosePort();
            _busLock.Dispose();
        }

        private sealed class PendingTransaction
        {
            public PendingTransaction(byte function, TaskCompletionSource<byte[]> completion, byte[] request)
            {
                Function = function;
                Completion = completion;
                Request = request;
            }

            public byte Function { get; }
            public TaskCompletionSource<byte[]> Completion { get; }
            public byte[] Request { get; }
        }
    }
}
