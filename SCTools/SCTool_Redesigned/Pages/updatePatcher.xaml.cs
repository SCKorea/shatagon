using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SCTool_Redesigned.Update;
using SCTool_Redesigned.Utils;

namespace SCTool_Redesigned.Pages
{
    /// <summary>
    /// updatePatcher.xaml에 대한 상호 작용 논리
    /// </summary>
    public partial class updatePatcher : Page
    {
        private readonly CustomApplicationUpdater _updater;
        private readonly CancellationTokenSource _cancellationToken = new();

        public updatePatcher()
        {
            InitializeComponent();
            _updater = new CustomApplicationUpdater(GetUpdateRepository(), App.ExecutableDir!, new CustomPackageVerifier());
            Unloaded += Page_Unloaded;
            _ = TryUpdateAsync();
        }

        private void Page_Unloaded(object sender, RoutedEventArgs e)
        {
            _cancellationToken.Cancel();
            _cancellationToken.Dispose();
            _updater.Dispose();
        }

        private async Task TryUpdateAsync()
        {
            var restarting = false;
            try
            {
#if (!DEBUG)
                App.Logger.Info("Check for program updates.");

                var token = _cancellationToken.Token;
                var availableUpdate = await _updater.CheckForUpdateVersionAsync(token);

                UiMotion.SetProgressImmediate(ProgBar, ProgBar.Minimum);

                if (availableUpdate != null)
                {
                    App.Logger.Info("Program is not the latest version.");
                    App.Logger.Info("New Version found: " + availableUpdate.GetVersion());
                    App.Logger.Info("Current Version: " + App.Version?.ToString(4));

                    var downloadDialogAdapter = new DownloadProgressDialogAdapter(this);
                    var filePath = await _updater.DownloadVersionAsync(availableUpdate, token, downloadDialogAdapter);
                    var result = await _updater.ApplyUpdateAsync(availableUpdate, filePath, token);

                    if (result == InstallUpdateStatus.Success)
                    {
                        restarting = true;
                        Windows.MainWindow.UI.Quit();
                        return;
                    }

                    App.Logger.Error($"Failed to apply self-update: {result}");
                    MessageBox.Show(Properties.Resources.MSG_Desc_ApplicationUpdateFailed, App.Name);
                    return;
                }

                UiMotion.SetProgressImmediate(ProgBar, ProgBar.Maximum);
                App.Logger.Info("Program is the latest version.");
#else
                await Task.CompletedTask;
#endif
            }
            catch (OperationCanceledException)
            {
                App.Logger.Info("Program update check canceled.");
            }
            catch (HttpRequestException exception)
            {
                App.Logger.Error(exception, "Network error while updating application.");
                MessageBox.Show($"{Properties.Resources.Localization_Download_ErrorTitle}\n{exception.Message}", Properties.Resources.Localization_Update_ErrorTitle);
            }
            catch (Exception exception)
            {
                App.Logger.Error(exception, "Unexpected error while updating application.");
                MessageBox.Show($"{Properties.Resources.MSG_Title_GeneralError}:{exception.Message}", Properties.Resources.Localization_Update_ErrorTitle);
            }
            finally
            {
                if (!restarting)
                {
                    NextPhase();
                }
            }
        }

        private static IUpdateRepository GetUpdateRepository()
        {
            const string repository = "SCKorea/Shatagon";
            var updateRepository = new ApplicationUpdateRepository(HttpNetClient.Client, App.Name ?? "Olisar", repository)
            {
                AllowPreReleases = false
            };
            updateRepository.SetCurrentVersion(App.Version?.ToString(4) ?? "0.0.0.0");
            return updateRepository;
        }

        private static void NextPhase()
        {
            Windows.MainWindow.UI.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(delegate
            {
                Windows.MainWindow.UI.Phase++;
            }));
        }
    }

    public class DownloadProgressDialogAdapter : IDownloadProgress
    {
        private const long UiUpdateIntervalMs = 33;
        private long _totalContentSize;
        private long _downloadedSize;
        private long _lastUiUpdateTick;
        private readonly updatePatcher _dialog;

        public DownloadProgressDialogAdapter(updatePatcher dialog)
        {
            _dialog = dialog;
        }

        public void ReportContentSize(long value)
        {
            _totalContentSize = value;
            _downloadedSize = 0;
            _lastUiUpdateTick = 0;
            UpdateDialogTaskInfo(force: true);
        }

        public void ReportDownloadedSize(long value)
        {
            _downloadedSize = value;
            long total = _totalContentSize;
            bool force = value <= 0 || (total > 0 && value >= total);
            UpdateDialogTaskInfo(force);
        }

        private void UpdateDialogTaskInfo(bool force)
        {
            long now = Environment.TickCount64;
            if (!force && now - _lastUiUpdateTick < UiUpdateIntervalMs)
                return;
            _lastUiUpdateTick = now;

            var downloaded = _downloadedSize;
            var total = _totalContentSize;
            void Update()
            {
                var downloadSizeMBytes = (float)downloaded / (1024 * 1024);
                _dialog.ProgBar.IsIndeterminate = total <= 0;
                if (total > 0)
                {
                    UiMotion.AnimateProgress(_dialog.ProgBar, downloaded * _dialog.ProgBar.Maximum / total, 140);
                    var contentSizeMBytes = (float)total / (1024 * 1024);
                    _dialog.DescText.Content = $"{downloadSizeMBytes:0.00} MB / {contentSizeMBytes:0.00} MB";
                }
                else
                {
                    _dialog.DescText.Content = $"{downloadSizeMBytes:0.00} MB";
                }
            }

            if (_dialog.Dispatcher.CheckAccess())
                Update();
            else if (!_dialog.Dispatcher.HasShutdownStarted)
                _dialog.Dispatcher.BeginInvoke(new Action(Update));
        }
    }
}
