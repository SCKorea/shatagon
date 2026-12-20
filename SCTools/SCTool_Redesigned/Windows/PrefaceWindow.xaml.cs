using System;
using System.Windows;
using System.Windows.Controls;
using SCTool_Redesigned.Utils;
using Wpf.Ui.Controls;

namespace SCTool_Redesigned.Windows
{
    /// <summary>
    /// preface.xaml에 대한 상호 작용 논리
    /// </summary>
    public partial class PrefaceWindow : FluentWindow
    {
        public PrefaceWindow()
        {
            InitializeComponent();

            Closed += PrefaceWindow_Closed;
        }

        public void SetPage(Page page)
        {
            ContentFrame.Content = page;
            UiMotion.AnimateFadeIn(ContentFrame, 180, 6);
        }

        private void PrefaceWindow_Closed(object? sender, EventArgs e)
        {
            if (!MainWindow.UI.DoNotCloseMainWindow)
            {
                MainWindow.UI.Quit();
            }
        }
    }
}
