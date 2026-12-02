using System.Windows.Media;

namespace Testbench.Model
{
    /// <summary>
    /// 一条通讯报文记录：时间、方向、原始内容与解析说明。
    /// </summary>
    public class MessageItem
    {
        /// <summary>时间戳 HH:mm:ss.fff。</summary>
        public string Time { get; set; } = "";

        /// <summary>方向：发送 / 接收。</summary>
        public string Dir { get; set; } = "";

        /// <summary>抓到的原始帧，空格分隔的十六进制。</summary>
        public string Hex { get; set; } = "";

        /// <summary>按 Modbus 功能码解析出的简要说明。</summary>
        public string Decoded { get; set; } = "";

        /// <summary>方向标签文字颜色。</summary>
        public Brush DirColor { get; set; } = Brushes.Gray;

        /// <summary>方向标签底色。</summary>
        public Brush DirBackground { get; set; } = Brushes.Gray;
    }
}
