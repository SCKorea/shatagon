using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using System.Xaml;
using Markdig;
using Markdig.Wpf;
using SCTool_Redesigned.Utils;

namespace SCTool_Redesigned.Pages
{
    /// <summary>
    /// mainNotes.xaml에 대한 상호 작용 논리
    /// </summary>
    public partial class mainNotes : Page
    {
        internal static mainNotes UI;
        private int _loadGeneration;
        private int _transitionDirection;

        public mainNotes(int idx)
        {
            UI = this;

            InitializeComponent();
            LoadingText.Text = Properties.Resources.UI_Desc_BringingMarkdown.Replace("**", "").Trim();
            set_note(idx, 0);
        }

        public void set_note(int idx, int direction = 0)
        {
            _transitionDirection = direction;

            switch (idx)
            {
                case 0: //patchnote
                    ShowReleasesNote();
                    break;

                case 1: //qna
                    ShowMarkdownDocument("QNA.md");
                    break;

                case 2: //credit
                    ShowMarkdownDocument("CREDIT.md");
                    break;

                default:
                    throw new ArgumentException("invalid note index " + idx.ToString());
            }
        }

        private void OpenHyperlink(object sender, ExecutedRoutedEventArgs e)
        {
            var link = e.Parameter?.ToString();
            if (string.IsNullOrWhiteSpace(link))
                return;

            if (!link.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !link.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                link = "https://" + link;
            }

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = link,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(Properties.Resources.MSG_Decs_CannotOpenLink + "\n" + ex.Message, Properties.Resources.MSG_Title_CannotOpenLink);
            }
        }

        private void ShowReleasesNote()
        {
            int gen = ++_loadGeneration;
            if (_cache.TryGetValue("releases", out var cached))
            {
                ApplyDocument(cached, gen);
                return;
            }

            SetLoading(true);
            Task.Run(() =>
            {
                try
                {
                    var markdown = RepositoryManager.GetReleaseNote(true);
                    ShowFlowDocument("releases", markdown, gen, cacheResult: true);
                }
                catch (Exception ex)
                {
                    App.Logger.Error(ex, "Unable to load release notes.");
                    ShowFlowDocument("releases", Properties.Resources.UI_Desc_UnableMarkdown, gen, cacheResult: false);
                }
            });
        }

        private readonly Dictionary<string, FlowDocument> _cache = new();

        private void ShowMarkdownDocument(string filename)
        {
            int gen = ++_loadGeneration;
            if (_cache.TryGetValue(filename, out var cached))
            {
                ApplyDocument(cached, gen);
                return;
            }

            SetLoading(true);
            Task.Run(() =>
            {
                try
                {
                    var markdown = RepositoryManager.GetMarkdownDocument(filename);
                    ShowFlowDocument(filename, markdown, gen, cacheResult: true);
                }
                catch (Exception ex)
                {
                    App.Logger.Error(ex, $"Unable to load markdown document: {filename}");
                    ShowFlowDocument(filename, Properties.Resources.UI_Desc_UnableMarkdown, gen, cacheResult: false);
                }
            });
        }

        private void SetLoading(bool loading)
        {
            if (Dispatcher.HasShutdownStarted)
                return;

            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                LoadingOverlay.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
                if (loading)
                {
                    UiMotion.SetOpacityImmediate(NoteBlock, 0);
                }
            }));
        }

        private void AnimateNoteReveal()
        {
            double offsetX = _transitionDirection > 0 ? 14 : (_transitionDirection < 0 ? -14 : 0);
            double offsetY = _transitionDirection == 0 ? 6 : 0;
            UiMotion.AnimateFadeIn(NoteBlock, 200, offsetY: offsetY, delayMs: 0, offsetX: offsetX);
        }

        private void ApplyDocument(FlowDocument document, int generation)
        {
            if (Dispatcher.HasShutdownStarted)
                return;

            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                if (generation != _loadGeneration)
                    return;

                LoadingOverlay.Visibility = Visibility.Collapsed;
                NoteBlock.Document = document;
                AnimateNoteReveal();
            }));
        }

        private void ShowFlowDocument(string name, string markdown, int generation, bool cacheResult = true)
        {
            if (Dispatcher.HasShutdownStarted)
                return;

            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(delegate
            {
                if (generation != _loadGeneration)
                    return;

                try
                {
                    var xaml = Markdig.Wpf.Markdown.ToXaml(markdown ?? string.Empty, new MarkdownPipelineBuilder().UseSupportedExtensions().Build());

                    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xaml));
                    using var reader = new XamlXmlReader(stream, new MyXamlSchemaContext());
                    if (System.Windows.Markup.XamlReader.Load(reader) is FlowDocument document)
                    {
                        if (cacheResult)
                            _cache[name] = document;

                        NoteBlock.Document = document;
                        AnimateNoteReveal();
                    }
                    else
                    {
                        UiMotion.SetOpacityImmediate(NoteBlock, 1);
                    }
                }
                catch (Exception ex)
                {
                    App.Logger.Error(ex, $"Unable to render markdown document: {name}");
                    var fallback = new FlowDocument(new Paragraph(new Run(Properties.Resources.UI_Desc_UnableMarkdown.Replace("**", "").Trim())));
                    NoteBlock.Document = fallback;
                    UiMotion.SetOpacityImmediate(NoteBlock, 1);
                }
                finally
                {
                    if (generation == _loadGeneration)
                        LoadingOverlay.Visibility = Visibility.Collapsed;
                }
            }));
        }

        class MyXamlSchemaContext : XamlSchemaContext
        {
            public override bool TryGetCompatibleXamlNamespace(string xamlNamespace, out string compatibleNamespace)
            {
                if (xamlNamespace.Equals("clr-namespace:Markdig.Wpf", StringComparison.Ordinal))
                {
                    compatibleNamespace = "";
                    return true;
                }
                return base.TryGetCompatibleXamlNamespace(xamlNamespace, out compatibleNamespace);
            }
        }
    }
}
