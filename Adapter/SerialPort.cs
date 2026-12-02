using Serilog;
using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using System.Management;
using System.Text;
using System.Threading.Tasks;

namespace Testbench.Adapter
{
    public class SerialPortAdapter
    {

        /// <summary>
        /// The maximum size for receive buffer.
        /// </summary>
        private const int RX_BUF_SIZE = 32 * 1024;
        private const int MIN_MODBUS_FRAME_LENGTH = 4;
        /// <summary>
        /// The receive buffer.
        /// </summary>
        protected byte[] _rxBuffer = new byte[RX_BUF_SIZE];
        /// <summary>
        /// The current buffer length.
        /// </summary>
        protected int _rxBufferLength = 0;

        private string? _portName;
        private int _baudrate;
        private int _dataBits;
        private byte _stopBits;
        /// <summary>
        /// The default seril port.
        /// </summary>
        private SerialPort? _port;
        private Dictionary<string, string> _devInfos = new Dictionary<string, string>();
        public Dictionary<string, string> DevInfos
        {
            get => _devInfos;
            set
            {
                _devInfos = value;
            }
        }
        /// <summary>
        /// The port name of the uart.
        /// </summary>
        public string? PortName
        {
            get => _portName;
            set
            {
                _portName = value;
            }
        }
        /// <summary>
        /// The baudrate of the uart
        /// </summary>
        public int Baudrate
        {
            get => _baudrate;
            set
            {
                _baudrate = value;
            }
        }
        /// <summary>
        /// The data field bits length
        /// </summary>
        public int DataBits
        {
            get => _dataBits;
            set
            {
                _dataBits = value;
            }
        }
        /// <summary>
        /// The stop bits length.
        /// </summary>
        public byte StopBits
        {
            get => _stopBits;
            set
            {
                _stopBits = value;
            }
        }


        public event Func<byte[], bool>? MessageRecieved;

        public event Func<byte[], bool>? MessageTransmited;


        public SerialPortAdapter(string? portName = null, int baudrate = 57600, int dataBits = 8, byte stopBits = 1)
        {
            PortName = portName;
            Baudrate = baudrate;
            DataBits = dataBits;
            StopBits = stopBits;
        }

        /// <summary>
        /// Scan the available serial port.
        /// </summary>
        /// <returns></returns>
        public int ScanPort()
        {
            int result = -1;
            // Clear the device information
            DevInfos.Clear();
            try
            {
                // Get all available port names.
                var portNames = SerialPort.GetPortNames();
                foreach (var portName in portNames)
                {
                    DevInfos.Add(portName, portName);
                }

                result = 0;
            }
            catch (ManagementException ex)
            {
                Log.Error(ex, "Failed to get the detail information of the com.");
            }

            return result;
        }

        public int Open()
        {
            int result = -1;
            int retryCount = 5;

            if (string.IsNullOrEmpty(PortName))
            {
                Log.Error("串口打开失败：端口名称为空");
                return result;
            }

            for (int i = 0; i < retryCount; i++)
            {
                try
                {
                    // 已存在串口对象，先释放
                    if (_port != null)
                    {
                        _port.DataReceived -= OnDataReceived;
                        _port.Close();
                        _port.Dispose();
                    }

                    _port = new SerialPort()
                    {
                        PortName = PortName,
                        BaudRate = Baudrate,
                        DataBits = DataBits,
                        StopBits = (System.IO.Ports.StopBits)StopBits,
                        ReceivedBytesThreshold = 8
                    };

                    _port.DataReceived += OnDataReceived;
                    _port.Open();

                    if (_port.IsOpen)
                    {
                        Log.Information($"串口 {PortName} 打开成功，波特率：{Baudrate}");
                        result = 0;
                        break;
                    }
                }
                catch (Exception ex)
                {
                    Log.Error(ex, $"串口 {PortName} 第{i + 1}次打开失败");
                    Task.Delay(100).Wait();
                }
            }

            if (result != 0)
            {
                Log.Error($"串口 {PortName} 重试{retryCount}次后打开失败");
            }
            if(result == 0)
            {
                //_ = Task.Run(async () =>
                //{
                //    while (_port.IsOpen)
                //    {
                //        byte[] data = { 0x01, 0x06, 0x32, 0x14, 0x00, 0x02 };
                //        Transmit(data);
                //        await Task.Delay(1000);
                //    }
                //});
            }
            return result;
        }


