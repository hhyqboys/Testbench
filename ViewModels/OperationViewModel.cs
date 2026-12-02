using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Testbench.Adapter;
using Testbench.Model;

namespace Testbench.ViewModels
{
    public class OperationViewModel : ViewModel
    {
        // 原始消息列表（内部存储）
        public ObservableCollection<MessageItem> MessageList { get; set; } = new ObservableCollection<MessageItem>();

        // 过滤后显示的列表（界面绑定这个）
        private ObservableCollection<MessageItem> _filteredMessageList;
        public ObservableCollection<MessageItem> FilteredMessageList
        {
            get => _filteredMessageList;
            set { _filteredMessageList = value; OnPropertyChanged(); }
        }
        public SerialPortAdapter SerialPortAdapter { get; set; } = new SerialPortAdapter();

        public ObservableCollection<string> DevInfos { get; set; } = new ObservableCollection<string>();

        private string? _selectedDevInfo;
        public string? SelectedDevInfo
        {
            get => _selectedDevInfo;
            set
            {
                _selectedDevInfo = value;
                SerialPortAdapter.PortName = _selectedDevInfo;
                OnPropertyChanged(nameof(SelectedDevInfo));
            }
        }

        private bool WhetherReplay { get; set; } = false;
        private bool WhetherReplayPase { get; set; } = false;

        private bool _isConnectButtonEnabled = false;
        private Task? _enableTask;


        // 发送通道控制
        private Task? _sendChannelTask;
        private CancellationTokenSource? _sendChannelCts;

        // 数据通道
        private Channel<byte[]> _sendDataChannel = Channel.CreateBounded<byte[]>(200);

        public bool IsConnectButtonEnabled
        {
            get => _isConnectButtonEnabled;
            set
            {
                _isConnectButtonEnabled = value;
                OnPropertyChanged(nameof(IsConnectButtonEnabled));
            }
        }


        public int MotorSpeed
        {
            get => _motorSpeed;
            set
            {
                _motorSpeed = value;
                OnPropertyChanged(nameof(MotorSpeed));
            }
        }

        /// <summary>
        /// 方向
        /// 0 停止
        /// 1 正向
        /// 2 反向
        /// </summary>
        private int _direction = 0;
        private int _motorSpeed;

        public OperationViewModel()
        {
            _filteredMessageList = new ObservableCollection<MessageItem>();

            SerialPortAdapter.MessageRecieved += buffer =>
            {
                SendAndReceive(buffer, 1);
                return true;
            };
            SerialPortAdapter.MessageTransmited += buffer =>
            {
                SendAndReceive(buffer, 0);
                return true;
            };
        }

        // 连接 / 断开
        public ICommand ConnectAction => new AsyncCommand(async sender =>
        {
            if (!IsConnectButtonEnabled)
            {
                IsConnectButtonEnabled = 0 == SerialPortAdapter.Open();

                if (IsConnectButtonEnabled)
                {
                    StartSendChannel();
                }
            }
            else
            {
                StopSendChannel();

                SerialPortAdapter.Stop();
                _enableTask = null;
                IsConnectButtonEnabled = false;
            }
        });

        // 使能
        public ICommand EnableCommand => new SyncCommand(sender =>
        {
            DriveEnable = !DriveEnable;
            if (_enableTask == null)
                _enableTask = Task.Run(async () =>
                {
                    while (IsConnectButtonEnabled)
                    {
                        byte[]? data = null;
                        try
                        {


                            if (DriveEnable)
                            {
                                data = new byte[] { 0x01, 0x06, 0x0D, 0x0B, 0x00, 0x01 };
                                if (_direction == 1)
                                {
                                    data[5] |= 0x10;
                                }
                                else if (_direction == 2)
                                {
                                    data[5] |= 0x20;
                                }
                                await _sendDataChannel.Writer.WriteAsync(data);
                                await Task.Delay(300);
                            }
                            else
                            {
                                data = new byte[] { 0x01, 0x06, 0x0D, 0x0B, 0x00, 0x00 };
                                await _sendDataChannel.Writer.WriteAsync(data);
                                await Task.Delay(500);
                            }
                        }
                        catch
                        {
                            data = new byte[] { 0x01, 0x06, 0x0D, 0x0B, 0x00, 0x00 };

                        }
                        finally
                        {
                            if (data == null) data = new byte[] { 0x01, 0x06, 0x0D, 0x0B, 0x00, 0x00 };
                            await _sendDataChannel.Writer.WriteAsync(data);
                            await Task.Delay(300);
                        }

                    }
                });

        });


        // 正传
        public ICommand ForwardCommand => new AsyncCommand(async sender =>
        {
            byte[] data = { 0x01, 0x06, 0x46, 0x04, 0x00, 0x00 };
            //设置下发速度
            data[4] = (byte)(MotorSpeed >> 8);
            data[5] = (byte)(MotorSpeed & 0xFF);

            await _sendDataChannel.Writer.WriteAsync(data);

            _direction = 1;
             data =new byte[] { 0x01, 0x06, 0x0d, 0x0b, 0x00, 0x01 };
            await _sendDataChannel.Writer.WriteAsync(data);
        });

