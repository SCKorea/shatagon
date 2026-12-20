using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SCTool_Redesigned.Global;
using SCTool_Redesigned.Update;
using SCTool_Redesigned.Settings;
using SCTool_Redesigned.Utils;
using Wpf.Ui.Controls;
using Image = System.Windows.Controls.Image;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxResult = System.Windows.MessageBoxResult;

namespace SCTool_Redesigned.Windows
{
    /// <summary>
    /// MainWindow.xaml에 대한 상호 작용 논리
    /// </summary>
    public partial class MainWindow : FluentWindow
    {
        internal static MainWindow UI;

        public enum InstallerMode { install, uninstall, disable };
        public enum MainBtnMode { install, update, launch, reinstall };
        private MainBtnMode _MainBtnState;
        private InstallerMode _installmode;
        private int _PhaseNumber;
        private PrefaceWindow _prologue;
        private ImageBrush _mainBG, _subBG;
        private bool _isMainBgVisible = true;
        private int _currentHubTab = 2;

        public MainWindow()
        {
            UI = this;
            InitializeComponent();

            if (!IsGameInstalled())
            {
                MessageBox.Show(Properties.Resources.MSG_Decs_NoInstall, Properties.Resources.MSG_Title_NoInstall);
                App.Logger.Info("Game isn't installed.");
            }

            Title += " - " + App.Version?.ToString(4);
            _PhaseNumber = 0;
            _prologue = new PrefaceWindow();
            _mainBG = new ImageBrush
            {
                ImageSource = new BitmapImage(new Uri(@"pack://application:,,,/Olisar;component/Resources/BG1.png")),
                Stretch = Stretch.UniformToFill
            };
            _subBG = new ImageBrush
            {
                ImageSource = new BitmapImage(new Uri(@"pack://application:,,,/Olisar;component/Resources/BG0.png")),
                Stretch = Stretch.UniformToFill
            };

            MainBgLayer.Background = _mainBG;
            SubBgLayer.Background = _subBG;
            MainBgLayer.Opacity = 1;

            Phase = 0;
        }

