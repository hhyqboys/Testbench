using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Media;

namespace Testbench.Model
{
    public class MessageItem
    {
        public string Time { get; set; }
        public string Dir { get; set; }
        public string Hex { get; set; }
        public Brush DirColor { get; set; }
    }
}