        // 反转
        public ICommand ReverseCommand => new AsyncCommand(async sender =>
        {
            byte[] data = { 0x01, 0x06, 0x46, 0x04, 0x00, 0x00 };
            //设置下发速度
            data[4] = (byte)(MotorSpeed >> 8);
            data[5] = (byte)(MotorSpeed & 0xFF);

            await _sendDataChannel.Writer.WriteAsync(data);

            _direction = 2;
            data = new byte[] { 0x01, 0x06, 0x02, 0x02, 0x00, 0x01 };
            await _sendDataChannel.Writer.WriteAsync(data);
        });

        // 停止
        public ICommand StopCommand => new AsyncCommand(async sender =>
        {
            _direction = 0;

            byte[] data = { 0x01, 0x06, 0x0D, 0x0B, 0x00, 0x00 };
            await _sendDataChannel.Writer.WriteAsync(data);
            data = new byte[] { 0x01, 0x06, 0x46, 0x04, 0x00, 0x00 };
            await _sendDataChannel.Writer.WriteAsync(data);
        });

        // 清空报文
        public ICommand ClearMessageCommand => new AsyncCommand(async sender =>
        {
            MessageList.Clear();

        });

        public ICommand ScanAction => new AsyncCommand(async sender =>
        {
            int result = SerialPortAdapter.ScanPort();
            DevInfos.Clear();
            if (result == 0)
            {
                foreach (var item in SerialPortAdapter.DevInfos)
                {
                    DevInfos.Add(item.Value);
                }
            }
        });

        public ICommand PlayBack => new AsyncCommand(async sender =>
        {
            WhetherReplay = true;
            MessageItem[] MessageListBack = new MessageItem[MessageList.Count];
            for (int i = 0; i < MessageList.Count; i++)
            {
                MessageListBack[MessageList.Count - 1 - i] = new MessageItem
                {
                    Time = MessageList[i].Time,
                    Dir = MessageList[i].Dir,
                    Hex = MessageList[i].Hex,
                    DirColor = MessageList[i].DirColor
                };
            }
            MessageList.Clear();
            foreach (var item in MessageListBack)
            {
                byte[] bytes = ConvertHexStringToByteArray(item.Hex);
                SerialPortAdapter.Transmit(bytes, false);
                await Task.Delay(400);
                while (WhetherReplayPase)
                {
                    await Task.Delay(100);
                }
            }
            WhetherReplay = false;
        });

        public ICommand PlayBackPase => new AsyncCommand(async sender =>
        {
            WhetherReplayPase = !WhetherReplayPase;
        });

        private bool DriveEnable { get; set; }

        // ===================== 正确的异步发送通道 =====================
        private void StartSendChannel()
        {
            _sendChannelCts = new CancellationTokenSource();
            _sendChannelTask = Task.Run(SendChannelWorkerAsync, _sendChannelCts.Token);
        }

        private void StopSendChannel()
        {
            _sendChannelCts?.Cancel();
            _sendChannelTask?.Wait(500);
            _sendChannelCts?.Dispose();
            _sendChannelCts = null;
            _sendChannelTask = null;
        }

        /// <summary>
        /// 异步发送工作者：200ms周期，读取超时100ms
        /// </summary>
        private async Task SendChannelWorkerAsync()
        {
            while (!_sendChannelCts!.Token.IsCancellationRequested && IsConnectButtonEnabled)
            {
                try
                {
                    var data = await ReadChannelWithTimeoutAsync(100);
                    if (data != null)
                    {
                        SerialPortAdapter.Transmit(data);
                    }
                }
                catch { }

                await Task.Delay(200);
            }
        }

        /// <summary>
        /// 通道读取 + 100ms 超时（CancellationToken 正确用法）
        /// </summary>
        private async Task<byte[]?> ReadChannelWithTimeoutAsync(int timeoutMs)
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            try
            {
                return await _sendDataChannel.Reader.ReadAsync(cts.Token);
            }
            catch
            {
                // 超时或取消，返回空
                return null;
            }
        }

        // ===================== 工具方法 =====================
        private byte[] ConvertHexStringToByteArray(string hex)
        {
            hex = hex.Replace("-", "");
            byte[] bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            }
            return bytes;
        }

        private void SendAndReceive(byte[] connect, int model)
        {
            if (model == 0)
            {
                AddMessage("TX", connect, Brushes.DarkBlue);
            }
            else
            {
                if (WhetherReplay) return;
                AddMessage("RX", connect, Brushes.DarkGreen);
            }
        }

        private void AddMessage(string dir, byte[] hex, Brush color)
        {
            if (!Application.Current.Dispatcher.CheckAccess())
            {
                Application.Current.Dispatcher.Invoke(() => AddMessage(dir, hex, color));
                return;
            }

            var item = new MessageItem
            {
                Time = DateTime.Now.ToString("HH:mm:ss.fff"),
                Dir = dir,
                Hex = BitConverter.ToString(hex),
                DirColor = color
            };

            MessageList.Insert(0, item);
        }
    }
}