        public int Phase
        {
            get { return _PhaseNumber; }
            set
            {
                switch (_PhaseNumber)   //required some works before Phase progression
                {
                    case 1:     //select launcher language
                        //refresh with new UI language
                        logotitle.Content = Properties.Resources.UI_Title_ProgramTitle;
                        PrevBtn.Content = Properties.Resources.UI_Button_Previous;
                        NextBtn.Content = Properties.Resources.UI_Button_Next;
                        UninstallBtn.Content = Properties.Resources.UI_Button_RemoveLocalization;
                        VariantBtn.Content = Properties.Resources.UI_Button_ChangeVariant;
                        DisableBtn.Content = Properties.Resources.UI_Button_DisableLocalization;
                        Menu_patchnote.Content = Properties.Resources.UI_Tab_Main_ReleaseNote;
                        Menu_qna.Content = Properties.Resources.UI_Tab_Main_Qna;
                        Menu_credit.Content = Properties.Resources.UI_Tab_Main_Credit;

                        break;

                    case 2:
                        logoCanvas.SetValue(Grid.ColumnSpanProperty, 1);
                        logotitle.SetValue(Grid.ColumnSpanProperty, 1);

                        break;

                    case 3: //main Install
                        SetLink();

                        break;

                    case 4: //select dir
                        if (string.IsNullOrWhiteSpace(App.Settings.GameFolder))
                        {
                            MessageBox.Show("게임이 설치된 폴더를 선택하십시오.", "게임 설치 폴더 선택", MessageBoxButton.OK, MessageBoxImage.Error);
                            return;
                        }

                        break;

                    case 5: //select game mode
                        if (string.IsNullOrWhiteSpace(App.SelectedGameMode))
                        {
                            MessageBox.Show("설치된 게임 버전을 선택하십시오.", "설치된 게임 버전 선택", MessageBoxButton.OK, MessageBoxImage.Error);
                            return;
                        }

                        break;

                    case 6:  //select Version
                        if (!RepositoryManager.IsAvailable())
                        {
                            MessageBox.Show(Properties.Resources.MSG_Desc_InvalidAccess,
                                Properties.Resources.MSG_Title_GeneralError, MessageBoxButton.OK, MessageBoxImage.Error);

                            return;
                        }

                        if (value == 6 && !App.Settings.AcceptInstallWarning)
                        {
                            var dialogResult = MessageBox.Show(Properties.Resources.MSG_Desc_InstallWarning,
                                Properties.Resources.MSG_Title_GeneralWarning, MessageBoxButton.YesNo,
                                MessageBoxImage.Warning, MessageBoxResult.Yes);

                            if (dialogResult != MessageBoxResult.Yes)
                            {
                                return;
                            }

                            App.Settings.AcceptInstallWarning = true;
                            App.SaveAppSettings();
                        }
                        break;
                }

                int previousPhase = _PhaseNumber;
                int direction = value > previousPhase ? 1 : (value < previousPhase ? -1 : 0);

                _PhaseNumber = value;
                NextBtn.IsEnabled = true;
                UiMotion.SetOpacityImmediate(NextBtn, 1.0);
                VariantBtn.Visibility = Visibility.Hidden;
                UpdateStepIndicator(value);

                switch (value)
                {
                    case 0:     //launcher update
                        Hide();
                        _prologue.SetPage(new Pages.updatePatcher());
                        _prologue.Show();

                        break;

                    case 1:     //select launcher language
                        if (string.IsNullOrWhiteSpace(App.Settings.ToolLanguage) == false)
                        {
                            Phase = 2;
                            break;
                        }

                        Hide();
                        _prologue.SetPage(new Pages.selectLang());
                        _prologue.Show();

                        break;

                    case 2: //select patch Language
                        DoNotCloseMainWindow = true;
                        _prologue.Close();
                        SetMainBackground(true, instant: true);
                        Show();

                        if (string.IsNullOrWhiteSpace(App.Settings.GameLanguage) == false)
                        {
                            if (!RepositoryManager.SetTargetRepository())
                            {
                                MessageBox.Show(Properties.Resources.MSG_Desc_InvalidAccess, Properties.Resources.MSG_Title_GeneralError, MessageBoxButton.OK, MessageBoxImage.Error);
                            }
                            else
                            {
                                App.SaveAppSettings();
                            }

                            Phase = 3;

                            break;
                        }

                        SetFrameContent(left: null, right: null, all: new Pages.selectPatchLang());
                        logoCanvas.Visibility = Visibility.Visible;
                        logotitle.Visibility = Visibility.Visible;
                        logoCanvas.SetValue(Grid.ColumnSpanProperty, 2);
                        logotitle.SetValue(Grid.ColumnSpanProperty, 2);
                        logotitle.Content = Properties.Resources.UI_Desc_Welcome;
                        InstallBtn.Visibility = Visibility.Hidden;
                        UninstallBtn.Visibility = Visibility.Hidden;
                        DisableBtn.Visibility = Visibility.Hidden;
                        NextBtn.Visibility = Visibility.Hidden;
                        PrevBtn.Visibility = Visibility.Hidden;
                        SetHubControlsVisible(false);
                        UiMotion.AnimateFadeIn(frame_all, 200, 10);

                        break;

                    case 3: //main Install
                        SetMainBackground(true, instant: previousPhase <= 2);
                        SetFrameContent(left: null, right: new Pages.mainNotes(2), all: null);
                        logoCanvas.Visibility = Visibility.Visible;
                        logotitle.Visibility = Visibility.Visible;
                        logotitle.Content = Properties.Resources.UI_Title_ProgramTitle;
                        InstallBtn.Visibility = Visibility.Visible;
                        NextBtn.Visibility = Visibility.Hidden;
                        PrevBtn.Visibility = Visibility.Hidden;
                        SetHubControlsVisible(true);
                        SelectHubTab(2, instant: true);
                        SetLink();

                        UiMotion.AnimateFadeIn(frame_right, 230, offsetY: 0, delayMs: 0, offsetX: 16);
                        UiMotion.AnimateFadeIn(InstallBtn, 210, offsetY: 6, delayMs: 35);

                        SetInstallbtnLabel();

                        break;

                    case 4: //select Dir
                        SetMainBackground(false);
                        SetFrameContent(left: null, right: null, all: new Pages.selectDir());
                        logoCanvas.Visibility = Visibility.Hidden;
                        logotitle.Visibility = Visibility.Hidden;
                        InstallBtn.Visibility = Visibility.Hidden;
                        UninstallBtn.Visibility = Visibility.Hidden;
                        DisableBtn.Visibility = Visibility.Hidden;
                        NextBtn.Visibility = (App.Settings.GameFolder == null) ? Visibility.Hidden : Visibility.Visible;
                        NextBtn.Content = Properties.Resources.UI_Button_Next;
                        PrevBtn.Visibility = Visibility.Visible;
                        PrevBtn.Content = Properties.Resources.UI_Button_Previous;
                        SetHubControlsVisible(false);
                        UiMotion.AnimatePageEntrance(frame_all, direction);

                        break;

                    case 5: //select installed game mode
                        SetMainBackground(false);
                        SetFrameContent(left: null, right: null, all: new Pages.selectMode(_installmode));
                        logoCanvas.Visibility = Visibility.Hidden;
                        logotitle.Visibility = Visibility.Hidden;
                        InstallBtn.Visibility = Visibility.Hidden;
                        UninstallBtn.Visibility = Visibility.Hidden;
                        DisableBtn.Visibility = Visibility.Hidden;
                        NextBtn.Visibility = (App.Settings.GameFolder == null) ? Visibility.Hidden : Visibility.Visible;
                        NextBtn.Content = Properties.Resources.UI_Button_Next;
                        PrevBtn.Visibility = Visibility.Visible;
                        PrevBtn.Content = Properties.Resources.UI_Button_Previous;
                        SetHubControlsVisible(false);
                        UiMotion.AnimatePageEntrance(frame_all, direction);

                        break;

                    case 6: //select Version
                        NextBtn.IsEnabled = false;
                        UiMotion.SetOpacityImmediate(NextBtn, 0.4);
                        SetMainBackground(false);
                        SetFrameContent(left: null, right: null, all: new Pages.selectVersion());
                        logoCanvas.Visibility = Visibility.Hidden;
                        logotitle.Visibility = Visibility.Hidden;
                        InstallBtn.Visibility = Visibility.Hidden;
                        UninstallBtn.Visibility = Visibility.Hidden;
                        DisableBtn.Visibility = Visibility.Hidden;
                        NextBtn.Visibility = Visibility.Visible;
                        NextBtn.Content = RepositoryManager.GetLocalizationSource().HasVariant
                            ? Properties.Resources.UI_Button_Next : Properties.Resources.UI_Button_Install;
                        PrevBtn.Visibility = Visibility.Visible;
                        PrevBtn.Content = Properties.Resources.UI_Button_Previous;
                        SetHubControlsVisible(false);
                        UiMotion.AnimatePageEntrance(frame_all, direction);

                        break;

                    case 7: //select variant
                        NextBtn.IsEnabled = false;
                        UiMotion.SetOpacityImmediate(NextBtn, 0.4);
                        SetMainBackground(false);
                        SetFrameContent(left: null, right: null, all: new Pages.selectVariant());
                        logoCanvas.Visibility = Visibility.Hidden;
                        logotitle.Visibility = Visibility.Hidden;
                        InstallBtn.Visibility = Visibility.Hidden;
                        UninstallBtn.Visibility = Visibility.Hidden;
                        DisableBtn.Visibility = Visibility.Hidden;
                        NextBtn.Visibility = Visibility.Visible;
                        NextBtn.Content = Properties.Resources.UI_Button_Install;
                        PrevBtn.Visibility = Visibility.Visible;
                        PrevBtn.Content = Properties.Resources.UI_Button_Previous;
                        SetHubControlsVisible(false);
                        UiMotion.AnimatePageEntrance(frame_all, direction);

                        break;

                    case 8: //installing
                        SetMainBackground(false);
                        SetFrameContent(left: null, right: null, all: new Pages.installProgress(_installmode));
                        logoCanvas.Visibility = Visibility.Hidden;
                        logotitle.Visibility = Visibility.Hidden;
                        InstallBtn.Visibility = Visibility.Hidden;
                        UninstallBtn.Visibility = Visibility.Hidden;
                        DisableBtn.Visibility = Visibility.Hidden;
                        NextBtn.Visibility = Visibility.Hidden;
                        PrevBtn.Visibility = Visibility.Visible;
                        PrevBtn.Content = Properties.Resources.UI_Button_Cancel;
                        SetHubControlsVisible(false);
                        UiMotion.AnimatePageEntrance(frame_all, direction);

                        break;

                    case 9: //installComplete
                        SetMainBackground(false);
                        SetFrameContent(left: null, right: null, all: new Pages.installComplete(_installmode));
                        logoCanvas.Visibility = Visibility.Hidden;
                        logotitle.Visibility = Visibility.Hidden;
                        InstallBtn.Visibility = Visibility.Hidden;
                        UninstallBtn.Visibility = Visibility.Hidden;
                        DisableBtn.Visibility = Visibility.Hidden;
                        NextBtn.Visibility = Visibility.Visible;
                        NextBtn.Content = Properties.Resources.UI_Button_Return;
                        PrevBtn.Visibility = Visibility.Visible;
                        PrevBtn.Content = Properties.Resources.UI_Button_Quit;
                        SetHubControlsVisible(false);
                        UiMotion.AnimatePageEntrance(frame_all, direction);

                        break;

                    case 10:
                        Application.Current.Shutdown();

                        break;

                    default:
                        throw new Exception(value.ToString() + " Phase is not exist");
                }
            }
        }

