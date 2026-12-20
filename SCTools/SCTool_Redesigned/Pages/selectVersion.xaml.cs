using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SCTool_Redesigned.Update;
using SCTool_Redesigned.Utils;
using SCTool_Redesigned.Windows;

namespace SCTool_Redesigned.Pages
{
    /// <summary>
    /// selectVersion.xaml에 대한 상호 작용 논리
    /// </summary>
    public partial class selectVersion : Page
    {
        private CancellationTokenSource? _loadCancellation;
        private int _requestNumber;
        private bool _isLoading;

        public selectVersion()
        {
            App.Logger.Info("Opens the game localization version selection window.");

            InitializeComponent();
            Loaded += async (_, _) => await LoadVersionsAsync(animateSpin: false);
            Unloaded += Page_Unloaded;
        }

        private void Page_Unloaded(object sender, RoutedEventArgs e)
        {
            _requestNumber++;
            _loadCancellation?.Cancel();
            _loadCancellation?.Dispose();
            _loadCancellation = null;
            _isLoading = false;
        }

        private async void RefreshBtn_Click(object sender, RoutedEventArgs e)
        {
            await LoadVersionsAsync(animateSpin: true);
        }

        private async Task LoadVersionsAsync(bool animateSpin)
        {
            if (_isLoading)
                return;

            _loadCancellation?.Cancel();
            _loadCancellation?.Dispose();
            _loadCancellation = new CancellationTokenSource();
            var token = _loadCancellation.Token;
            int request = ++_requestNumber;

            _isLoading = true;
            RefreshBtn.IsEnabled = false;
            VersionSelectListBox.IsEnabled = false;
            ErrorText.Visibility = Visibility.Collapsed;
            ErrorText.Text = string.Empty;
            LoadingPanel.Visibility = Visibility.Visible;
            MainWindow.UI.SetVersionSelectionAvailable(false);

            if (animateSpin)
                UiMotion.SpinOnce(RefreshIcon);

            try
            {
                var infos = await Task.Run(() => RepositoryManager.GetInfos(false).ToList(), token);
                token.ThrowIfCancellationRequested();
                if (request != _requestNumber || !IsLoaded || MainWindow.UI.Phase != 6)
                    return;

                VersionSelectListBox.ItemsSource = infos;
                if (infos.Count > 0)
                {
                    VersionSelectListBox.SelectedIndex = 0;
                    UiMotion.PulseConfirm(VersionSelectListBox);
                    MainWindow.UI.SetVersionSelectionAvailable(VersionSelectListBox.SelectedItem != null);
                }
                else
                {
                    ErrorText.Text = Properties.Resources.UI_Desc_NoContent;
                    ErrorText.Visibility = Visibility.Visible;
                    MainWindow.UI.SetVersionSelectionAvailable(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                if (request != _requestNumber || !IsLoaded || token.IsCancellationRequested || MainWindow.UI.Phase != 6)
                    return;

                App.Logger.Error(exception, "Unable to load release list.");
                VersionSelectListBox.ItemsSource = null;
                ErrorText.Text = Properties.Resources.UI_Desc_LoadVersionsFailed;
                ErrorText.Visibility = Visibility.Visible;
                MainWindow.UI.SetVersionSelectionAvailable(false);
            }
            finally
            {
                if (request == _requestNumber)
                {
                    LoadingPanel.Visibility = Visibility.Collapsed;
                    VersionSelectListBox.IsEnabled = VersionSelectListBox.HasItems;
                    RefreshBtn.IsEnabled = true;
                    _isLoading = false;
                }
            }
        }

        private void VersionSelectListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var version = VersionSelectListBox.SelectedValue;

            if (version == null)
            {
                MainWindow.UI.SetVersionSelectionAvailable(false);
                return;
            }

            var versionName = VersionSelectListBox.SelectedValue.ToString();
            var gameMode = App.SelectedGameMode;

            if (string.IsNullOrEmpty(versionName) || string.IsNullOrEmpty(gameMode))
            {
                App.Logger.Info("Not found version or game mode");
                MainWindow.UI.SetVersionSelectionAvailable(false);
                return;
            }

            RepositoryManager.SetTargetInstallation(gameMode, versionName, (UpdateInfo)VersionSelectListBox.SelectedItem);
            MainWindow.UI.SetVersionSelectionAvailable(true);
            App.Logger.Info("Game localization version selected.");
        }
    }
}
