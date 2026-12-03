using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Testbench.ViewModels;

namespace Testbench.Views
{
    /// <summary>
    /// OperationView.xaml 的交互逻辑
    /// </summary>
    public partial class OperationView : UserControl
    {
        public OperationView()
        {
            InitializeComponent();
        }

        private int _ctrlPressCount;
        private long _lastCtrlTick;

        /// <summary>
        /// 输入框内回车即应用设定，避免只改文本没下发；
        /// 另外在主界面连续按 5 次 Ctrl（每次间隔 &lt; 800 ms）展开/隐藏高级设置。
        /// </summary>
        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.LeftCtrl || e.Key == Key.RightCtrl)
            {
                if (!e.IsRepeat)
                {
                    long now = Environment.TickCount64;
                    if (now - _lastCtrlTick > 800) _ctrlPressCount = 0;
                    _lastCtrlTick = now;
                    if (++_ctrlPressCount >= 5)
                    {
                        _ctrlPressCount = 0;
                        if (DataContext is OperationViewModel vm) vm.ToggleAdvancedVisible();
                    }
                }

                // 不吞事件，Ctrl+C / Ctrl+S 等组合键照常工作
                return;
            }

            if (e.Key != Key.Enter || e.OriginalSource is not TextBox box) return;

            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();

            if (DataContext is OperationViewModel vm2 && vm2.ApplyCommand.CanExecute(null))
            {
                vm2.ApplyCommand.Execute(null);
            }

            e.Handled = true;
        }
    }
}
