using System.ComponentModel;
using System.Windows;
using Testbench.ViewModels;

namespace Testbench
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();

            // 高 DPI / 小屏时按工作区自适应，避免窗口超出屏幕被裁切。
            var workArea = SystemParameters.WorkArea;
            Width = Math.Min(Width, Math.Max(MinWidth, workArea.Width - 24));
            Height = Math.Min(Height, Math.Max(MinHeight, workArea.Height - 24));
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (DataContext is MainWindowViewModel vm)
            {
                vm.operationViewModel?.Dispose();
            }
            base.OnClosing(e);
        }
    }
}