        private void SetFrameContent(object? left, object? right, object? all)
        {
            ApplyFrame(frame_left, left);
            ApplyFrame(frame_right, right);
            ApplyFrame(frame_all, all);
        }

        private static void ApplyFrame(Frame frame, object? content)
        {
            frame.Content = content;
            bool active = content != null;
            frame.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            frame.IsHitTestVisible = active;
        }

        private void SetMainBackground(bool showMain, bool instant = false)
        {
            if (_isMainBgVisible == showMain && !instant)
                return;

            _isMainBgVisible = showMain;
            double targetOpacity = showMain ? 1.0 : 0.0;

            if (instant)
            {
                MainBgLayer.BeginAnimation(UIElement.OpacityProperty, null);
                MainBgLayer.Opacity = targetOpacity;
            }
            else
            {
                UiMotion.AnimateOpacity(MainBgLayer, targetOpacity, 280);
            }
        }

        private void SetHubControlsVisible(bool visible)
        {
            var vis = visible ? Visibility.Visible : Visibility.Hidden;
            CommunityPanel.IsEnabled = visible;
            CommunityPanel.Visibility = vis;
            MenuTabsContainer.IsEnabled = visible;
            MenuTabsContainer.Visibility = vis;
        }

        private void SelectHubTab(int idx, bool instant = false)
        {
            _currentHubTab = idx;
            Menu_patchnote.IsChecked = idx == 0;
            Menu_qna.IsChecked = idx == 1;
            Menu_credit.IsChecked = idx == 2;

            const double colWidth = 108.0;
            const double indicatorWidth = 68.0;
            double targetX = idx * colWidth + (colWidth - indicatorWidth) / 2.0;
            UiMotion.AnimateTabIndicator(TabIndicator, targetX, indicatorWidth, instant);
        }