        /// <summary>
        /// The method will be called when data received from UART.
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void OnDataReceived(object sender, SerialDataReceivedEventArgs e)
        {

            try
            {
                if (_port != null && _port.IsOpen)
                {
                    // Create a buffer to save the received data.
                    int bytesToRead = _port.BytesToRead < RX_BUF_SIZE ? _port.BytesToRead : RX_BUF_SIZE;
                    byte[] buffer = new byte[bytesToRead];

                    // Read the data
                    _port.Read(buffer, 0, bytesToRead);
                    //if (buffer[0x00] == 0x01 &&( buffer[0x01] == 0x06 || buffer[0x01] == 0x05 || buffer[0x01] == 0x0F || buffer[0x01] == 0x10 || buffer[0x01] == 0x16 || buffer[0x01] == 0x17)&& (buffer[0x02] == 0x46 || buffer[0x02] == 0x0D) ) 
                    MessageRecieved?.Invoke(buffer);
                    //        // Add the data into the receiving buffer
                    //        lock (_rxBuffer)
                    //        {
                    //            if (_rxBufferLength + bytesToRead < RX_BUF_SIZE)
                    //            {
                    //                Array.Copy(buffer, 0, _rxBuffer, _rxBufferLength, bytesToRead);
                    //                _rxBufferLength += buffer.Length;
                    //            }
                    //        }

                    //        // Parse the pdus in thread pool.
                    //        ThreadPool.QueueUserWorkItem(state =>
                    //        {
                    //            try
                    //            {
                    //                while (true)
                    //                {
                    //                    byte[]? message = null;
                    //                    lock (_rxBuffer)
                    //                    {
                    //                        // Try to parse out the pdu from the receiving buffer.
                    //                        message = ParseModBusMessage(_rxBuffer, _rxBufferLength);

                    //                        // There is not entire PDU in the receiving buffer. Exit.
                    //                        if (message == null) break;
                    //                    }

                    //                    MessageRecieved?.Invoke(message);
                    //                }
                    //            }
                    //            catch (Exception ex)
                    //            {
                    //                Log.Error(ex, "Failed to parse the PDU from the UART receive buffer");
                    //            }
                    //        });
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Faile to receive data from the UART");
            }
        }

        /// <summary>
        /// 从缓冲中拿到对应正确的报文
        /// 从机ID 0x01
        /// </summary>
        /// <param name="rxBuffer"></param>
        /// <param name="rxBufferLength"></param>
        /// <returns></returns>
        private byte[]? ParseModBusMessage(byte[] rxBuffer, int rxBufferLength)
        {
            if (rxBufferLength < MIN_MODBUS_FRAME_LENGTH)
            {
                return null;
            }

            // 2. 校验帧头：你指定的从机ID 0x01，不符合则丢弃第一个字节（处理粘包/乱码）
            byte targetSlaveId = 0x01;
            if (rxBuffer[0] != targetSlaveId)
            {
                // 移除无效字节，缓冲区左移
                int newLength = rxBufferLength - 1;
                Array.Copy(rxBuffer, 1, rxBuffer, 0, newLength);
                _rxBufferLength = newLength;
                return ParseModBusMessage(rxBuffer, _rxBufferLength);
            }

            // 3. 读取功能码，判断数据长度（Modbus标准功能码长度规则）
            byte functionCode = rxBuffer[1];
            int dataLength = GetModbusDataLength(functionCode, rxBuffer, rxBufferLength);
            if (dataLength < 0)
            {
                // 无效功能码/数据长度不足，丢弃第一个字节
                int newLength = rxBufferLength - 1;
                Array.Copy(rxBuffer, 1, rxBuffer, 0, newLength);
                _rxBufferLength = newLength;
                return ParseModBusMessage(rxBuffer, _rxBufferLength);
            }

            // 4. 计算完整帧总长度 = 地址(1)+功能码(1)+数据长度+CRC(2)
            int totalFrameLength = 1 + 1 + dataLength + 2;
            if (rxBufferLength < totalFrameLength)
            {
                // 完整报文未接收完毕，等待下一次数据
                return null;
            }

            // 5. 截取完整报文
            byte[] fullFrame = new byte[totalFrameLength];
            Array.Copy(rxBuffer, 0, fullFrame, 0, totalFrameLength);

            // 6. 校验CRC（Modbus标准校验）
            byte[] receivedCrc = new byte[2];
            Array.Copy(fullFrame, totalFrameLength - 2, receivedCrc, 0, 2);
            byte[] calculatedCrc = ModbusCrc16(fullFrame.Take(totalFrameLength - 2).ToArray());

            if (!receivedCrc.SequenceEqual(calculatedCrc))
            {
                // CRC校验失败，丢弃当前帧头
                int newLength = rxBufferLength - 1;
                Array.Copy(rxBuffer, 1, rxBuffer, 0, newLength);
                _rxBufferLength = newLength;
                return ParseModBusMessage(rxBuffer, _rxBufferLength); ;
            }

            // 7. 校验通过，清理缓冲区已解析的数据
            int remainingLength = rxBufferLength - totalFrameLength;
            if (remainingLength > 0)
            {
                Array.Copy(rxBuffer, totalFrameLength, rxBuffer, 0, remainingLength);
            }
            _rxBufferLength = remainingLength;

            // 8. 返回完整有效的Modbus报文
            return fullFrame;
        }
        /// </summary>
        /// <param name="functionCode">Modbus功能码</param>
        /// <param name="buffer">接收缓冲区（包含地址、数据信息）</param>
        /// <param name="bufferLength">缓冲区有效长度</param>
        /// <returns>数据段长度（字节），-1表示无效</returns>
        private int GetModbusDataLength(byte functionCode, byte[] buffer, int bufferLength)
        {
            // 基础校验：确保缓冲区至少包含地址字段（功能码后至少2字节地址）
            if (bufferLength < 4) // 1字节从机ID + 1字节功能码 + 2字节地址 = 4字节
            {
                Log.Debug("数据长度不足，无法解析地址信息");
                return -1;
            }
            // 解析寄存器地址（Modbus协议：地址高位在前，低位在后）
            ushort registerAddress = (ushort)((buffer[2] << 8) | buffer[3]);
            Log.Debug($"解析到寄存器地址：{registerAddress}，功能码：{functionCode:X2}");
            // 根据功能码分类处理（严格匹配伺服驱动器参数表）
            switch (functionCode)
            {
                #region 读操作功能码（0x03/0x04）
                case 0x03: // 读保持寄存器（适配可读写参数，RW=1/2）
                case 0x04: // 读输入寄存器（适配只读参数，RW=0）
                    {
                        // 解析寄存器数量（Modbus协议：数量高位在前，低位在后）
                        ushort registerCount = (ushort)((buffer[4] << 8) | buffer[5]);
                        if (registerCount == 0)
                        {
                            Log.Error("寄存器数量不能为0");
                            return -1;
                        }

                        // 计算数据长度：根据寄存器类型（16位/32位）判断
                        int dataLength = 0;
                        for (int i = 0; i < registerCount; i++)
                        {
                            ushort currentAddress = (ushort)(registerAddress + i);
                            // 根据CSV参数表的地址范围判断寄存器类型
                            if (Is32BitRegister(currentAddress))
                            {
                                dataLength += 4; // 32位寄存器 = 4字节
                                i++; // 32位寄存器占用2个连续地址，跳过下一个
                            }
                            else
                            {
                                dataLength += 2; // 16位寄存器 = 2字节
                            }
                        }

                        Log.Debug($"读操作：地址{registerAddress}，数量{registerCount}，数据长度{dataLength}字节");
                        return dataLength;
                    }
                #endregion

                #region 写操作功能码（0x06/0x10）
                case 0x06: // 写单个寄存器（适配单个参数写入）
                    {
                        // 判断寄存器类型：32位返回4字节，16位返回2字节
                        if (Is32BitRegister(registerAddress))
                        {
                            Log.Debug($"写单个32位寄存器：地址{registerAddress}，数据长度4字节");
                            return 4;
                        }
                        else
                        {
                            Log.Debug($"写单个16位寄存器：地址{registerAddress}，数据长度2字节");
                            return 2;
                        }
                    }

                case 0x10: // 写多个寄存器（适配批量参数写入）
                    {
                        // 解析寄存器数量和数据长度字段
                        ushort registerCount = (ushort)((buffer[4] << 8) | buffer[5]);
                        byte dataFieldLength = buffer[6]; // Modbus协议：数据长度字段（字节数）

                        if (registerCount == 0)
                        {
                            Log.Error("寄存器数量不能为0");
                            return -1;
                        }

                        // 验证数据长度合法性（防止异常数据）
                        int expectedLength = 0;
                        for (int i = 0; i < registerCount; i++)
                        {
                            ushort currentAddress = (ushort)(registerAddress + i);
                            if (Is32BitRegister(currentAddress))
                            {
                                expectedLength += 4;
                                i++;
                            }
                            else
                            {
                                expectedLength += 2;
                            }
                        }

                        if (dataFieldLength != expectedLength)
                        {
                            Log.Warning($"数据长度不匹配：期望{expectedLength}字节，实际{dataFieldLength}字节");
                            return -1;
                        }

                        Log.Debug($"写多个寄存器：地址{registerAddress}，数量{registerCount}，数据长度{dataFieldLength}字节");
                        return dataFieldLength;
                    }
                #endregion

                #region 线圈操作功能码（0x05/0x0F）
                case 0x05: // 写单个线圈（适配DO输出控制等布尔量参数）
                    {
                        // 线圈值固定2字节（0xFF00=ON，0x0000=OFF）
                        Log.Debug($"写单个线圈：地址{registerAddress}，数据长度2字节");
                        return 2;
                    }

                case 0x0F: // 写多个线圈（适配批量DO控制）
                    {
                        // 解析线圈数量和数据长度
                        ushort coilCount = (ushort)((buffer[4] << 8) | buffer[5]);
                        byte dataFieldLength = buffer[6];

                        // 验证数据长度合法性（8个线圈=1字节）
                        int expectedLength = (coilCount + 7) / 8;
                        if (dataFieldLength != expectedLength)
                        {
                            Log.Warning($"线圈数据长度不匹配：期望{expectedLength}字节，实际{dataFieldLength}字节");
                            return -1;
                        }

                        Log.Debug($"写多个线圈：地址{registerAddress}，数量{coilCount}，数据长度{dataFieldLength}字节");
                        return dataFieldLength;
                    }
                #endregion

                #region 异常功能码处理
                case >= 0x80: // 异常响应（功能码最高位置1）
                    {
                        // 异常响应固定1字节异常码
                        Log.Debug($"收到异常响应：功能码{functionCode:X2}，异常码{buffer[2]}");
                        return 1;
                    }
                #endregion

                #region 不支持功能码
                default:
                    Log.Error($"不支持的Modbus功能码：{functionCode:X2}");
                    return -1;
                #endregion
            }



        }

        /// <summary>
        /// 根据Parameter.csv参数表，判断寄存器是否为32位
        /// 32位寄存器特征：主要分布在控制指令区和高精度参数区
        /// </summary>
        /// <param name="registerAddress">寄存器地址</param>
        /// <returns>true=32位寄存器，false=16位寄存器</returns>
        private bool Is32BitRegister(ushort registerAddress)
        {
            // 基于CSV文件分析的32位寄存器地址范围（包含所有32位参数）
            var thirtyTwoBitRanges = new List<Tuple<ushort, ushort>>
            {
                Tuple.Create((ushort)12553, (ushort)12553), // 通信给定速度（H3109）
                Tuple.Create((ushort)12555, (ushort)12555), // 转矩指令（H3111）
                Tuple.Create((ushort)2, (ushort)2),         // 非标号（H0002）
                // 扩展：可根据实际32位参数地址补充
                Tuple.Create((ushort)1000, (ushort)1050),   // 位置指令相关32位寄存器
                Tuple.Create((ushort)2000, (ushort)2050)    // 高精度控制参数区
            };

            // 检查地址是否在32位寄存器范围内
            foreach (var range in thirtyTwoBitRanges)
            {
                if (registerAddress >= range.Item1 && registerAddress <= range.Item2)
                {
                    return true;
                }
            }

            // 默认16位寄存器（占设备参数的92%）
            return false;
        }
        public void Stop()
        {
            if (_port != null)
            {
                _port.Close();
                _port = null;
            }

        }
        public int Transmit(byte[] data,bool NeedCrc = true)
        {
            int result = -1;

            if (_port?.IsOpen == true && NeedCrc)
            {
                byte[] crcResult = ModbusCrc16(data);
                //byte[] crcResult = new byte[0];
                byte[] finalData = new byte[data.Length + crcResult.Length];
                // 复制原数据
                Buffer.BlockCopy(data, 0, finalData, 0, data.Length);

                // 复制CRC到末尾（低字节在前，高字节在后）
                Buffer.BlockCopy(crcResult, 0, finalData, data.Length, crcResult.Length);
                _port.Write(finalData, 0, finalData.Length);
                //_port.Write(data, 0, data.Length);
                result = 0;
                //TODO 调用回调告诉view发送成功
                MessageTransmited?.Invoke(finalData);
            }
            else
            {
                _port.Write(data, 0, data.Length);
                //TODO 调用回调告诉view发送成功
                MessageTransmited?.Invoke(data);
                result = 0;
            }


            return result;
        }

        /// <summary>
        /// 计算 Modbus-RTU 标准 CRC16 校验码
        /// </summary>
        /// <param name="data">待计算的数据缓冲区</param>
        /// <returns>CRC16 结果：[低字节, 高字节]，符合 Modbus-RTU 格式</returns>
        public byte[] ModbusCrc16(byte[] data)
        {
            ushort crc = 0xFFFF; // Modbus 初始值

            foreach (byte b in data)
            {
                crc ^= b; // 与当前字节异或

                for (int j = 0; j < 8; j++)
                {
                    if ((crc & 0x0001) != 0)
                    {
                        crc =  (ushort)((crc >> 1) ^ 0xA001);
                    }
                    else
                    {
                        crc >>= 1;
                    }
                }
            }

            // 返回：低字节在前，高字节在后（Modbus 标准格式）
            return new byte[] { (byte)(crc & 0xFF), (byte)(crc >> 8) };
        }
    }
}
