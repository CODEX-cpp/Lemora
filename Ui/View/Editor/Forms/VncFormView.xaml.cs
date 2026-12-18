using System;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Data;
using Lemora.Model.Protocol;

namespace Lemora.View.Editor.Forms
{
    public partial class VncFormView : UserControl
    {
        public VncFormView()
        {
            InitializeComponent();
        }
    }


    public class ConverterEVncQuality : IValueConverter
    {
        /// <summary>order of the list in the editor (from the lightest to the best); the saved numbers do not follow it, the old ones keep their value</summary>
        private static readonly VNC.EVncQuality[] Order = { VNC.EVncQuality.Auto, VNC.EVncQuality.Minimum, VNC.EVncQuality.Low, VNC.EVncQuality.Medium, VNC.EVncQuality.Good, VNC.EVncQuality.High };

        public object Convert(object? value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            if (value == null)
                return Order.Length;   // last item: "different options" (editing several connections together)
            return Array.IndexOf(Order, (VNC.EVncQuality)value);
        }

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            var i = int.Parse(value.ToString() ?? "0");
            return i >= 0 && i < Order.Length ? Order[i] : Binding.DoNothing;
        }
    }

    public class ConverterEVncWindowResizeMode : IValueConverter
    {
        #region IValueConverter members  
        public object Convert(object? value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            if (value == null)
                return Enum.GetValues(typeof(VNC.EVncWindowResizeMode)).Cast<int>().Max() + 1;
            return ((int)((VNC.EVncWindowResizeMode)value)).ToString();
        }

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            return (VNC.EVncWindowResizeMode)(int.Parse(value.ToString() ?? "0"));
        }
        #endregion
    }

}
