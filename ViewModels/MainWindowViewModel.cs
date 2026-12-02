using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Testbench.ViewModels
{
    class MainWindowViewModel: ViewModel
    {

        public OperationViewModel operationViewModel { get; set; }

        public MainWindowViewModel(OperationViewModel operationViewModel)
        {
            this.operationViewModel = operationViewModel;
        }
    }
}
