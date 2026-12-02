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

        /// <summary>输入框内回车即应用设定，避免只改文本没下发。</summary>
        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || e.OriginalSource is not TextBox box) return;

            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();

            if (DataContext is OperationViewModel vm && vm.ApplyCommand.CanExecute(null))
            {
                vm.ApplyCommand.Execute(null);
            }

            e.Handled = true;
        }
    }
}