        private void UpdateStepIndicator(int phase)
        {
            if (phase < 4 || phase > 9)
            {
                StepIndicatorHost.Visibility = Visibility.Collapsed;
                return;
            }

            bool hasVariant = _installmode == InstallerMode.install && RepositoryManager.GetLocalizationSource().HasVariant;
            int totalSteps = _installmode == InstallerMode.install ? (hasVariant ? 5 : 4) : 3;
            int currentStep = phase switch
            {
                4 => 0,
                5 => 1,
                6 => 2,
                7 => 3,
                8 or 9 => totalSteps - 1,
                _ => 0
            };

            StepIndicatorHost.Visibility = Visibility.Visible;
            StepDotsPanel.Children.Clear();

            var activeBrush = (Brush)FindResource("KeyPointHoverBrush");
            var doneBrush = new SolidColorBrush(Color.FromArgb(0x99, 0xB8, 0x4C, 0xE0));
            var idleBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xDC, 0xE8, 0xF5));

            for (int i = 0; i < totalSteps; i++)
            {
                bool isActive = i == currentStep;
                bool isDone = i < currentStep;

                var segment = new Border
                {
                    Height = 3,
                    Width = isActive ? 34 : 14,
                    CornerRadius = new CornerRadius(1.5),
                    Margin = new Thickness(i == 0 ? 0 : 6, 0, 0, 0),
                    Background = isActive ? activeBrush : (isDone ? doneBrush : idleBrush)
                };

                if (isActive)
                {
                    var growAnim = new DoubleAnimation(14, 34, TimeSpan.FromMilliseconds(220))
                    {
                        EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut }
                    };
                    segment.BeginAnimation(FrameworkElement.WidthProperty, growAnim);
                }

