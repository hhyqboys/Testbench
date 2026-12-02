using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Testbench.ViewModels
{
    public class ViewModel : INotifyPropertyChanged
    {
        /// <summary>
        /// The flag indicate that the PropertyChangedEvent will be notified or not.
        /// </summary>
        public bool Notify { get; set; }
        /// <summary>
        /// The event handle to notify the property changed.
        /// </summary>
        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>
        /// The default constructor.
        /// </summary>
        public ViewModel() => Notify = true;

        /// <summary>
        /// The method is called by sub-class to notify the view that its view model 
        /// property has been changed.
        /// </summary>
        /// <param name="propertyName"></param>
        protected void OnPropertyChanged([CallerMemberName] String? propertyName = null)
        {
            // Notify the listener that the property has been changed.
            if (Notify)
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
            }
        }

        /// <summary>
        /// Destroy the view model.
        /// </summary>
        public virtual void Dispose()
        {
            // TODO:
        }
    }
}