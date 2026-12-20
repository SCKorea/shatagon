using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SCTool_Redesigned.Update;
using SCTool_Redesigned.Utils;

namespace SCTool_Redesigned.Pages
{
    /// <summary>
    /// selectVersion.xaml에 대한 상호 작용 논리
    /// </summary>
    public partial class selectVersion : Page
    {
        private bool _isLoading;

        public selectVersion()
        {
            App.Logger.Info("Opens the game localization version selection window.");

            InitializeComponent();
            Loaded += async (_, _) => await LoadVersionsAsync(animateSpin: false);
        }

        private async void RefreshBtn_Click(object sender, RoutedEventArgs e)
        {
            await LoadVersionsAsync(animateSpin: true);
        }

        private async Task LoadVersionsAsync(bool animateSpin)
        {
            if (_isLoading)
                return;

            _isLoading = true;
            RefreshBtn.IsEnabled = false;
            VersionSelectListBox.IsEnabled = false;
            LoadingPanel.Visibility = Visibility.Visible;

            if (animateSpin)
                UiMotion.SpinOnce(RefreshIcon);

            try
            {
                var infos = await Task.Run(() => RepositoryManager.GetInfos(false).ToList());
                VersionSelectListBox.ItemsSource = infos;
                if (infos.Count > 0)
                {
                    VersionSelectListBox.SelectedIndex = 0;
                    UiMotion.PulseConfirm(VersionSelectListBox);
                }
            }
            finally
            {
                LoadingPanel.Visibility = Visibility.Collapsed;
                VersionSelectListBox.IsEnabled = true;
                RefreshBtn.IsEnabled = true;
                _isLoading = false;
            }
        }

        private void VersionSelectListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var version = VersionSelectListBox.SelectedValue;

            if (version == null)
            {
                return;
            }

            var versionName = VersionSelectListBox.SelectedValue.ToString();
            var gameMode = App.SelectedGameMode;

            if (string.IsNullOrEmpty(versionName) || string.IsNullOrEmpty(gameMode))
            {
                App.Logger.Info("Not found version or game mode");
                return;
            }

            RepositoryManager.SetTargetInstallation(gameMode, versionName, (UpdateInfo)VersionSelectListBox.SelectedItem);
            App.Logger.Info("Game localization version selected.");
        }
    }
}
