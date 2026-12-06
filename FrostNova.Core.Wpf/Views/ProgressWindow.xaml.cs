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

namespace FrostNova.Core.Wpf.Views
{
    /// <summary>
    /// Code-behind for <c>ProgressWindow.xaml</c>. Displays a progress bar and status message.
    /// </summary>
    public partial class ProgressWindow : Window
    {
        public ProgressWindow()
        {
            InitializeComponent();
            // 配色を現在のテーマに合わせる(既定は明色＝従来の見た目)。
            // WindowStyle="None" でタイトルバーが無いので、DWM 側の指定は不要。
            Theming.FrostNovaTheme.Attach(this);
        }
    }
}