                StepDotsPanel.Children.Add(segment);
            }
        }

        private void SetLink()
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(delegate
            {
                Community_link1.Source = Base64ToImage(Properties.Resources.UI_Button_Image_Community_1).Source;
                CommunityBtn1.ToolTip = Properties.Resources.UI_Button_Tooltip_Community_1;
                Community_link2.Source = Base64ToImage(Properties.Resources.UI_Button_Image_Community_2).Source;
                CommunityBtn2.ToolTip = Properties.Resources.UI_Button_Tooltip_Community_2;
            }));
        }

        private void NextBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!NextBtn.IsEnabled) return;
            switch (Phase)
            {
                case 5:
                    if (_installmode == InstallerMode.install)
                    {
                        Phase++;
                        break;
                    }

                    Phase = 8;
                    break;

                case 6:
                    Phase = _installmode == InstallerMode.install && RepositoryManager.GetLocalizationSource().HasVariant ? 7 : 8;
                    break;

                case 7:
                    if (frame_all.Content is Pages.selectVariant && RepositoryManager.FeatureSelectionReady)
                        Phase = 8;
                    break;

                case 8:
                    if (_installmode == InstallerMode.install)
                    {
                        Phase++;
                        break;
                    }

                    Phase = 9;
                    break;

                case 9:
                    Phase = 3;
                    break;

                default:
                    Phase++;
                    break;
            }
        }

        internal void SetVersionSelectionAvailable(bool available)
        {
            if (Phase != 6) return;
            NextBtn.IsEnabled = available;
            UiMotion.AnimateOpacity(NextBtn, available ? 1.0 : 0.4, 150);
        }

        internal void SetFeatureSelectionAvailable(bool available)
        {
            if (Phase != 7) return;
            NextBtn.IsEnabled = available;
            UiMotion.AnimateOpacity(NextBtn, available ? 1.0 : 0.4, 150);
        }

        private void PrevBtn_Click(object sender, RoutedEventArgs e)
        {
            switch (Phase)
            {
                case 5:
                    if (_installmode == InstallerMode.install)
                    {
                        Phase--;
                        break;
                    }

                    Phase = 4;
                    break;

                case 7:
                    Phase = 6;
                    break;

                case 8:
                    if (_installmode == InstallerMode.install)
                    {
                        if (frame_all.Content is Pages.installProgress progress && !progress.CancelDownload())
                            break;
                        Phase = RepositoryManager.GetLocalizationSource().HasVariant ? 7 : 6;
                        break;
                    }

                    Phase = 5;
                    break;

                case 9:
                    Phase = 3;
                    break;

                default:
                    Phase--;
                    break;
            }
        }

        internal bool DoNotCloseMainWindow = false;

        internal void Quit()
        {
            App.Close();
        }

        private void Quit(object? sender, EventArgs e)
        {
            Quit();
        }

        private void InstallBtn_Click(object sender, RoutedEventArgs e)
        {
            if (App.IsRunGame())
            {
                MessageBox.Show(Properties.Resources.MSG_Decs_TurnOffGame, Properties.Resources.MSG_Title_TurnOffGame);
            }

            if (_MainBtnState != MainBtnMode.launch)
            {
                _installmode = InstallerMode.install;
                Phase = 4;
            }
            else
            {
                App.RunLauncher();
            }
        }

        private void UninstallBtn_Click(object sender, RoutedEventArgs e)
        {
            if (App.IsRunGame())
            {
                MessageBox.Show(Properties.Resources.MSG_Decs_TurnOffGame, Properties.Resources.MSG_Title_TurnOffGame);
            }

            _installmode = InstallerMode.uninstall;
            Phase = 4;
        }

        private void VariantBtn_Click(object sender, RoutedEventArgs e)
        {
            _installmode = InstallerMode.install;
            Phase = 4;
        }

        private void DisableBtn_Click(object sender, RoutedEventArgs e)
        {
            // TODO
        }

        private void Open_Community_1(object sender, RoutedEventArgs e) => Process.Start(new ProcessStartInfo
        {
            FileName = Properties.Resources.UI_Button_Link_Community_1,
            UseShellExecute = true
        });

        private void Open_Community_2(object sender, RoutedEventArgs e) => Process.Start(new ProcessStartInfo
        {
            FileName = Properties.Resources.UI_Button_Link_Community_2,
            UseShellExecute = true
        });

        private Image Base64ToImage(string image)
        {
            Image img = new Image();
            byte[] binaryData = Convert.FromBase64String(image);
            BitmapImage bi = new BitmapImage();

            bi.BeginInit();
            using (bi.StreamSource = new MemoryStream(binaryData))
            {
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.EndInit();

                img.Source = bi;
            }

            return img;
        }

        private void Menu_patchnote_Click(object sender, RoutedEventArgs e)
        {
            int dir = 0 - _currentHubTab;
            SelectHubTab(0);
            if (frame_right.Content is Pages.mainNotes notes)
                notes.set_note(0, dir);
        }

        private void Menu_qna_Click(object sender, RoutedEventArgs e)
        {
            int dir = 1 - _currentHubTab;
            SelectHubTab(1);
            if (frame_right.Content is Pages.mainNotes notes)
                notes.set_note(1, dir);
        }

        private void Menu_credit_Click(object sender, RoutedEventArgs e)
        {
            int dir = 2 - _currentHubTab;
            SelectHubTab(2);
            if (frame_right.Content is Pages.mainNotes notes)
                notes.set_note(2, dir);
        }

        private void SetInstallbtnLabel()
        {
            Task.Run(() =>
            {
                List<string> installed = [];
                List<string> update = [];
                List<string> mismatch = [];
                var release = RepositoryManager.GetInfos(false);
                var gameFolder = App.Settings.GameFolder;

                List<string> installedGameFolders = [];

                if (!string.IsNullOrEmpty(gameFolder))
                {
                    installedGameFolders = GameFolderManager.GetInstalledFolder(gameFolder);
                }

                App.Logger.Info("Installed Game Mode");
                App.Logger.Info(string.Join(", ", [.. installedGameFolders]));

                var installData = App.Settings.GetLocalizationSettings();
                var releasedVersion = release.FirstOrDefault();

                foreach (var mode in installedGameFolders)
                {
                    var installation = installData.Installations.Find(installation => installation.Mode == mode);

                    if (installation == null)
                    {
                        // Registering patch that actually exist but are not registered
                        var userCfgPath = Path.Combine(gameFolder, mode, "user.cfg");

                        if (!PatchLanguageManager.IsEnabled(userCfgPath))
                        {
                            continue;
                        }

                        installation = new LocalizationInstallation(mode, "", UpdateRepositoryType.GitHub)
                        {
                            IsEnabled = true
                        };

                        RepositoryManager.SetInstallationRepository(installation);
                        App.SaveAppSettings();
                    }

                    var installedVersion = installation.InstalledVersion;

                    var matchesLatest = releasedVersion != null &&
                        (!string.IsNullOrEmpty(installation.InstalledTag)
                            ? installation.InstalledTag.Equals(releasedVersion.TagName, StringComparison.Ordinal)
                            : installedVersion.Equals(releasedVersion.Name, StringComparison.Ordinal));
                    if (releasedVersion != null && !matchesLatest)
                    {
                        update.Add(mode);
                    }

                    var LanguageName = App.Settings.GetOfficialLanauages()[App.Settings.GameLanguage];
                    var localizationFile = Path.Combine(gameFolder, mode, "data", "Localization", LanguageName, "global.ini");
                    var userConfig = Path.Combine(gameFolder, mode, "user.cfg");
                    var existLocalizationFile = File.Exists(localizationFile);
                    var existUserConfig = File.Exists(userConfig);
                    var isEnablePatchUserConfig = false;

                    if (existUserConfig)
                    {
                        isEnablePatchUserConfig = PatchLanguageManager.IsEnabled(userConfig);
                    }

                    if (installation.IsEnabled && isEnablePatchUserConfig)
                    {
                        if (existLocalizationFile == true)
                        {
                            installed.Add(mode);
                        }

                        if (existLocalizationFile == false)
                        {
                            mismatch.Add(mode);
                        }
                    }
                }

                App.Logger.Info("Installation Status");
                App.Logger.Info($"Installed: {installed.Count} | Mismatch: {mismatch.Count} | Update: {update.Count}");

                _MainBtnState = MainBtnMode.install;

                if (installedGameFolders.Count == installed.Count && installed.Count > 0 && mismatch.Count == 0 && update.Count == 0)
                {
                    _MainBtnState = MainBtnMode.launch;
                }

                if (mismatch.Count > 0)
                {
                    App.Logger.Info($"Mismatch: {string.Join(", ", [.. mismatch])}");

                    _MainBtnState = MainBtnMode.reinstall;
                }

                if (update.Count > 0)
                {
                    App.Logger.Info($"Update: {string.Join(", ", [.. update])}");

                    _MainBtnState = MainBtnMode.update;
                }

                Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(delegate
                {
                    if (Phase != 3)
                        return;

                    switch (_MainBtnState)
                    {
                        case MainBtnMode.install:
                            InstallBtn.Content = Properties.Resources.UI_Button_InstallLocalization;
                            break;
                        case MainBtnMode.update:
                            InstallBtn.Content = Properties.Resources.UI_Button_UpdateLocalization;
                            break;
                        case MainBtnMode.launch:
                            InstallBtn.Content = Properties.Resources.UI_Button_LaunchGame;
                            break;
                        case MainBtnMode.reinstall:
                            InstallBtn.Content = Properties.Resources.UI_Button_ReInstallLocalization;
                            break;
                    }

                    if (installed.Count > 0)
                    {
                        UninstallBtn.Visibility = Visibility.Visible;
                        UiMotion.AnimateFadeIn(UninstallBtn, 190, 6);

                        if (RepositoryManager.GetLocalizationSource().HasVariant)
                        {
                            VariantBtn.Visibility = Visibility.Visible;
                            UiMotion.AnimateFadeIn(VariantBtn, 220, 8);
                        }
                        else
                        {
                            VariantBtn.Visibility = Visibility.Hidden;
                        }
                    }
                }));
            });
        }

        private bool IsGameInstalled()
        {
            return !string.IsNullOrEmpty(GameLauncherManager.GetInstalledPath()) && Directory.Exists(App.LocalappDir);
        }
    }
}
