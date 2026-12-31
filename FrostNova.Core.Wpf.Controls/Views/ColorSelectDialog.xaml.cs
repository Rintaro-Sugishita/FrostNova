using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace FrostNova.Core.Wpf.Controls.Views
{
    /// <summary>
    /// ColorSelectDialog.xaml の相互作用ロジック
    /// </summary>
    public partial class ColorSelectDialog : Window
    {
        public ColorSelectDialog()
        {
            InitializeComponent();
            FrostNova.Core.Wpf.Theming.FrostNovaTheme.Attach(this);
        }
    }
}
