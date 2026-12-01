using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace iRacingSetupSorter
{
    public class CarEntry
    {
        public string CleanName { get; set; }
        public string FullPath { get; set; }
        public string RelPath { get; set; }
    }

    public class TrackEntry
    {
        public string CleanName { get; set; }
        public string FolderName { get; set; }
    }

    public class UnmatchedItem
    {
        public string Display { get; set; }
        public string FullPath { get; set; }
        public string FileName { get; set; }
        public string CarRelPath { get; set; }
        public override string ToString() { return Display; }
    }

    public class CustomAliasRule
    {
        public string Type { get; set; }     // "TRACK" or "CAR"
        public string Keyword { get; set; }
        public string Target { get; set; }
        public override string ToString()
        {
            return string.Format("[{0}]  {1}  -->  {2}", Type, Keyword, Target);
        }
    }

    public class UndoOperation
    {
        public string Action { get; set; }   // "MOVE" or "DELETE_EMPTY_DIR"
        public string SourcePath { get; set; }
        public string DestPath { get; set; }
    }

    public class UndoSessionLog
    {
        public string Timestamp { get; set; }
        public List<UndoOperation> Operations { get; set; }
    }

    public class AppWindow : Window
    {
        public const string APP_VERSION = "v2.7";
        public const string BUILD_DATE = "2026-12-01";

        private TextBlock statSorted, statFolders, statSeasons, statUnmatched, txtStatusFooter, txtWatchBadge;
        private CheckBox chkDryRun, chkCleanSeasons, chkWatchFolder, chkReadStoContent;
        private ComboBox cmbDuplicateMode, cmbOrgMode;
        private TextBox txtIgnorePatterns;
        private Button btnRunSort, btnUndoSort, btnToggleSeasons, btnRefresh, btnAbout, btnClearLog, btnOpenSetups, btnOpenDownloads, btnAssignMove;
        private ProgressBar progressSort;
        private RichTextBox rtbLog;
        private TabItem tabUnmatched, tabAliases;
        private ListBox lstUnmatched, lstAliases;
        private ComboBox cmbAssignCar, cmbAssignTrack, cmbAliasType;
        private TextBox txtLearnKeyword, txtAliasKeyword, txtAliasTarget;
        private Button btnSaveAliasRule, btnDeleteAliasRule;

        private string setupsDir;
        private string downloadsDir;
        private string customAliasFile;
        private string undoLogFile;

        private Dictionary<string, string> carAliases;
        private Dictionary<string, string> trackAliases;
        private List<CustomAliasRule> customRules = new List<CustomAliasRule>();
        private HashSet<string> ignoreWords;
        private List<string> knownOfficialTracks = new List<string>();

        private FileSystemWatcher setupsWatcher;
        private DispatcherTimer watchDebounceTimer;
        private bool isSorting = false;

        [STAThread]
        public static void Main()
        {
            Application app = new Application();
            app.Run(new AppWindow());
        }

        public AppWindow()
        {
            Title = "iRacing Master Setup Sorter " + APP_VERSION;
            Width = 1040;
            Height = 840;
            MinWidth = 900;
            MinHeight = 720;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = BrushFromHex("#0F1117");
            Foreground = BrushFromHex("#E6EDF3");
            FontFamily = new FontFamily("Segoe UI");

            string docsDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            setupsDir = Path.Combine(docsDir, @"iRacing\setups");
            downloadsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            customAliasFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "iracing_sorter_custom_aliases.json");
            undoLogFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "iracing_sorter_last_undo.json");

            if (!Directory.Exists(setupsDir))
            {
                MessageBox.Show("Could not find iRacing setups folder at:\n" + setupsDir, "iRacing Setup Sorter " + APP_VERSION, MessageBoxButton.OK, MessageBoxImage.Error);
                Environment.Exit(1);
            }

            BuildUI();
            InitDictionaries();
            LoadCustomAliases();
            RefreshOfficialTrackList();
            InitFolderWatcher();
            UpdateUndoButtonState();
            ScanUnmatchedOnly();
        }

        private SolidColorBrush BrushFromHex(string hex)
        {
            return (SolidColorBrush)(new BrushConverter().ConvertFrom(hex));
        }

        private Button MakeButton(string text, string bgHex, string borderHex)
        {
            return new Button
            {
                Content = text,
                Background = BrushFromHex(bgHex),
                Foreground = Brushes.White,
                BorderBrush = BrushFromHex(borderHex),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 7, 12, 7),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Cursor = System.Windows.Input.Cursors.Hand
            };
        }

        private Border MakeStatCard(string title, string colorHex, out TextBlock valueBlock)
        {
            Border card = new Border
            {
                Background = BrushFromHex("#161B22"),
                BorderBrush = BrushFromHex("#30363D"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(4, 0, 4, 0)
            };
            StackPanel sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = BrushFromHex("#8B949E") });
            valueBlock = new TextBlock { Text = "0", FontSize = 24, FontWeight = FontWeights.Bold, Foreground = BrushFromHex(colorHex), Margin = new Thickness(0, 2, 0, 0) };
            sp.Children.Add(valueBlock);
            card.Child = sp;
            return card;
        }

        private void BuildUI()
        {
            Grid root = new Grid { Margin = new Thickness(18) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            Grid header = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel titleStack = new StackPanel();
            StackPanel badgeRow = new StackPanel { Orientation = Orientation.Horizontal };
            Border badge = new Border { Background = BrushFromHex("#E11D48"), CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            badge.Child = new TextBlock { Text = "iRACING", FontWeight = FontWeights.Bold, FontSize = 11, Foreground = Brushes.White };
            badgeRow.Children.Add(badge);
            badgeRow.Children.Add(new TextBlock { Text = "Master Setup Sorter", FontSize = 21, FontWeight = FontWeights.Bold, Foreground = BrushFromHex("#F0F6FC") });

            Border verBadge = new Border { Background = BrushFromHex("#21262D"), BorderBrush = BrushFromHex("#30363D"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            verBadge.Child = new TextBlock { Text = APP_VERSION + " (" + BUILD_DATE + ")", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = BrushFromHex("#58A6FF") };
            badgeRow.Children.Add(verBadge);

            txtWatchBadge = new TextBlock { Text = "● WATCHING", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = BrushFromHex("#3FB950"), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
            badgeRow.Children.Add(txtWatchBadge);

            titleStack.Children.Add(badgeRow);

            TextBlock txtPaths = new TextBlock { Text = "Setups: " + setupsDir + "   |   Downloads: " + downloadsDir, FontSize = 11.5, Foreground = BrushFromHex("#8B949E"), Margin = new Thickness(0, 4, 0, 0) };
            titleStack.Children.Add(txtPaths);
            Grid.SetColumn(titleStack, 0);
            header.Children.Add(titleStack);

            StackPanel folderBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            btnRefresh = MakeButton("Refresh", "#21262D", "#30363D");
            btnRefresh.Margin = new Thickness(0, 0, 8, 0);
            btnRefresh.Click += (s, e) => { RefreshOfficialTrackList(); ScanUnmatchedOnly(); LogMsg("[REFRESH] Rescanned setups and official track list.", "#58A6FF"); };

            btnOpenSetups = MakeButton("Setups Folder", "#21262D", "#30363D");
            btnOpenSetups.Margin = new Thickness(0, 0, 8, 0);
            btnOpenSetups.Click += (s, e) => Process.Start("explorer.exe", setupsDir);

            btnOpenDownloads = MakeButton("Downloads", "#21262D", "#30363D");
            btnOpenDownloads.Margin = new Thickness(0, 0, 8, 0);
            btnOpenDownloads.Click += (s, e) => Process.Start("explorer.exe", downloadsDir);

            btnAbout = MakeButton("About", "#21262D", "#30363D");
            btnAbout.Click += (s, e) => MessageBox.Show(
                "iRacing Master Setup Sorter " + APP_VERSION + "\nBuild Date: " + BUILD_DATE + "\n\n" +
                "• Pre-Sort Zip Backup Inside Setups Folder\n" +
                "• Automatic Car & Track .sto Parser + Sanitized Metadata Fallback\n" +
                "• Season Folders Inside Track Folders (Car \\ Track \\ Season)\n" +
                "• Canonical Official Track Resolution & Empty/Year Folder Cleanup\n" +
                "• Custom Alias JSON Editor & Keyword Learner\n" +
                "• Multi-Select Unmatched Bulk Mover\n" +
                "• Undo Last Sort Log & Folder Watch Mode\n\n" +
                "Custom Aliases File:\n" + customAliasFile,
                "About iRacing Setup Sorter", MessageBoxButton.OK, MessageBoxImage.Information);

            folderBtns.Children.Add(btnRefresh);
            folderBtns.Children.Add(btnOpenSetups);
            folderBtns.Children.Add(btnOpenDownloads);
            folderBtns.Children.Add(btnAbout);
            Grid.SetColumn(folderBtns, 1);
            header.Children.Add(folderBtns);

            Grid.SetRow(header, 0);
            root.Children.Add(header);

            System.Windows.Controls.Primitives.UniformGrid statsGrid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(-4, 0, -4, 14) };
            statsGrid.Children.Add(MakeStatCard("SETUPS SORTED", "#3FB950", out statSorted));
            statsGrid.Children.Add(MakeStatCard("FOLDERS CREATED", "#58A6FF", out statFolders));
            statsGrid.Children.Add(MakeStatCard("EMPTY / SEASONS CLEANED", "#D2A8FF", out statSeasons));
            statsGrid.Children.Add(MakeStatCard("UNMATCHED", "#F85149", out statUnmatched));
            Grid.SetRow(statsGrid, 1);
            root.Children.Add(statsGrid);

            Border toolbar = new Border { Background = BrushFromHex("#161B22"), BorderBrush = BrushFromHex("#30363D"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 0, 0, 14) };
            StackPanel tbStack = new StackPanel();

            Grid tbTop = new Grid();
            tbTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tbTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            WrapPanel checks = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            chkDryRun = new CheckBox { Content = "Dry Run (Preview Only)", Foreground = BrushFromHex("#E6EDF3"), FontSize = 12.5, Margin = new Thickness(0, 2, 14, 2) };
            chkCleanSeasons = new CheckBox { Content = "Clean Empty & Season Folders", IsChecked = true, Foreground = BrushFromHex("#E6EDF3"), FontSize = 12.5, Margin = new Thickness(0, 2, 14, 2) };
            chkReadStoContent = new CheckBox { Content = "Inspect Inside .sto Files", IsChecked = true, Foreground = BrushFromHex("#E6EDF3"), FontSize = 12.5, Margin = new Thickness(0, 2, 14, 2) };
            chkWatchFolder = new CheckBox { Content = "Auto-Watch Setups Folder", IsChecked = false, Foreground = BrushFromHex("#E6EDF3"), FontSize = 12.5, Margin = new Thickness(0, 2, 0, 2) };
            chkWatchFolder.Checked += (s, e) => ToggleWatcher(true);
            chkWatchFolder.Unchecked += (s, e) => ToggleWatcher(false);

            checks.Children.Add(chkDryRun);
            checks.Children.Add(chkCleanSeasons);
            checks.Children.Add(chkReadStoContent);
            checks.Children.Add(chkWatchFolder);
            Grid.SetColumn(checks, 0);
            tbTop.Children.Add(checks);

            StackPanel runBtns = new StackPanel { Orientation = Orientation.Horizontal };
            btnToggleSeasons = MakeButton("Seasons: ON", "#15803D", "#22C55E");
            btnToggleSeasons.Margin = new Thickness(0, 0, 8, 0);
            btnToggleSeasons.Click += ToggleSeasonsButton_Click;

            btnUndoSort = MakeButton("Undo Last Sort", "#7C2D12", "#EA580C");
            btnUndoSort.Margin = new Thickness(0, 0, 8, 0);
            btnUndoSort.Click += UndoLastSort_Click;

            btnClearLog = MakeButton("Clear Log", "#21262D", "#30363D");
            btnClearLog.Margin = new Thickness(0, 0, 8, 0);
            btnClearLog.Click += (s, e) => rtbLog.Document.Blocks.Clear();

            btnRunSort = MakeButton("Run Setup Sorter", "#E11D48", "#F43F5E");
            btnRunSort.Padding = new Thickness(18, 8, 18, 8);
            btnRunSort.FontSize = 13.5;
            btnRunSort.Click += async (s, e) => await RunSorterAsync();

            runBtns.Children.Add(btnToggleSeasons);
            runBtns.Children.Add(btnUndoSort);
            runBtns.Children.Add(btnClearLog);
            runBtns.Children.Add(btnRunSort);
            Grid.SetColumn(runBtns, 1);
            tbTop.Children.Add(runBtns);
            tbStack.Children.Add(tbTop);

            Grid tbOptions = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            tbOptions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tbOptions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tbOptions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            StackPanel spDup = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
            spDup.Children.Add(new TextBlock { Text = "Duplicates:", FontSize = 12, Foreground = BrushFromHex("#8B949E"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            cmbDuplicateMode = new ComboBox { Width = 145, Height = 26, FontSize = 12 };
            cmbDuplicateMode.Items.Add("Rename (_1, _2)");
            cmbDuplicateMode.Items.Add("Skip Existing");
            cmbDuplicateMode.Items.Add("Overwrite");
            cmbDuplicateMode.SelectedIndex = 0;
            spDup.Children.Add(cmbDuplicateMode);
            Grid.SetColumn(spDup, 0);
            tbOptions.Children.Add(spDup);

            StackPanel spOrg = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
            spOrg.Children.Add(new TextBlock { Text = "Folder Layout:", FontSize = 12, Foreground = BrushFromHex("#8B949E"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            cmbOrgMode = new ComboBox { Width = 175, Height = 26, FontSize = 12 };
            cmbOrgMode.Items.Add("Car \\ Track (Standard)");
            cmbOrgMode.Items.Add("Car \\ Track \\ Season");
            cmbOrgMode.SelectedIndex = 1;
            cmbOrgMode.SelectionChanged += (s, e) => SyncSeasonToggleButton();
            SyncSeasonToggleButton();
            spOrg.Children.Add(cmbOrgMode);
            Grid.SetColumn(spOrg, 1);
            tbOptions.Children.Add(spOrg);

            Grid spIgn = new Grid { VerticalAlignment = VerticalAlignment.Center };
            spIgn.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            spIgn.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            TextBlock lblIgn = new TextBlock { Text = "Ignore Patterns:", FontSize = 12, Foreground = BrushFromHex("#8B949E"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            Grid.SetColumn(lblIgn, 0);
            spIgn.Children.Add(lblIgn);
            txtIgnorePatterns = new TextBox
            {
                Text = "_*, *backup*, *wip*",
                Height = 26,
                Background = BrushFromHex("#0D1117"),
                Foreground = BrushFromHex("#E6EDF3"),
                BorderBrush = BrushFromHex("#30363D"),
                Padding = new Thickness(6, 3, 6, 3),
                FontSize = 12
            };
            Grid.SetColumn(txtIgnorePatterns, 1);
            spIgn.Children.Add(txtIgnorePatterns);
            Grid.SetColumn(spIgn, 2);
            tbOptions.Children.Add(spIgn);

            tbStack.Children.Add(tbOptions);

            progressSort = new ProgressBar { Height = 6, Background = BrushFromHex("#0D1117"), Foreground = BrushFromHex("#E11D48"), BorderThickness = new Thickness(0), Minimum = 0, Maximum = 100, Value = 0, Margin = new Thickness(0, 10, 0, 0) };
            tbStack.Children.Add(progressSort);
            toolbar.Child = tbStack;
            Grid.SetRow(toolbar, 2);
            root.Children.Add(toolbar);

            TabControl tabs = new TabControl { Background = BrushFromHex("#161B22"), BorderBrush = BrushFromHex("#30363D"), BorderThickness = new Thickness(1) };

            TabItem tabLog = new TabItem { Header = "Activity Log", FontSize = 13, FontWeight = FontWeights.SemiBold };
            rtbLog = new RichTextBox { Background = BrushFromHex("#0D1117"), Foreground = BrushFromHex("#E6EDF3"), BorderThickness = new Thickness(0), IsReadOnly = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Consolas"), FontSize = 12.5, Padding = new Thickness(12) };
            rtbLog.Document = new FlowDocument { LineHeight = 18 };
            tabLog.Content = rtbLog;
            tabs.Items.Add(tabLog);

            tabUnmatched = new TabItem { Header = "Unmatched Files (0)", FontSize = 13, FontWeight = FontWeights.SemiBold };
            Grid unGrid = new Grid { Background = BrushFromHex("#0D1117"), Margin = new Thickness(10) };
            unGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            unGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            unGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TextBlock unHint = new TextBlock { Text = "Select one or multiple unmatched setups (Ctrl+Click or Shift+Click), choose target Car and/or Track folder, and optionally save a keyword rule:", Foreground = BrushFromHex("#8B949E"), FontSize = 12, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(unHint, 0);
            unGrid.Children.Add(unHint);

            lstUnmatched = new ListBox
            {
                SelectionMode = SelectionMode.Extended,
                Background = BrushFromHex("#161B22"),
                Foreground = BrushFromHex("#E6EDF3"),
                BorderBrush = BrushFromHex("#30363D"),
                BorderThickness = new Thickness(1),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12.5,
                Padding = new Thickness(4)
            };
            lstUnmatched.SelectionChanged += (s, e) =>
            {
                UnmatchedItem item = lstUnmatched.SelectedItem as UnmatchedItem;
                if (item != null && !string.IsNullOrEmpty(item.CarRelPath)) cmbAssignCar.Text = item.CarRelPath;
            };
            Grid.SetRow(lstUnmatched, 1);
            unGrid.Children.Add(lstUnmatched);

            Border assignBox = new Border { Background = BrushFromHex("#161B22"), BorderBrush = BrushFromHex("#30363D"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(12), Margin = new Thickness(0, 10, 0, 0) };
            Grid assignGrid = new Grid();
            assignGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            assignGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            assignGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            assignGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel spCar = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            spCar.Children.Add(new TextBlock { Text = "Target Car Folder", FontSize = 11, Foreground = BrushFromHex("#8B949E"), Margin = new Thickness(0, 0, 0, 4) });
            cmbAssignCar = new ComboBox { IsEditable = true, Height = 30, FontSize = 12 };
            spCar.Children.Add(cmbAssignCar);
            Grid.SetColumn(spCar, 0);
            assignGrid.Children.Add(spCar);

            StackPanel spTrack = new StackPanel { Margin = new Thickness(4, 0, 8, 0) };
            spTrack.Children.Add(new TextBlock { Text = "Target Track Folder", FontSize = 11, Foreground = BrushFromHex("#8B949E"), Margin = new Thickness(0, 0, 0, 4) });
            cmbAssignTrack = new ComboBox { IsEditable = true, Height = 30, FontSize = 12 };
            spTrack.Children.Add(cmbAssignTrack);
            Grid.SetColumn(spTrack, 1);
            assignGrid.Children.Add(spTrack);

            StackPanel spKey = new StackPanel { Margin = new Thickness(4, 0, 10, 0) };
            spKey.Children.Add(new TextBlock { Text = "Learn Keyword (Optional)", FontSize = 11, Foreground = BrushFromHex("#8B949E"), Margin = new Thickness(0, 0, 0, 4) });
            txtLearnKeyword = new TextBox { Height = 30, Background = BrushFromHex("#0D1117"), Foreground = BrushFromHex("#E6EDF3"), BorderBrush = BrushFromHex("#30363D"), Padding = new Thickness(6, 4, 6, 4), FontSize = 12 };
            spKey.Children.Add(txtLearnKeyword);
            Grid.SetColumn(spKey, 2);
            assignGrid.Children.Add(spKey);

            btnAssignMove = MakeButton("Assign & Move Selected", "#16A34A", "#22C55E");
            btnAssignMove.VerticalAlignment = VerticalAlignment.Bottom;
            btnAssignMove.Height = 32;
            btnAssignMove.Click += AssignAndMove_Click;
            Grid.SetColumn(btnAssignMove, 3);
            assignGrid.Children.Add(btnAssignMove);

            assignBox.Child = assignGrid;
            Grid.SetRow(assignBox, 2);
            unGrid.Children.Add(assignBox);

            tabUnmatched.Content = unGrid;
            tabs.Items.Add(tabUnmatched);

            tabAliases = new TabItem { Header = "Custom Aliases (0)", FontSize = 13, FontWeight = FontWeights.SemiBold };
            Grid alGrid = new Grid { Background = BrushFromHex("#0D1117"), Margin = new Thickness(10) };
            alGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            alGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            alGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TextBlock alHint = new TextBlock { Text = "Manage your saved custom keyword rules (stored in iracing_sorter_custom_aliases.json). Select a rule to edit or delete it:", Foreground = BrushFromHex("#8B949E"), FontSize = 12, Margin = new Thickness(0, 0, 0, 8) };
            Grid.SetRow(alHint, 0);
            alGrid.Children.Add(alHint);

            lstAliases = new ListBox
            {
                Background = BrushFromHex("#161B22"),
                Foreground = BrushFromHex("#E6EDF3"),
                BorderBrush = BrushFromHex("#30363D"),
                BorderThickness = new Thickness(1),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12.5,
                Padding = new Thickness(4)
            };
            lstAliases.SelectionChanged += (s, e) =>
            {
                CustomAliasRule rule = lstAliases.SelectedItem as CustomAliasRule;
                if (rule != null)
                {
                    cmbAliasType.SelectedItem = rule.Type;
                    txtAliasKeyword.Text = rule.Keyword;
                    txtAliasTarget.Text = rule.Target;
                }
            };
            Grid.SetRow(lstAliases, 1);
            alGrid.Children.Add(lstAliases);

            Border alEditBox = new Border { Background = BrushFromHex("#161B22"), BorderBrush = BrushFromHex("#30363D"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(12), Margin = new Thickness(0, 10, 0, 0) };
            Grid alEditGrid = new Grid();
            alEditGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            alEditGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            alEditGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            alEditGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel spAlType = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            spAlType.Children.Add(new TextBlock { Text = "Rule Type", FontSize = 11, Foreground = BrushFromHex("#8B949E"), Margin = new Thickness(0, 0, 0, 4) });
            cmbAliasType = new ComboBox { Height = 30, FontSize = 12 };
            cmbAliasType.Items.Add("TRACK");
            cmbAliasType.Items.Add("CAR");
            cmbAliasType.SelectedIndex = 0;
            spAlType.Children.Add(cmbAliasType);
            Grid.SetColumn(spAlType, 0);
            alEditGrid.Children.Add(spAlType);

            StackPanel spAlKw = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            spAlKw.Children.Add(new TextBlock { Text = "Keyword", FontSize = 11, Foreground = BrushFromHex("#8B949E"), Margin = new Thickness(0, 0, 0, 4) });
            txtAliasKeyword = new TextBox { Height = 30, Background = BrushFromHex("#0D1117"), Foreground = BrushFromHex("#E6EDF3"), BorderBrush = BrushFromHex("#30363D"), Padding = new Thickness(6, 4, 6, 4), FontSize = 12 };
            spAlKw.Children.Add(txtAliasKeyword);
            Grid.SetColumn(spAlKw, 1);
            alEditGrid.Children.Add(spAlKw);

            StackPanel spAlTgt = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            spAlTgt.Children.Add(new TextBlock { Text = "Target Folder / Track", FontSize = 11, Foreground = BrushFromHex("#8B949E"), Margin = new Thickness(0, 0, 0, 4) });
            txtAliasTarget = new TextBox { Height = 30, Background = BrushFromHex("#0D1117"), Foreground = BrushFromHex("#E6EDF3"), BorderBrush = BrushFromHex("#30363D"), Padding = new Thickness(6, 4, 6, 4), FontSize = 12 };
            spAlTgt.Children.Add(txtAliasTarget);
            Grid.SetColumn(spAlTgt, 2);
            alEditGrid.Children.Add(spAlTgt);

            StackPanel spAlBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
            btnSaveAliasRule = MakeButton("Add / Update Rule", "#2563EB", "#3B82F6");
            btnSaveAliasRule.Height = 32;
            btnSaveAliasRule.Margin = new Thickness(0, 0, 8, 0);
            btnSaveAliasRule.Click += SaveAliasRule_Click;

            btnDeleteAliasRule = MakeButton("Delete Selected", "#991B1B", "#EF4444");
            btnDeleteAliasRule.Height = 32;
            btnDeleteAliasRule.Click += DeleteAliasRule_Click;

            spAlBtns.Children.Add(btnSaveAliasRule);
            spAlBtns.Children.Add(btnDeleteAliasRule);
            Grid.SetColumn(spAlBtns, 3);
            alEditGrid.Children.Add(spAlBtns);

            alEditBox.Child = alEditGrid;
            Grid.SetRow(alEditBox, 2);
            alGrid.Children.Add(alEditBox);

            tabAliases.Content = alGrid;
            tabs.Items.Add(tabAliases);

            Grid.SetRow(tabs, 3);
            root.Children.Add(tabs);

            Grid footer = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            txtStatusFooter = new TextBlock { Text = "Ready. Click 'Run Setup Sorter' to organize setups.", FontSize = 12, Foreground = BrushFromHex("#8B949E") };
            TextBlock footerRight = new TextBlock { Text = "Saved next to EXE: iracing_sorter_custom_aliases.json & iracing_sorter_last_undo.json", FontSize = 11, Foreground = BrushFromHex("#484F58"), HorizontalAlignment = HorizontalAlignment.Right };
            footer.Children.Add(txtStatusFooter);
            footer.Children.Add(footerRight);
            Grid.SetRow(footer, 4);
            root.Children.Add(footer);

            Content = root;
        }

        private void LogMsg(string msg, string hexColor = "#E6EDF3")
        {
            Dispatcher.Invoke(() =>
            {
                Paragraph p = new Paragraph { Margin = new Thickness(0, 1, 0, 1) };
                Run r = new Run(msg) { Foreground = BrushFromHex(hexColor) };
                p.Inlines.Add(r);
                rtbLog.Document.Blocks.Add(p);
                rtbLog.ScrollToEnd();
            });
        }

        private void UpdateStats(int sorted, int folders, int seasons, int unmatched, double progress, string status)
        {
            Dispatcher.Invoke(() =>
            {
                statSorted.Text = sorted.ToString();
                statFolders.Text = folders.ToString();
                statSeasons.Text = seasons.ToString();
                statUnmatched.Text = unmatched.ToString();
                progressSort.Value = progress;
                if (!string.IsNullOrEmpty(status)) txtStatusFooter.Text = status;
            });
        }

        private string CreateInitialSetupsBackupZip()
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string zipName = "setups_backup_" + stamp + ".zip";
            string zipPath = Path.Combine(setupsDir, zipName);

            int suffix = 1;
            while (File.Exists(zipPath))
            {
                zipPath = Path.Combine(setupsDir, "setups_backup_" + stamp + "_" + suffix + ".zip");
                suffix++;
            }

            string normalizedRoot = Path.GetFullPath(setupsDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string[] allFiles = Directory.GetFiles(setupsDir, "*", SearchOption.AllDirectories)
                .Where(f =>
                {
                    string fn = Path.GetFileName(f);
                    return !fn.StartsWith("setups_backup_", StringComparison.OrdinalIgnoreCase) ||
                           !fn.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
                })
                .ToArray();

            using (FileStream zipStream = new FileStream(zipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (ZipArchive archive = new ZipArchive(zipStream, ZipArchiveMode.Create))
            {
                foreach (string fullFile in allFiles)
                {
                    string fullNorm = Path.GetFullPath(fullFile);
                    if (!fullNorm.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase)) continue;
                    string entryName = fullNorm.Substring(normalizedRoot.Length).Replace('\\', '/');
                    archive.CreateEntryFromFile(fullFile, entryName, CompressionLevel.Fastest);
                }
            }

            return zipPath;
        }

        private void InitFolderWatcher()
        {
            watchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            watchDebounceTimer.Tick += async (s, e) =>
            {
                watchDebounceTimer.Stop();
                if (!isSorting && chkWatchFolder.IsChecked == true)
                {
                    LogMsg("[WATCHER] New .sto activity detected. Running auto-sort...", "#3FB950");
                    await RunSorterAsync();
                }
            };

            setupsWatcher = new FileSystemWatcher(setupsDir, "*.sto")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.LastWrite
            };
            FileSystemEventHandler onFsEvent = (s, e) =>
            {
                if (isSorting) return;
                Dispatcher.Invoke(() =>
                {
                    watchDebounceTimer.Stop();
                    watchDebounceTimer.Start();
                });
            };
            setupsWatcher.Created += onFsEvent;
            setupsWatcher.Renamed += (s, e) => onFsEvent(s, e);
        }

        private void ToggleWatcher(bool enable)
        {
            if (setupsWatcher == null) return;
            setupsWatcher.EnableRaisingEvents = enable;
            txtWatchBadge.Visibility = enable ? Visibility.Visible : Visibility.Collapsed;
            LogMsg(enable ? "[WATCHER] Live folder watch enabled." : "[WATCHER] Live folder watch disabled.", "#58A6FF");
        }

        private void ToggleSeasonsButton_Click(object sender, RoutedEventArgs e)
        {
            if (cmbOrgMode == null) return;
            bool enableSeasons = cmbOrgMode.SelectedIndex != 1;
            cmbOrgMode.SelectedIndex = enableSeasons ? 1 : 0;
            SyncSeasonToggleButton();
            LogMsg(enableSeasons
                ? "[SEASONS] Season folders ON (Car \\ Track \\ Season)."
                : "[SEASONS] Season folders OFF (Car \\ Track).", "#58A6FF");
        }

        private void SyncSeasonToggleButton()
        {
            if (btnToggleSeasons == null || cmbOrgMode == null) return;
            bool isOn = cmbOrgMode.SelectedIndex == 1;
            btnToggleSeasons.Content = isOn ? "Seasons: ON" : "Seasons: OFF";
            btnToggleSeasons.Background = BrushFromHex(isOn ? "#15803D" : "#21262D");
            btnToggleSeasons.BorderBrush = BrushFromHex(isOn ? "#22C55E" : "#484F58");
        }

        private bool IsFileIgnored(string fileName, string rawPatterns)
        {
            if (string.IsNullOrWhiteSpace(rawPatterns)) return false;
            string[] patterns = rawPatterns.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string rawPat in patterns)
            {
                string pat = rawPat.Trim();
                if (string.IsNullOrEmpty(pat)) continue;
                string regexPat = "^" + Regex.Escape(pat).Replace("\\*", ".*").Replace("\\?", ".") + "$";
                if (Regex.IsMatch(fileName, regexPat, RegexOptions.IgnoreCase))
                    return true;
            }
            return false;
        }

        private static string SanitizeMetadataText(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return string.Empty;

            string cleaned = Regex.Replace(input, @"(201[8-9]|202[0-9])\s*S\s*[1-4]\s*W\s*[0-9]{1,2}[a-z0-9]*", " ", RegexOptions.IgnoreCase);
            cleaned = Regex.Replace(cleaned, @"(1[8-9]|2[0-9])\s*S\s*[1-4]\s*W\s*[0-9]{1,2}[a-z0-9]*", " ", RegexOptions.IgnoreCase);
            cleaned = SplitPascalCase(cleaned);
            cleaned = Regex.Replace(cleaned, @"[^a-zA-Z0-9 _.-]+", " ");

            string[] tokens = Regex.Split(cleaned, @"\s+")
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => Regex.Replace(t, @"(faq|911)$", "", RegexOptions.IgnoreCase))
                .Where(t => t.Length >= 2)
                .ToArray();

            return string.Join(" ", tokens);
        }

        private string ReadStoMetadataText(string stoPath)
        {
            try
            {
                using (FileStream fs = new FileStream(stoPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    int maxBytes = (int)Math.Min(fs.Length, 65536);
                    byte[] buffer = new byte[maxBytes];
                    int read = fs.Read(buffer, 0, maxBytes);
                    string raw = Encoding.ASCII.GetString(buffer, 0, read);

                    var lines = raw.Split(new[] { '\r', '\n', '\0' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(l => SanitizeMetadataText(new string(l.Where(c => c >= 32 && c < 127).ToArray())))
                        .Where(l => l.Length >= 3)
                        .Take(80);

                    return string.Join(" ", lines);
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        private static bool IsMalformedMetadataFolder(string folderName)
        {
            if (string.IsNullOrWhiteSpace(folderName)) return false;
            string f = folderName.Trim();
            if (Regex.IsMatch(f, @"(201[8-9]|202[0-9])\s*S\s*[1-4]", RegexOptions.IgnoreCase))
                return true;
            if (Regex.IsMatch(f, @"corvette\s*z06\s*gt3", RegexOptions.IgnoreCase) && f.Length > 22)
                return true;
            if (Regex.IsMatch(f, @"\b(gt3|gt4|gte|gtp|lmp2|lmp3|tcr)\b\s*[-–]\s*[a-z0-9]", RegexOptions.IgnoreCase))
                return true;
            return false;
        }

        private static string StripDiacritics(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            string normalized = text.Normalize(NormalizationForm.FormD);
            StringBuilder sb = new StringBuilder(normalized.Length);
            foreach (char c in normalized)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    sb.Append(c);
            }
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        private static string NormalizeTrackKey(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return Regex.Replace(StripDiacritics(text).ToLowerInvariant(), @"[\s_.-]", "");
        }

        private void InitDictionaries()
        {
            carAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "gt3", "audir8lmsevo2gt3|ferrari296gt3|porsche992rgt3|bmwm4gt3|mercedesamgevogt3|chevyvettez06rgt3|fordmustanggt3|acuransxevo22gt3|amvantageevogt3|lamborghinievogt3|mclaren720sgt3" },
                { "296", "ferrari296gt3|ferrari296" },
                { "296gt3", "ferrari296gt3|ferrari296" },
                { "ferrari296", "ferrari296gt3|ferrari296" },
                { "488", "ferrarievogt3|ferrari488gte|ferrari488" },
                { "488gt3", "ferrarievogt3" },
                { "488evo", "ferrarievogt3" },
                { "ferrari", "ferrari296gt3|ferrarievogt3|ferrari488gte|ferrari" },
                { "992", "porsche992rgt3|porsche992cup|porsche9922cup|porsche992" },
                { "992gt3", "porsche992rgt3|porsche992" },
                { "992r", "porsche992rgt3|porsche992" },
                { "991", "porsche991rgt3|porsche991cup|porsche991" },
                { "porsche", "porsche992rgt3|porsche992cup|porsche9922cup|porsche" },
                { "m4gt3", "bmwm4gt3" },
                { "m4", "bmwm4gt3|bmwm4evogt4|bmwm4gt4|bmwm4" },
                { "bmw", "bmwm4gt3|bmwm4evogt4|bmwlmdh|bmw" },
                { "amggt3", "mercedesamgevogt3|mercedesamggt3" },
                { "merc", "mercedesamgevogt3|mercedesamggt4|mercedes" },
                { "amg", "mercedesamgevogt3|mercedesamggt4|mercedes" },
                { "mercedes", "mercedesamgevogt3|mercedesamggt4|mercedes" },
                { "r8", "audir8lmsevo2gt3|audir8lms|audir8" },
                { "r8gt3", "audir8lmsevo2gt3|audir8lms" },
                { "r8lms", "audir8lmsevo2gt3|audir8lms" },
                { "audi", "audir8lmsevo2gt3|audirs3lms|audi" },
                { "huracan", "lamborghinievogt3|lamborghinigt3|lamborghini" },
                { "lambo", "lamborghinievogt3|lamborghinigt3|lamborghini" },
                { "720s", "mclaren720sgt3|mclaren720s" },
                { "720sgt3", "mclaren720sgt3" },
                { "mp4", "mclarenmp4" },
                { "mclaren", "mclaren720sgt3|mclaren570sgt4|mclaren" },
                { "z06", "chevyvettez06rgt3|corvettez06" },
                { "z06gt3", "chevyvettez06rgt3" },
                { "vette", "chevyvettez06rgt3|c8rvettegte|corvette" },
                { "corvette", "chevyvettez06rgt3|c8rvettegte|corvette" },
                { "mustanggt3", "fordmustanggt3" },
                { "stang", "fordmustanggt3|fordmustanggt4|fordmustang" },
                { "mustang", "fordmustanggt3|fordmustanggt4|fordmustang" },
                { "nsx", "acuransxevo22gt3|acuransx" },
                { "nsxgt3", "acuransxevo22gt3" },
                { "acura", "acuransxevo22gt3|acuraarx06gtp|acura" },
                { "vantagegt3", "amvantageevogt3" },
                { "vantage", "amvantageevogt3|amvantagegt4|astonmartin" },
                { "aston", "amvantageevogt3|amvantagegt4|astonmartin" },
                { "fordgt", "fordgt/gt3|fordgt2017|fordgt" },
                { "gt4", "bmwm4evogt4|porsche718gt4|mercedesamggt4|mclaren570sgt4|amvantagegt4|fordmustanggt4" },
                { "m4gt4", "bmwm4evogt4|bmwm4gt4" },
                { "g82", "bmwm4evogt4" },
                { "f82", "bmwm4gt4" },
                { "718", "porsche718gt4" },
                { "cayman", "porsche718gt4" },
                { "570s", "mclaren570sgt4|mclaren570s" },
                { "570sgt4", "mclaren570sgt4" },
                { "amggt4", "mercedesamggt4" },
                { "vantagegt4", "amvantagegt4" },
                { "mustanggt4", "fordmustanggt4" },
                { "pcup", "porsche9922cup|porsche992cup|porsche991cup" },
                { "992cup", "porsche9922cup|porsche992cup" },
                { "9922cup", "porsche9922cup" },
                { "296challenge", "ferrari296challenge" },
                { "m2", "bmwrn2csr|bmwm2csr|bmwm2" },
                { "m2csr", "bmwrn2csr|bmwm2csr" },
                { "rs3", "audirs3lms" },
                { "elantra", "hyundaielantracn7" },
                { "veloster", "hyundaivelostern" },
                { "civic", "hondacivictyper" },
                { "typer", "hondacivictyper" },
                { "tcr", "hyundaielantracn7|hondacivictyper|audirs3lms|hyundaivelostern" },
                { "clio", "renaultcliocup" },
                { "gr86", "toyotagr86" },
                { "86", "toyotagr86" },
                { "toyota86", "toyotagr86" },
                { "miata", "mx5/mx52016|mx5" },
                { "mx5", "mx5/mx52016|mx5" },
                { "globalmx5", "mx5/mx52016" },
                { "fr500s", "fr500s" },
                { "kia", "kiaoptima" },
                { "optima", "kiaoptima" },
                { "ctsv", "cadillacctsvr" },
                { "solstice", "pontiacsolstice" },
                { "specracer", "specracer" },
                { "srf", "specracer" },
                { "963", "porsche963gtp|porsche963" },
                { "499p", "ferrari499p" },
                { "arx06", "acuraarx06gtp|acuraarx" },
                { "arx", "acuraarx06gtp|hpdarx01c|acuraarx" },
                { "vseries", "cadillacvseriesgtp|cadillacvseriesr" },
                { "caddy", "cadillacvseriesgtp|cadillacctsvr|cadillac" },
                { "cadillac", "cadillacvseriesgtp|cadillacctsvr|cadillac" },
                { "bmwlmdh", "bmwlmdh" },
                { "mhybrid", "bmwlmdh" },
                { "lmdh", "bmwlmdh|porsche963gtp|cadillacvseriesgtp|acuraarx06gtp" },
                { "gtp", "ferrari499p|porsche963gtp|cadillacvseriesgtp|acuraarx06gtp|bmwlmdh" },
                { "p217", "dallarap217" },
                { "lmp2", "dallarap217" },
                { "dallara", "dallarap217|dallaraf3|dallarair18|dallarail15" },
                { "jsp320", "ligierjsp320" },
                { "ligier", "ligierjsp320" },
                { "lmp3", "ligierjsp320" },
                { "hpd", "hpdarx01c" },
                { "c8r", "c8rvettegte|corvettec8r" },
                { "m8", "bmwm8gte" },
                { "m8gte", "bmwm8gte" },
                { "488gte", "ferrari488gte" },
                { "rsr", "porsche991rsr" },
                { "991rsr", "porsche991rsr" },
                { "gte", "porsche991rsr|ferrari488gte|c8rvettegte|bmwm8gte|fordgt2017" },
                { "c7dp", "c7vettedp" },
                { "c6r", "c6r" },
                { "dbr9", "astonmartin/dbr9" },
                { "audi90", "audi90gto" },
                { "gto", "audi90gto" },
                { "nissangtp", "nissangtpzxt" },
                { "gtpzxt", "nissangtpzxt" },
                { "r18", "audir18" },
                { "919", "porsche919" },
                { "vee", "formulavee" },
                { "fvee", "formulavee" },
                { "formulavee", "formulavee" },
                { "ray", "rayff1600" },
                { "ff1600", "rayff1600|formulavee" },
                { "f1600", "rayff1600" },
                { "skip", "rt2000" },
                { "skippy", "rt2000" },
                { "rt2000", "rt2000" },
                { "f4", "formulair04" },
                { "ir04", "formulair04" },
                { "fiaf4", "formulair04" },
                { "usf2000", "usf2000" },
                { "usf", "usf2000" },
                { "pm18", "indypropm18" },
                { "indypro", "indypropm18" },
                { "fr20", "formularenault20" },
                { "fr35", "formularenault35" },
                { "f3", "dallaraf3" },
                { "sfl", "superformulalights" },
                { "lights", "superformulalights" },
                { "sf23", "superformulasf23" },
                { "superformula", "superformulasf23|superformula" },
                { "il15", "dallarail15" },
                { "indynxt", "dallarail15" },
                { "ir18", "dallarair18" },
                { "indycar", "dallarair18" },
                { "ir01", "dallarair01" },
                { "w12", "mercedesw12" },
                { "w13", "mercedesw13" },
                { "mp430", "mclarenmp430" },
                { "fw31", "williamsfw31" },
                { "lotus49", "lotus49" },
                { "lotus79", "lotus79" },
                { "l49", "lotus49" },
                { "l79", "lotus79" },
                { "pm", "pro_mazda" },
                { "promazda", "pro_mazda" },
                { "nextgen", "stockcars" },
                { "cup", "stockcars" },
                { "nascar", "stockcars" },
                { "gen7", "stockcars" },
                { "camaro", "stockcars/camarozl12022|stockcars/camarozl12018|stockcars" },
                { "zl1", "stockcars/camarozl12022|stockcars/camarozl12018" },
                { "camry", "stockcars/toyotacamry2022|stockcars/toyotacamry" },
                { "xfinity", "stockcars2" },
                { "bgn", "stockcars2" },
                { "nxs", "stockcars2" },
                { "supra", "stockcars2/toyotasupra" },
                { "arca", "stockcars2" },
                { "gen4", "stockcars/chevymontecarlo03|stockcars/fordtaurus03|stockcars" },
                { "trucks", "trucks" },
                { "truck", "trucks" },
                { "cwts", "trucks" },
                { "ncwts", "trucks" },
                { "silverado", "trucks/silverado2019|trucks" },
                { "f150", "trucks/fordf150|trucks" },
                { "tundra", "trucks/tundra2022|trucks" },
                { "87", "stockcars/buicklesabre87|stockcars/chevymontecarlo87|stockcars/fordthunderbird87" },
                { "1987", "stockcars/buicklesabre87|stockcars/chevymontecarlo87|stockcars/fordthunderbird87" },
                { "lms", "latemodel2023|latemodel" },
                { "latemodel", "latemodel2023|latemodel" },
                { "slm", "superlatemodel" },
                { "superlate", "superlatemodel" },
                { "sk", "skmodified" },
                { "skmod", "skmodified" },
                { "tourmod", "tourmodified" },
                { "whelen", "tourmodified" },
                { "streetstock", "streetstock" },
                { "ss", "streetstock" },
                { "ministock", "ministock" },
                { "legends", "legends/ford34c|legends" },
                { "legend", "legends/ford34c|legends" },
                { "sprintcar", "sprintcar" },
                { "usac", "sprintcar" },
                { "silvercrown", "silvercrown" },
                { "410", "dirtsprint/winged/410|dirtsprint/nonwinged/410" },
                { "360", "dirtsprint/winged/360|dirtsprint/nonwinged/360" },
                { "305", "dirtsprint/winged/305" },
                { "dirtsprint", "dirtsprint/winged/410|dirtsprint" },
                { "micro", "dirtmicrosprint/winged|dirtmicrosprint/nonwinged" },
                { "microsprint", "dirtmicrosprint/winged|dirtmicrosprint/nonwinged" },
                { "midget", "dirtmidget" },
                { "ump", "dirtumpmod" },
                { "umpmod", "dirtumpmod" },
                { "bigblock", "dirtmodified/bigblock" },
                { "358", "dirtmodified/358|dirtlatemodel/358" },
                { "dirtmod", "dirtmodified/bigblock|dirtmodified/358" },
                { "dlm", "dirtlatemodel/438|dirtlatemodel/358|dirtlatemodel/350" },
                { "dirtlate", "dirtlatemodel/438|dirtlatemodel/358|dirtlatemodel/350" },
                { "438", "dirtlatemodel/438" },
                { "350", "dirtlatemodel/350" },
                { "dirtss", "dirtstreetstock" },
                { "dirtstreet", "dirtstreetstock" },
                { "dirtmini", "dirtministock" },
                { "pro2", "protrucks/pro2truck" },
                { "pro2lite", "protrucks/pro2lite" },
                { "pro4", "protrucks/pro4truck" },
                { "protruck", "protrucks/pro4truck|protrucks/pro2truck" },
                { "crosscar", "crosscartn11" },
                { "fiesta", "fordfiestarswrc" },
                { "beetle", "vwbeetlegrc" },
                { "subaru", "subaruwrxsti" },
                { "wrx", "subaruwrxsti" }
            };

            trackAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "coronado", "coronado" },
                { "navalbasecoronado", "coronado" },
                { "navalbase", "coronado" },
                { "nascoronado", "coronado" },
                { "northisland", "coronado" },
                { "qualcomm", "coronado" },
                { "qualcommcircuit", "coronado" },
                { "sandiego", "coronado" },
                { "sandiegostreet", "coronado" },
                { "nbc", "coronado" },
                { "portland", "portland" },
                { "pir", "portland" },
                { "stpete", "stpete" },
                { "stpetersburg", "stpete" },
                { "stpetesburg", "stpete" },
                { "petesburg", "stpete" },
                { "petersburg", "stpete" },
                { "glen", "watkins" },
                { "watkins", "watkins" },
                { "watkinsglen", "watkins" },
                { "watkinsboot", "watkins" },
                { "watkinsglenboot", "watkins" },
                { "glenboot", "watkins" },
                { "wg", "watkins" },
                { "wgboot", "watkins" },
                { "wgi", "watkins" },
                { "wgiboot", "watkins" },
                { "wgnoboot", "watkins" },
                { "wgcup", "watkins" },
                { "glenclassic", "watkins" },
                { "ratl", "roadatlanta" },
                { "roadatl", "roadatlanta" },
                { "roadatlanta", "roadatlanta" },
                { "michelinraceway", "roadatlanta" },
                { "ramer", "roadamerica" },
                { "ram", "roadamerica" },
                { "roadam", "roadamerica" },
                { "roadamerica", "roadamerica" },
                { "elkhart", "roadamerica" },
                { "laguna", "lagunaseca" },
                { "lagunaseca", "lagunaseca" },
                { "lagunasecca", "lagunaseca" },
                { "monterey", "lagunaseca" },
                { "sebring", "sebring" },
                { "seb", "sebring" },
                { "daytona", "daytona" },
                { "dis", "daytona" },
                { "day", "daytona" },
                { "roar", "daytona" },
                { "roar24", "daytona" },
                { "daytonaroad", "daytona" },
                { "daytonaroadcourse", "daytona" },
                { "daytonaoval", "daytona" },
                { "daytonanight", "daytona" },
                { "vir", "vir" },
                { "virginia", "vir" },
                { "alton", "vir" },
                { "sonoma", "sonoma" },
                { "sears", "sonoma" },
                { "searspoint", "sonoma" },
                { "infineon", "sonoma" },
                { "summit", "summit" },
                { "summitpoint", "summit" },
                { "limerock", "limerock" },
                { "lrp", "limerock" },
                { "lrpg", "limerock" },
                { "lrpc", "limerock" },
                { "limerockgp", "limerock" },
                { "limerockclassic", "limerock" },
                { "midohio", "midohio" },
                { "lexington", "midohio" },
                { "barber", "barber" },
                { "birmingham", "barber" },
                { "bmp", "barber" },
                { "belleisle", "detroit" },
                { "detroit", "detroit" },
                { "longbeach", "longbeach" },
                { "lb", "longbeach" },
                { "toronto", "toronto" },
                { "exhibition", "toronto" },
                { "ctmp", "mosport" },
                { "mosport", "mosport" },
                { "bowmanville", "mosport" },
                { "villeneuve", "montreal" },
                { "gilles", "montreal" },
                { "montreal", "montreal" },
                { "tremblant", "monttremblant" },
                { "monttremblant", "monttremblant" },
                { "americas", "cota" },
                { "cota", "cota" },
                { "austin", "cota" },
                { "miami", "miami" },
                { "hardrock", "miami" },
                { "chicago", "chicagostreet" },
                { "chicagostreet", "chicagostreet" },
                { "grantpark", "chicagostreet" },
                { "njmp", "newjersey" },
                { "newjersey", "newjersey" },
                { "millville", "newjersey" },
                { "thunderbolt", "newjersey" },
                { "willow", "willowsprings" },
                { "willowsprings", "willowsprings" },
                { "wsir", "willowsprings" },
                { "firebird", "firebird" },
                { "wildhorse", "firebird" },
                { "mtwashington", "mtwashington" },
                { "mountwashington", "mtwashington" },
                { "roval", "charlotte" },
                { "mexicocity", "mexicocity" },
                { "hermanos", "mexicocity" },
                { "rodriguez", "mexicocity" },
                { "ahr", "mexicocity" },
                { "spa", "spa" },
                { "spa24", "spa" },
                { "spa24h", "spa" },
                { "24hspa", "spa" },
                { "spagp", "spa" },
                { "spaenduro", "spa" },
                { "francorchamps", "spa" },
                { "spafrancorchamps", "spa" },
                { "monza", "monza" },
                { "mnz", "monza" },
                { "imola", "imola" },
                { "enzo", "imola" },
                { "mugello", "mugello" },
                { "misano", "misano" },
                { "simoncelli", "misano" },
                { "nords", "nurburgring" },
                { "nordschleife", "nurburgring" },
                { "nurb", "nurburgring" },
                { "nurburg", "nurburgring" },
                { "nurburing", "nurburgring" },
                { "nurburgring", "nurburgring" },
                { "nurburgringgp", "nurburgring" },
                { "nurbgp", "nurburgring" },
                { "24hnurb", "nurburgring" },
                { "vln", "nurburgring" },
                { "nec", "nurburgring" },
                { "hook", "hockenheim" },
                { "hock", "hockenheim" },
                { "hocken", "hockenheim" },
                { "hookinhiem", "hockenheim" },
                { "hockenhiem", "hockenheim" },
                { "hockenheim", "hockenheim" },
                { "hockenheimring", "hockenheim" },
                { "bh", "brandshatch" },
                { "brands", "brandshatch" },
                { "brandshatch", "brandshatch" },
                { "brandshatchgp", "brandshatch" },
                { "brandshatchindy", "brandshatch" },
                { "rans", "brandshatch" },
                { "ranshatch", "brandshatch" },
                { "brandhatch", "brandshatch" },
                { "oschersleben", "oschersleben" },
                { "sachsenring", "sachsenring" },
                { "rbr", "redbullring" },
                { "redbull", "redbullring" },
                { "redbullring", "redbullring" },
                { "spielberg", "redbullring" },
                { "catalunya", "barcelona" },
                { "catalunia", "barcelona" },
                { "barcelona", "barcelona" },
                { "barc", "barcelona" },
                { "montmelo", "barcelona" },
                { "portimao", "algarve" },
                { "algarve", "algarve" },
                { "jerez", "jerez" },
                { "aragon", "motorland" },
                { "motorland", "motorland" },
                { "valencia", "ricardotormo" },
                { "cheste", "ricardotormo" },
                { "navarra", "navarra" },
                { "ricard", "paulricard" },
                { "paulricard", "paulricard" },
                { "castellet", "paulricard" },
                { "sarthe", "lemans" },
                { "lemans", "lemans" },
                { "lemans24", "lemans" },
                { "magny", "magnycours" },
                { "magnycours", "magnycours" },
                { "ledenon", "ledenon" },
                { "zandvoort", "zandvoort" },
                { "zand", "zandvoort" },
                { "zolder", "zolder" },
                { "hungaroring", "hungaroring" },
                { "hungary", "hungaroring" },
                { "budapest", "hungaroring" },
                { "silverstone", "silverstone" },
                { "silv", "silverstone" },
                { "donington", "donington" },
                { "donny", "donington" },
                { "oulton", "oulton" },
                { "oultonpark", "oulton" },
                { "snetterton", "snetterton" },
                { "snett", "snetterton" },
                { "knockhill", "knockhill" },
                { "thruxton", "thruxton" },
                { "cadwell", "cadwell" },
                { "cadwellpark", "cadwell" },
                { "croft", "croft" },
                { "rudskogen", "rudskogen" },
                { "lankebanen", "hellrx" },
                { "hell", "hellrx" },
                { "suzuka", "suzuka" },
                { "suz", "suzuka" },
                { "fuji", "fuji" },
                { "fujispeedway", "fuji" },
                { "nochicane", "fuji" },
                { "twin", "twinring" },
                { "twinring", "twinring" },
                { "twinringmotegi", "twinring" },
                { "twinringmotega", "twinring" },
                { "motegi", "twinring" },
                { "motega", "twinring" },
                { "mobilityresort", "twinring" },
                { "okayama", "okayama" },
                { "tsukuba", "tsukuba" },
                { "interlagos", "interlagos" },
                { "josecarlos", "interlagos" },
                { "saopaulo", "interlagos" },
                { "bathurst", "mountpanorama" },
                { "panorama", "mountpanorama" },
                { "mountpanorama", "mountpanorama" },
                { "phillip", "phillipisland" },
                { "phillipisland", "phillipisland" },
                { "sandown", "sandown" },
                { "oran", "oranpark" },
                { "oranpark", "oranpark" },
                { "winton", "winton" },
                { "adelaide", "adelaide" },
                { "thebend", "thebend" },
                { "tailem", "thebend" },
                { "dega", "talladega" },
                { "talladega", "talladega" },
                { "talladga", "talladega" },
                { "vegas", "lasvegas" },
                { "lasvegas", "lasvegas" },
                { "lvms", "lasvegas" },
                { "bullring", "bullring" },
                { "thebullring", "bullring" },
                { "bullringlvms", "bullring" },
                { "bullringatlvms", "bullring" },
                { "lvmsbullring", "bullring" },
                { "indy", "indianapolis" },
                { "indianapolis", "indianapolis" },
                { "ims", "indianapolis" },
                { "charlotte", "charlotte" },
                { "cms", "charlotte" },
                { "bristol", "bristol" },
                { "bms", "bristol" },
                { "martinsville", "martinsville" },
                { "paperclip", "martinsville" },
                { "richmond", "richmond" },
                { "rir", "richmond" },
                { "darlington", "darlington" },
                { "ladyinblack", "darlington" },
                { "atlanta", "atlanta" },
                { "ams", "atlanta" },
                { "echopark", "atlanta" },
                { "atlanta2008", "atlanta" },
                { "atlanta2022", "atlanta" },
                { "texas", "texas" },
                { "tms", "texas" },
                { "kansas", "kansas" },
                { "michigan", "michigan" },
                { "mis", "michigan" },
                { "pocono", "pocono" },
                { "tricky", "pocono" },
                { "dover", "dover" },
                { "monster", "dover" },
                { "phoenix", "phoenix" },
                { "ism", "phoenix" },
                { "avondale", "phoenix" },
                { "loudon", "newhampshire" },
                { "nhms", "newhampshire" },
                { "newhampshire", "newhampshire" },
                { "homstead", "homestead" },
                { "homestead", "homestead" },
                { "gateway", "worldwide" },
                { "wwtr", "worldwide" },
                { "madison", "worldwide" },
                { "nashville", "nashville" },
                { "nss", "nashville" },
                { "lebanon", "nashville" },
                { "iowa", "iowa" },
                { "newton", "iowa" },
                { "chicagoland", "chicagoland" },
                { "joliet", "chicagoland" },
                { "kentucky", "kentucky" },
                { "sparta", "kentucky" },
                { "autoclub", "autoclub" },
                { "autoclubspeedway", "autoclub" },
                { "acs", "autoclub" },
                { "fontana", "autoclub" },
                { "california", "autoclub" },
                { "rockingham", "rockingham" },
                { "therock", "rockingham" },
                { "wilkesboro", "northwilkesboro" },
                { "northwilkesboro", "northwilkesboro" },
                { "nwb", "northwilkesboro" },
                { "milwaukee", "milwaukee" },
                { "irp", "indianapolisraceway" },
                { "lucasoil", "indianapolisraceway" },
                { "clermont", "indianapolisraceway" },
                { "coliseum", "lacoliseum" },
                { "lacoliseum", "lacoliseum" },
                { "superspeedway", "superspeedway" },
                { "usa", "usaspeedway" },
                { "lakeland", "usaspeedway" },
                { "sobo", "southboston" },
                { "southboston", "southboston" },
                { "myrtle", "myrtlebeach" },
                { "myrtlebeach", "myrtlebeach" },
                { "fiveflags", "fiveflags" },
                { "5flags", "fiveflags" },
                { "pensacola", "fiveflags" },
                { "hickory", "hickory" },
                { "langley", "langley" },
                { "newriver", "newriver" },
                { "jacksonville", "newriver" },
                { "sonat", "southernnational" },
                { "southernnaional", "southernnational" },
                { "southernnational", "southernnational" },
                { "snmp", "southernnational" },
                { "newsmyrna", "newsmyrna" },
                { "smyrna", "newsmyrna" },
                { "concord", "concord" },
                { "stafford", "stafford" },
                { "thompson", "thompson" },
                { "oxford", "oxfordplains" },
                { "oxfordplains", "oxfordplains" },
                { "oswego", "oswego" },
                { "irwindale", "irwindale" },
                { "kern", "kern" },
                { "bakersfield", "kern" },
                { "evergreen", "evergreen" },
                { "monroe", "evergreen" },
                { "skagit", "skagit" },
                { "eldora", "eldora" },
                { "rossburg", "eldora" },
                { "knoxville", "knoxville" },
                { "volusia", "volusia" },
                { "barberville", "volusia" },
                { "williamsgrove", "williamsgrove" },
                { "mechanicsburg", "williamsgrove" },
                { "lernerville", "lernerville" },
                { "sarver", "lernerville" },
                { "lanier", "lanier" },
                { "braselton", "lanier" },
                { "weed", "weedsport" },
                { "weedsport", "weedsport" },
                { "portroyal", "portroyal" },
                { "cedarlake", "cedarlake" },
                { "newrichmond", "cedarlake" },
                { "fairbury", "fairbury" },
                { "fals", "fairbury" },
                { "kokomo", "kokomo" },
                { "limale", "limaland" },
                { "limaland", "limaland" },
                { "chili", "chilibowl" },
                { "chilibowl", "chilibowl" },
                { "tulsa", "chilibowl" },
                { "lincoln", "lincoln" },
                { "abbottstown", "lincoln" },
                { "millbridge", "millbridge" },
                { "salisbury", "millbridge" },
                { "husets", "husets" },
                { "brandon", "husets" },
                { "i55", "i55" },
                { "pevely", "i55" },
                { "wheatland", "lucasoil" },
                { "crandon", "crandon" },
                { "barkriver", "barkriver" },
                { "wildwest", "wildwest" },
                { "roadatlantafull", "roadatlanta" },
                { "roadatlantagp", "roadatlanta" },
                { "roadatlantaclub", "roadatlanta" },
                { "roadatlantashort", "roadatlanta" }
            };

            ignoreWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "race", "qual", "quali", "qualifying", "setup", "wet", "dry", "open", "fixed", "sprint", "enduro", "endurance", "high", "downforce", "low", "medium", "baseline",
                "safe", "fast", "vrs", "hymo", "craig", "majors", "p1doks", "gosetups", "coach", "dave", "apex", "grid", "and", "go", "maconi", "osr", "vrsdf", "ldf", "hdf", "mdf",
                "srs", "cda", "gng", "css", "bms", "fg", "r", "q", "e", "w", "dp", "final", "v1", "v2", "v3", "naval", "base", "north", "island", "street", "circuit", "speedway", "raceway", "park",
                "24s1", "24s2", "24s3", "24s4", "25s1", "25s2", "25s3", "25s4", "26s1", "26s2", "26s3", "26s4", "s1", "s2", "s3", "s4", "w1", "w2", "w3", "w4", "w5", "w6", "w7", "w8", "w9", "w10", "w11", "w12", "w13"
            };
        }

        private void LoadCustomAliases()
        {
            customRules.Clear();
            if (!File.Exists(customAliasFile))
            {
                RefreshAliasListUI();
                return;
            }

            try
            {
                string raw = File.ReadAllText(customAliasFile, Encoding.UTF8).Trim();
                if (raw.StartsWith("["))
                {
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    var loaded = ser.Deserialize<List<CustomAliasRule>>(raw);
                    if (loaded != null) customRules.AddRange(loaded);
                }
                else
                {
                    foreach (string line in File.ReadAllLines(customAliasFile))
                    {
                        string[] parts = line.Split('=');
                        if (parts.Length == 3)
                        {
                            customRules.Add(new CustomAliasRule
                            {
                                Type = parts[0].Trim().ToUpperInvariant(),
                                Keyword = parts[1].Trim().ToLowerInvariant(),
                                Target = parts[2].Trim()
                            });
                        }
                    }
                    SaveCustomAliases();
                }

                foreach (var r in customRules)
                {
                    if (r.Type == "CAR") carAliases[r.Keyword] = r.Target;
                    else if (r.Type == "TRACK") trackAliases[r.Keyword] = r.Target;
                }
            }
            catch (Exception ex)
            {
                LogMsg("[WARN] Failed reading custom aliases: " + ex.Message, "#FBBF24");
            }
            RefreshAliasListUI();
        }

        private void SaveCustomAliases()
        {
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                string json = ser.Serialize(customRules);
                File.WriteAllText(customAliasFile, FormatJson(json), Encoding.UTF8);
            }
            catch (Exception ex)
            {
                LogMsg("[ERROR] Could not save custom aliases JSON: " + ex.Message, "#F85149");
            }
            RefreshAliasListUI();
        }

        private void RefreshAliasListUI()
        {
            if (lstAliases == null) return;
            lstAliases.Items.Clear();
            foreach (var r in customRules) lstAliases.Items.Add(r);
            if (tabAliases != null) tabAliases.Header = "Custom Aliases (" + customRules.Count + ")";
        }

        private void SaveAliasRule_Click(object sender, RoutedEventArgs e)
        {
            string type = (cmbAliasType.SelectedItem ?? "TRACK").ToString().ToUpperInvariant();
            string kw = Regex.Replace((txtAliasKeyword.Text ?? "").Trim(), "[^a-zA-Z0-9]", "").ToLowerInvariant();
            string tgt = (txtAliasTarget.Text ?? "").Trim();

            if (kw.Length < 2 || string.IsNullOrEmpty(tgt))
            {
                MessageBox.Show("Enter a keyword (at least 2 characters) and a target folder/track.", "Invalid Rule", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (type == "TRACK")
            {
                bool matched;
                string resolved = ResolveOfficialTrackFolderName(tgt, out matched);
                tgt = NormalizeTrackKey(resolved ?? tgt);
                trackAliases[kw] = tgt;
            }
            else
            {
                carAliases[kw] = tgt.ToLowerInvariant();
            }

            var existing = customRules.FirstOrDefault(r => r.Type == type && r.Keyword.Equals(kw, StringComparison.OrdinalIgnoreCase));
            if (existing != null) existing.Target = tgt;
            else customRules.Add(new CustomAliasRule { Type = type, Keyword = kw, Target = tgt });

            SaveCustomAliases();
            txtAliasKeyword.Text = "";
            txtAliasTarget.Text = "";
            LogMsg("[ALIAS SAVED] " + type + ": '" + kw + "' -> '" + tgt + "'", "#58A6FF");
        }

        private void DeleteAliasRule_Click(object sender, RoutedEventArgs e)
        {
            CustomAliasRule sel = lstAliases.SelectedItem as CustomAliasRule;
            if (sel == null) return;

            customRules.Remove(sel);
            if (sel.Type == "TRACK") trackAliases.Remove(sel.Keyword);
            else if (sel.Type == "CAR") carAliases.Remove(sel.Keyword);

            SaveCustomAliases();
            LogMsg("[ALIAS REMOVED] Deleted rule '" + sel.Keyword + "'", "#FBBF24");
        }

        private static string FormatJson(string json)
        {
            StringBuilder sb = new StringBuilder();
            int indent = 0;
            bool inQuotes = false;
            for (int i = 0; i < json.Length; i++)
            {
                char ch = json[i];
                if (ch == '"' && (i == 0 || json[i - 1] != '\\')) inQuotes = !inQuotes;
                if (!inQuotes)
                {
                    if (ch == '{' || ch == '[')
                    {
                        sb.Append(ch).Append(Environment.NewLine).Append(new string(' ', ++indent * 2));
                        continue;
                    }
                    if (ch == '}' || ch == ']')
                    {
                        sb.Append(Environment.NewLine).Append(new string(' ', --indent * 2)).Append(ch);
                        continue;
                    }
                    if (ch == ',')
                    {
                        sb.Append(ch).Append(Environment.NewLine).Append(new string(' ', indent * 2));
                        continue;
                    }
                    if (ch == ':')
                    {
                        sb.Append(": ");
                        continue;
                    }
                }
                sb.Append(ch);
            }
            return sb.ToString();
        }

        private string DetectInstallDir()
        {
            string[] regPaths =
            {
                @"SOFTWARE\WOW6432Node\iRacing.com\iRacing",
                @"SOFTWARE\iRacing.com\iRacing"
            };
            foreach (string rp in regPaths)
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(rp))
                {
                    if (key != null)
                    {
                        string val = key.GetValue("InstallDir") as string;
                        if (!string.IsNullOrEmpty(val) && Directory.Exists(val)) return val;
                    }
                }
            }
            string[] fallbacks = { @"C:\Program Files (x86)\iRacing", @"C:\Program Files\iRacing", @"D:\iRacing", @"E:\iRacing", @"F:\iRacing" };
            return fallbacks.FirstOrDefault(p => Directory.Exists(Path.Combine(p, "tracks")));
        }

        private List<string> GetOfficialTrackFolders()
        {
            string installDir = DetectInstallDir();
            if (!string.IsNullOrEmpty(installDir))
            {
                string tracksRoot = Path.Combine(installDir, "tracks");
                if (Directory.Exists(tracksRoot))
                {
                    return Directory.GetDirectories(tracksRoot)
                        .Select(Path.GetFileName)
                        .Where(n => !string.IsNullOrEmpty(n))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(n => n)
                        .ToList();
                }
            }
            return new List<string>();
        }

        private void RefreshOfficialTrackList()
        {
            List<string> official = GetOfficialTrackFolders();
            if (official.Count > 0) knownOfficialTracks = official;
            if (cmbAssignTrack != null && knownOfficialTracks.Count > 0)
                cmbAssignTrack.ItemsSource = knownOfficialTracks;
        }

        private string ResolveOfficialTrackFolderName(string inputTrack, out bool matchedOfficial)
        {
            matchedOfficial = false;
            string trimmed = (inputTrack ?? "").Trim();
            if (string.IsNullOrEmpty(trimmed)) return null;

            RefreshOfficialTrackList();

            string cleanInput = NormalizeTrackKey(trimmed);
            string aliasTarget;
            if (trackAliases.TryGetValue(cleanInput, out aliasTarget) && !string.IsNullOrWhiteSpace(aliasTarget))
            {
                string cleanAlias = NormalizeTrackKey(aliasTarget);
                string officialByAlias = knownOfficialTracks.FirstOrDefault(t =>
                    NormalizeTrackKey(t).Equals(cleanAlias, StringComparison.OrdinalIgnoreCase) ||
                    NormalizeTrackKey(t).Contains(cleanAlias));
                if (!string.IsNullOrEmpty(officialByAlias))
                {
                    matchedOfficial = true;
                    return officialByAlias;
                }
                return cleanAlias;
            }

            string exactOfficial = knownOfficialTracks.FirstOrDefault(t => t.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(exactOfficial))
            {
                matchedOfficial = true;
                return exactOfficial;
            }

            string cleanOfficial = knownOfficialTracks.FirstOrDefault(t => NormalizeTrackKey(t) == cleanInput);
            if (!string.IsNullOrEmpty(cleanOfficial))
            {
                matchedOfficial = true;
                return cleanOfficial;
            }

            if (cleanInput.Length >= 3)
            {
                string containsOfficial = knownOfficialTracks.FirstOrDefault(t => NormalizeTrackKey(t).Contains(cleanInput));
                if (!string.IsNullOrEmpty(containsOfficial))
                {
                    matchedOfficial = true;
                    return containsOfficial;
                }
            }

            return !string.IsNullOrEmpty(cleanInput) ? cleanInput : trimmed;
        }

        private static string CanonicalizeTrackCandidate(string candidate, List<TrackEntry> trackLookup, Dictionary<string, string> aliases)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return null;
            string trimmed = candidate.Trim();
            if (IsMalformedMetadataFolder(trimmed)) return null;

            string cleanKey = NormalizeTrackKey(trimmed);
            if (string.IsNullOrEmpty(cleanKey)) return null;

            string aliasTarget;
            if (aliases != null && aliases.TryGetValue(cleanKey, out aliasTarget) && !string.IsNullOrWhiteSpace(aliasTarget))
            {
                string cleanTarget = NormalizeTrackKey(aliasTarget);
                TrackEntry aliasExact = trackLookup.FirstOrDefault(tr => tr.CleanName.Equals(cleanTarget, StringComparison.OrdinalIgnoreCase));
                if (aliasExact != null) return aliasExact.FolderName;

                if (!string.IsNullOrEmpty(cleanTarget)) return cleanTarget;
            }

            TrackEntry exact = trackLookup.FirstOrDefault(tr => tr.CleanName.Equals(cleanKey, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact.FolderName;

            return cleanKey;
        }

        private static string SplitPascalCase(string text)
        {
            string s1 = Regex.Replace(text, "([a-z])([A-Z])", "$1 $2");
            return Regex.Replace(s1, "([A-Z]+)([A-Z][a-z])", "$1 $2");
        }

        private static List<string> GetSearchTokens(string baseFileName, int minLen)
        {
            string splitName = SplitPascalCase(baseFileName);
            string[] variants = new[] { baseFileName.ToLowerInvariant(), splitName.ToLowerInvariant() }.Distinct().ToArray();
            HashSet<string> tokens = new HashSet<string>();

            foreach (string variant in variants)
            {
                string[] rawWords = Regex.Split(variant, @"[\s_.-]+").Where(w => w.Length > 0).ToArray();
                for (int i = 0; i < rawWords.Length - 2; i++)
                {
                    string tri = Regex.Replace(rawWords[i] + rawWords[i + 1] + rawWords[i + 2], "[^a-z0-9]", "");
                    if (tri.Length >= minLen) tokens.Add(tri);
                }
                for (int i = 0; i < rawWords.Length - 1; i++)
                {
                    string pair = Regex.Replace(rawWords[i] + rawWords[i + 1], "[^a-z0-9]", "");
                    if (pair.Length >= minLen) tokens.Add(pair);
                }
                foreach (string w in rawWords)
                {
                    string cw = Regex.Replace(w, "[^a-z0-9]", "");
                    if (cw.Length >= minLen) tokens.Add(cw);
                }
            }
            return tokens.ToList();
        }

        private static string DetectSeasonTag(string textSource)
        {
            if (string.IsNullOrWhiteSpace(textSource)) return null;

            Match mSeasonYear = Regex.Match(textSource, @"(?<![A-Za-z0-9])S([1-4])(1[8-9]|2[0-9])(?![A-Za-z0-9])", RegexOptions.IgnoreCase);
            if (mSeasonYear.Success)
                return mSeasonYear.Groups[2].Value + "S" + mSeasonYear.Groups[1].Value;

            Match mSeason = Regex.Match(textSource, @"(?<![A-Za-z0-9])(?:20)?(1[8-9]|2[0-9])[-_ ]?S([1-4])(?![A-Za-z0-9])", RegexOptions.IgnoreCase);
            if (mSeason.Success)
                return mSeason.Groups[1].Value + "S" + mSeason.Groups[2].Value;

            Match mCompactSeason = Regex.Match(textSource, @"(?<![A-Za-z0-9])(1[8-9]|2[0-9])([1-4])(?![A-Za-z0-9])");
            if (mCompactSeason.Success)
                return mCompactSeason.Groups[1].Value + "S" + mCompactSeason.Groups[2].Value;

            Match mYear = Regex.Match(textSource, @"(?<![0-9])(201[8-9]|202[0-9])(?![0-9])");
            if (mYear.Success)
                return mYear.Groups[1].Value;

            return null;
        }

        private static bool IsSeasonFolderName(string folderName)
        {
            if (string.IsNullOrWhiteSpace(folderName)) return false;
            return Regex.IsMatch(folderName.Trim(), @"^(?:(?:1[8-9]|2[0-9])S[1-4]|201[8-9]|202[0-9])$", RegexOptions.IgnoreCase);
        }

        private static string BuildTrackSeasonDestDir(string carFullPath, string track, string season, bool useSeasonFolders)
        {
            string targetDir = Path.Combine(carFullPath, track);
            if (useSeasonFolders && !string.IsNullOrEmpty(season))
                targetDir = Path.Combine(targetDir, season);

            return targetDir;
        }

        private static int GetEditDistance(string s, string t)
        {
            int n = s.Length, m = t.Length;
            if (n == 0) return m;
            if (m == 0) return n;
            int[,] d = new int[n + 1, m + 1];
            for (int i = 0; i <= n; i++) d[i, 0] = i;
            for (int j = 0; j <= m; j++) d[0, j] = j;
            for (int i = 1; i <= n; i++)
            {
                for (int j = 1; j <= m; j++)
                {
                    int cost = (s[i - 1] == t[j - 1]) ? 0 : 1;
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                }
            }
            return d[n, m];
        }

        private static string GetFileSha256(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = File.OpenRead(path))
            {
                byte[] hash = sha.ComputeHash(fs);
                return BitConverter.ToString(hash);
            }
        }

        private void MoveSetupSafely(string sourcePath, string destDir, string fileName, bool dryRun, int dupModeIndex, List<UndoOperation> undoOps)
        {
            string destPath = Path.Combine(destDir, fileName);
            if (sourcePath.Equals(destPath, StringComparison.OrdinalIgnoreCase)) return;
            if (dryRun) return;

            if (File.Exists(destPath))
            {
                if (GetFileSha256(sourcePath) == GetFileSha256(destPath))
                {
                    File.Delete(sourcePath);
                    return;
                }

                if (dupModeIndex == 1)
                {
                    LogMsg("[SKIP DUP]   Kept existing: " + fileName, "#FBBF24");
                    return;
                }
                else if (dupModeIndex == 2)
                {
                    File.Delete(destPath);
                }
                else
                {
                    string baseName = Path.GetFileNameWithoutExtension(fileName);
                    string ext = Path.GetExtension(fileName);
                    int counter = 1;
                    do
                    {
                        destPath = Path.Combine(destDir, baseName + "_" + counter + ext);
                        counter++;
                    } while (File.Exists(destPath));
                }
            }

            File.Move(sourcePath, destPath);
            if (undoOps != null)
            {
                undoOps.Add(new UndoOperation
                {
                    Action = "MOVE",
                    SourcePath = sourcePath,
                    DestPath = destPath
                });
            }
        }

        private void SaveUndoLog(List<UndoOperation> ops)
        {
            if (ops == null || ops.Count == 0) return;
            try
            {
                UndoSessionLog session = new UndoSessionLog
                {
                    Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    Operations = ops
                };
                JavaScriptSerializer ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                File.WriteAllText(undoLogFile, FormatJson(ser.Serialize(session)), Encoding.UTF8);
                Dispatcher.Invoke(UpdateUndoButtonState);
            }
            catch { }
        }

        private void UpdateUndoButtonState()
        {
            if (btnUndoSort == null) return;
            btnUndoSort.IsEnabled = File.Exists(undoLogFile);
        }

        private void UndoLastSort_Click(object sender, RoutedEventArgs e)
        {
            if (!File.Exists(undoLogFile))
            {
                MessageBox.Show("No undo log found.", "Undo Last Sort", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                UndoSessionLog session = ser.Deserialize<UndoSessionLog>(File.ReadAllText(undoLogFile, Encoding.UTF8));
                if (session == null || session.Operations == null || session.Operations.Count == 0) return;

                if (MessageBox.Show("Roll back " + session.Operations.Count + " operation(s) from " + session.Timestamp + "?",
                    "Confirm Undo", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;

                int restored = 0;
                for (int i = session.Operations.Count - 1; i >= 0; i--)
                {
                    UndoOperation op = session.Operations[i];
                    if (op.Action == "MOVE" && File.Exists(op.DestPath))
                    {
                        string srcDir = Path.GetDirectoryName(op.SourcePath);
                        if (!Directory.Exists(srcDir)) Directory.CreateDirectory(srcDir);
                        if (!File.Exists(op.SourcePath))
                        {
                            File.Move(op.DestPath, op.SourcePath);
                            restored++;
                        }
                    }
                    else if (op.Action == "DELETE_EMPTY_DIR" && !Directory.Exists(op.SourcePath))
                    {
                        Directory.CreateDirectory(op.SourcePath);
                    }
                }

                File.Delete(undoLogFile);
                UpdateUndoButtonState();
                ScanUnmatchedOnly();
                LogMsg("[UNDO] Restored " + restored + " setup file(s) to their previous locations.", "#FBBF24");
            }
            catch (Exception ex)
            {
                MessageBox.Show("Undo failed: " + ex.Message, "Undo Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ScanUnmatchedOnly()
        {
            try
            {
                string installDir = DetectInstallDir();
                HashSet<string> officialTrackSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (!string.IsNullOrEmpty(installDir) && Directory.Exists(Path.Combine(installDir, "tracks")))
                {
                    foreach (var d in Directory.GetDirectories(Path.Combine(installDir, "tracks")))
                        officialTrackSet.Add(Path.GetFileName(d));
                }

                var carDirs = Directory.GetDirectories(setupsDir, "*", SearchOption.AllDirectories)
                    .Where(d => !officialTrackSet.Contains(Path.GetFileName(d)) &&
                                !IsSeasonFolderName(Path.GetFileName(d)) &&
                                !IsMalformedMetadataFolder(Path.GetFileName(d)));

                List<UnmatchedItem> list = new List<UnmatchedItem>();
                foreach (string f in Directory.GetFiles(setupsDir, "*.sto", SearchOption.TopDirectoryOnly))
                {
                    string fn = Path.GetFileName(f);
                    list.Add(new UnmatchedItem { Display = "[ROOT] " + fn, FullPath = f, FileName = fn, CarRelPath = "" });
                }

                List<string> carRelList = new List<string>();
                foreach (string cd in carDirs)
                {
                    string rel = cd.Substring(setupsDir.Length + 1);
                    carRelList.Add(rel);
                    foreach (string f in Directory.GetFiles(cd, "*.sto", SearchOption.TopDirectoryOnly))
                    {
                        string fn = Path.GetFileName(f);
                        list.Add(new UnmatchedItem { Display = rel + Path.DirectorySeparatorChar + fn, FullPath = f, FileName = fn, CarRelPath = rel });
                    }
                    foreach (string sd in Directory.GetDirectories(cd).Where(d => IsSeasonFolderName(Path.GetFileName(d))))
                    {
                        string sName = Path.GetFileName(sd);
                        foreach (string f in Directory.GetFiles(sd, "*.sto", SearchOption.TopDirectoryOnly))
                        {
                            string fn = Path.GetFileName(f);
                            list.Add(new UnmatchedItem { Display = rel + Path.DirectorySeparatorChar + sName + Path.DirectorySeparatorChar + fn, FullPath = f, FileName = fn, CarRelPath = rel });
                        }
                    }
                }

                lstUnmatched.Items.Clear();
                foreach (var item in list) lstUnmatched.Items.Add(item);
                tabUnmatched.Header = "Unmatched Files (" + list.Count + ")";
                statUnmatched.Text = list.Count.ToString();
                cmbAssignCar.ItemsSource = carRelList.OrderBy(x => x).ToList();
            }
            catch { }
        }

        private async Task RunSorterAsync()
        {
            if (isSorting) return;
            isSorting = true;

            bool dryRun = chkDryRun.IsChecked == true;
            bool cleanSeasons = chkCleanSeasons.IsChecked == true;
            bool readStoContent = chkReadStoContent.IsChecked == true;
            int dupMode = cmbDuplicateMode.SelectedIndex;
            bool useSeasonFolders = cmbOrgMode.SelectedIndex == 1;
            string rawIgnorePatterns = txtIgnorePatterns.Text ?? "";

            btnRunSort.IsEnabled = false;
            progressSort.Value = 5;
            txtStatusFooter.Text = "Running setup sorter...";

            await Task.Run(() =>
            {
                List<UndoOperation> undoOps = new List<UndoOperation>();
                try
                {
                    if (dryRun)
                    {
                        LogMsg("[DRY RUN MODE] Previewing changes only - no backup zip, files, or folders will be modified.", "#FBBF24");
                    }
                    else
                    {
                        UpdateStats(0, 0, 0, 0, 6, "Creating pre-sort zip backup in setups folder...");
                        string backupZipPath = CreateInitialSetupsBackupZip();
                        LogMsg("[BACKUP ZIP] Created " + Path.GetFileName(backupZipPath) + " inside setups folder before sorting.", "#58A6FF");
                    }

                    LogMsg("Indexing official iRacing tracks and car folders...", "#58A6FF");
                    UpdateStats(0, 0, 0, 0, 10, "Indexing iRacing installation...");

                    string installDir = DetectInstallDir();
                    List<string> officialTracks = new List<string>();
                    if (!string.IsNullOrEmpty(installDir) && Directory.Exists(Path.Combine(installDir, "tracks")))
                    {
                        officialTracks.AddRange(Directory.GetDirectories(Path.Combine(installDir, "tracks")).Select(Path.GetFileName));
                    }

                    var existingFolders = Directory.GetDirectories(setupsDir, "*", SearchOption.AllDirectories)
                        .Where(d => Path.GetDirectoryName(d) != setupsDir &&
                                    !IsSeasonFolderName(Path.GetFileName(d)) &&
                                    !IsMalformedMetadataFolder(Path.GetFileName(d)))
                        .Select(Path.GetFileName);

                    List<string> allTrackNames = officialTracks.Concat(existingFolders)
                        .Where(n => !string.IsNullOrEmpty(n))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(n => n)
                        .ToList();

                    HashSet<string> officialTrackSet = new HashSet<string>(allTrackNames, StringComparer.OrdinalIgnoreCase);
                    List<TrackEntry> trackLookup = allTrackNames
                        .Select(n => new TrackEntry { CleanName = NormalizeTrackKey(n), FolderName = n })
                        .Where(t => t.CleanName.Length >= 2)
                        .OrderByDescending(t => t.CleanName.Length)
                        .ToList();

                    var carDirs = Directory.GetDirectories(setupsDir, "*", SearchOption.AllDirectories)
                        .Where(d => !officialTrackSet.Contains(Path.GetFileName(d)) &&
                                    !IsSeasonFolderName(Path.GetFileName(d)) &&
                                    !IsMalformedMetadataFolder(Path.GetFileName(d)));

                    List<CarEntry> carMap = new List<CarEntry>();
                    foreach (string cd in carDirs)
                    {
                        string clean = Regex.Replace(Path.GetFileName(cd), @"[\s_-]", "").ToLowerInvariant();
                        if (clean.Length >= 2)
                        {
                            carMap.Add(new CarEntry { CleanName = clean, FullPath = cd, RelPath = cd.Substring(setupsDir.Length + 1) });
                        }
                    }
                    carMap = carMap.OrderByDescending(c => c.CleanName.Length).ToList();

                    int movedCount = 0, createdCount = 0, removedSeasons = 0;
                    List<UnmatchedItem> unmatchedList = new List<UnmatchedItem>();

                    Func<string, CarEntry> registerCar = (relPath) =>
                    {
                        string normRel = relPath.Replace('/', Path.DirectorySeparatorChar);
                        string full = Path.Combine(setupsDir, normRel);
                        if (!Directory.Exists(full))
                        {
                            if (!dryRun) Directory.CreateDirectory(full);
                            LogMsg("[NEW CAR]    Created " + normRel, "#58A6FF");
                            createdCount++;
                        }
                        CarEntry existing = carMap.FirstOrDefault(c => c.FullPath.Equals(full, StringComparison.OrdinalIgnoreCase));
                        if (existing != null) return existing;
                        string clean = Regex.Replace(Path.GetFileName(full), @"[\s_-]", "").ToLowerInvariant();
                        CarEntry entry = new CarEntry { CleanName = clean, FullPath = full, RelPath = full.Substring(setupsDir.Length + 1) };
                        carMap.Add(entry);
                        carMap = carMap.OrderByDescending(c => c.CleanName.Length).ToList();
                        return entry;
                    };

                    Func<string, bool, CarEntry> findCar = (baseName, createMissing) =>
                    {
                        if (string.IsNullOrWhiteSpace(baseName)) return null;
                        string splitLower = SplitPascalCase(baseName).ToLowerInvariant();
                        string cleanFull = Regex.Replace(baseName.ToLowerInvariant(), @"[\s_.-]", "");
                        List<string> tokens = GetSearchTokens(baseName, 2);
                        HashSet<string> wordSet = new HashSet<string>(
                            Regex.Split(splitLower, @"[^a-z0-9]+").Where(w => w.Length > 0),
                            StringComparer.OrdinalIgnoreCase);

                        foreach (CarEntry c in carMap)
                        {
                            if (c.CleanName.Length >= 4 && cleanFull.Contains(c.CleanName))
                                return c;
                        }

                        foreach (string tok in tokens)
                        {
                            if (tok.Length <= 3 && !wordSet.Contains(tok)) continue;

                            string targetStr;
                            if (carAliases.TryGetValue(tok, out targetStr))
                            {
                                string[] targets = targetStr.Split('|');
                                foreach (string t in targets)
                                {
                                    string normT = t.Replace('/', Path.DirectorySeparatorChar);
                                    string cleanT = Regex.Replace(normT, @"[\s_-]", "").ToLowerInvariant();
                                    CarEntry exactOrRel = carMap.FirstOrDefault(c =>
                                        c.RelPath.Equals(normT, StringComparison.OrdinalIgnoreCase) ||
                                        c.CleanName.Equals(cleanT, StringComparison.OrdinalIgnoreCase));
                                    if (exactOrRel != null) return exactOrRel;
                                }

                                if (createMissing && targets.Length > 0 && targets[0].Length >= 2)
                                {
                                    bool isExplicitCarToken = tok.Length >= 4 || wordSet.Contains(tok);
                                    if (isExplicitCarToken)
                                        return registerCar(targets[0]);
                                }
                            }
                        }

                        if (wordSet.Contains("gt3"))
                            return carMap.FirstOrDefault(c => c.CleanName.Contains("gt3"));

                        return null;
                    };

                    Func<string, string> findTrack = (baseName) =>
                    {
                        string cleanFull = NormalizeTrackKey(baseName);
                        List<string> tokens = GetSearchTokens(baseName, 2).Select(NormalizeTrackKey).Where(t => t.Length >= 2).Distinct().ToList();
                        List<string> words = tokens.Where(t => t.Length >= 3).ToList();

                        if (tokens.Contains("watkins") || tokens.Contains("watkinsglen") || cleanFull.Contains("watkins"))
                        {
                            string wgCanon = CanonicalizeTrackCandidate("watkins", trackLookup, trackAliases);
                            if (!string.IsNullOrEmpty(wgCanon)) return wgCanon;
                        }

                        foreach (string tok in tokens)
                        {
                            string target;
                            if (trackAliases.TryGetValue(tok, out target))
                            {
                                string resolvedAlias = CanonicalizeTrackCandidate(target, trackLookup, trackAliases);
                                if (!string.IsNullOrEmpty(resolvedAlias)) return resolvedAlias;
                            }
                        }

                        foreach (TrackEntry tr in trackLookup)
                            if (tr.CleanName.Length >= 5 && cleanFull.Contains(tr.CleanName))
                                return CanonicalizeTrackCandidate(tr.FolderName, trackLookup, trackAliases) ?? tr.FolderName;

                        foreach (string w in words)
                        {
                            if (w.Length < 5 || ignoreWords.Contains(w)) continue;
                            TrackEntry sub = trackLookup.FirstOrDefault(tr => tr.CleanName.Contains(w));
                            if (sub != null)
                                return CanonicalizeTrackCandidate(sub.FolderName, trackLookup, trackAliases) ?? sub.FolderName;
                        }

                        foreach (string w in words)
                        {
                            if (w.Length < 6 || ignoreWords.Contains(w)) continue;
                            foreach (TrackEntry tr in trackLookup)
                            {
                                if (Math.Abs(w.Length - tr.CleanName.Length) <= 1 && GetEditDistance(w, tr.CleanName) == 1)
                                    return CanonicalizeTrackCandidate(tr.FolderName, trackLookup, trackAliases) ?? tr.FolderName;
                            }
                        }
                        return null;
                    };

                    UpdateStats(movedCount, createdCount, removedSeasons, unmatchedList.Count, 18, "Rescuing setups from combined/malformed folders...");
                    var malformedDirs = Directory.GetDirectories(setupsDir, "*", SearchOption.AllDirectories)
                        .Where(d => IsMalformedMetadataFolder(Path.GetFileName(d)))
                        .OrderByDescending(d => d.Length)
                        .ToList();

                    foreach (string badDir in malformedDirs)
                    {
                        if (!Directory.Exists(badDir)) continue;
                        string badRel = badDir.Substring(setupsDir.Length + 1);
                        string badName = Path.GetFileName(badDir);

                        string folderCarPart = badName;
                        string folderTrackPart = badName;
                        int dashIdx = badName.IndexOf('-');
                        if (dashIdx > 0 && dashIdx < badName.Length - 1)
                        {
                            folderCarPart = badName.Substring(0, dashIdx).Trim();
                            folderTrackPart = badName.Substring(dashIdx + 1).Trim();
                        }

                        foreach (string badFile in Directory.GetFiles(badDir, "*.sto", SearchOption.AllDirectories))
                        {
                            string badFileName = Path.GetFileName(badFile);
                            if (IsFileIgnored(badFileName, rawIgnorePatterns)) continue;

                            string stoMeta = readStoContent ? ReadStoMetadataText(badFile) : "";
                            string combinedHint = badFileName + " " + badName + " " + stoMeta;

                            CarEntry targetCar = findCar(folderCarPart, false) ??
                                                 findCar(combinedHint, false) ??
                                                 carMap.FirstOrDefault(c => badDir.StartsWith(c.FullPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

                            string targetTrack = findTrack(folderTrackPart) ?? findTrack(combinedHint);
                            string targetSeason = useSeasonFolders
                                ? (DetectSeasonTag(Path.GetFileNameWithoutExtension(badFileName)) ?? DetectSeasonTag(badName) ?? DetectSeasonTag(stoMeta))
                                : null;

                            if (targetCar != null && !string.IsNullOrEmpty(targetTrack))
                            {
                                string dest = BuildTrackSeasonDestDir(targetCar.FullPath, targetTrack, targetSeason, useSeasonFolders);
                                if (!Directory.Exists(dest) && !dryRun)
                                {
                                    Directory.CreateDirectory(dest);
                                    createdCount++;
                                }
                                MoveSetupSafely(badFile, dest, badFileName, dryRun, dupMode, undoOps);
                                LogMsg("[RESCUED]    " + badRel + Path.DirectorySeparatorChar + badFileName + "  -->  " + dest.Substring(setupsDir.Length + 1), "#3FB950");
                                movedCount++;
                            }
                            else if (targetCar != null)
                            {
                                MoveSetupSafely(badFile, targetCar.FullPath, badFileName, dryRun, dupMode, undoOps);
                                LogMsg("[RESCUED]    " + badRel + Path.DirectorySeparatorChar + badFileName + "  -->  " + targetCar.RelPath, "#FBBF24");
                                movedCount++;
                            }
                            else
                            {
                                MoveSetupSafely(badFile, setupsDir, badFileName, dryRun, dupMode, undoOps);
                                LogMsg("[RESCUED]    " + badRel + Path.DirectorySeparatorChar + badFileName + "  -->  [ROOT]", "#FBBF24");
                            }
                        }

                        if (cleanSeasons && Directory.Exists(badDir) && Directory.GetFileSystemEntries(badDir).Length == 0)
                        {
                            if (!dryRun)
                            {
                                Directory.Delete(badDir, false);
                                undoOps.Add(new UndoOperation { Action = "DELETE_EMPTY_DIR", SourcePath = badDir });
                            }
                            LogMsg("[CLEANED]    Removed combined/malformed folder: " + badRel, "#A371F7");
                            removedSeasons++;
                        }
                    }

                    if (cleanSeasons && !useSeasonFolders)
                    {
                        UpdateStats(movedCount, createdCount, removedSeasons, unmatchedList.Count, 25, "Unpacking season/year folders...");
                        foreach (CarEntry car in carMap.ToList())
                        {
                            if (!Directory.Exists(car.FullPath)) continue;
                            var seasonDirs = Directory.GetDirectories(car.FullPath, "*", SearchOption.AllDirectories)
                                .Where(d => IsSeasonFolderName(Path.GetFileName(d)))
                                .OrderByDescending(d => d.Length);
                            foreach (string sd in seasonDirs)
                            {
                                string parentDir = Path.GetDirectoryName(sd);
                                string relSeason = sd.Substring(setupsDir.Length + 1);
                                foreach (string sf in Directory.GetFiles(sd, "*.sto", SearchOption.AllDirectories))
                                {
                                    MoveSetupSafely(sf, parentDir, Path.GetFileName(sf), dryRun, dupMode, undoOps);
                                    LogMsg("[UNPACKED]   " + relSeason + Path.DirectorySeparatorChar + Path.GetFileName(sf) + "  -->  " + parentDir.Substring(setupsDir.Length + 1), "#D2A8FF");
                                }
                            }
                        }
                    }

                    UpdateStats(movedCount, createdCount, removedSeasons, unmatchedList.Count, 42, "Scanning .zip files...");
                    string tempExtract = Path.Combine(Path.GetTempPath(), "iRacingSetupExtract");
                    List<string> zipLocs = new List<string> { downloadsDir, setupsDir };
                    zipLocs.AddRange(carMap.Select(c => c.FullPath));
                    foreach (string loc in zipLocs.Distinct())
                    {
                        if (!Directory.Exists(loc)) continue;
                        foreach (string zf in Directory.GetFiles(loc, "*.zip"))
                        {
                            string zfName = Path.GetFileName(zf);
                            if (zfName.StartsWith("setups_backup_", StringComparison.OrdinalIgnoreCase)) continue;

                            bool hasSto = false;
                            using (ZipArchive za = ZipFile.OpenRead(zf))
                                hasSto = za.Entries.Any(e => e.Name.EndsWith(".sto", StringComparison.OrdinalIgnoreCase));

                            if (hasSto)
                            {
                                LogMsg("[EXTRACTING] " + zfName, "#D2A8FF");
                                if (!dryRun)
                                {
                                    if (Directory.Exists(tempExtract)) Directory.Delete(tempExtract, true);
                                    ZipFile.ExtractToDirectory(zf, tempExtract);
                                    foreach (string sf in Directory.GetFiles(tempExtract, "*.sto", SearchOption.AllDirectories))
                                        MoveSetupSafely(sf, loc, Path.GetFileName(sf), false, dupMode, undoOps);
                                    Directory.Delete(tempExtract, true);
                                }
                            }
                        }
                    }

                    UpdateStats(movedCount, createdCount, removedSeasons, unmatchedList.Count, 60, "Matching loose setups to cars...");
                    foreach (string loc in new[] { downloadsDir, setupsDir })
                    {
                        if (!Directory.Exists(loc)) continue;
                        foreach (string file in Directory.GetFiles(loc, "*.sto"))
                        {
                            string fileName = Path.GetFileName(file);
                            if (IsFileIgnored(fileName, rawIgnorePatterns))
                            {
                                LogMsg("[IGNORED]    Skipped by filter: " + fileName, "#8B949E");
                                continue;
                            }

                            string baseName = Path.GetFileNameWithoutExtension(file);
                            CarEntry matchedCar = findCar(baseName, true);
                            if (matchedCar == null && readStoContent)
                            {
                                string stoText = ReadStoMetadataText(file);
                                if (!string.IsNullOrEmpty(stoText))
                                {
                                    matchedCar = findCar(stoText, false);
                                    if (matchedCar != null)
                                        LogMsg("[FILE CAR]   Read inside " + fileName + "  -->  " + matchedCar.RelPath, "#38BDF8");
                                }
                            }

                            if (matchedCar != null)
                            {
                                MoveSetupSafely(file, matchedCar.FullPath, fileName, dryRun, dupMode, undoOps);
                                LogMsg("[CAR MATCH]  " + fileName + "  -->  " + matchedCar.RelPath, "#FBBF24");
                            }
                            else if (loc == setupsDir)
                            {
                                LogMsg("[SKIPPED]    No car match in root setups: " + fileName, "#8B949E");
                                unmatchedList.Add(new UnmatchedItem { Display = "[ROOT] " + fileName, FullPath = file, FileName = fileName, CarRelPath = "" });
                            }
                        }
                    }

                    UpdateStats(movedCount, createdCount, removedSeasons, unmatchedList.Count, 78, "Merging duplicate track folders & sorting setups...");
                    foreach (CarEntry car in carMap.ToList())
                    {
                        if (!Directory.Exists(car.FullPath)) continue;

                        foreach (string existingTrackDir in Directory.GetDirectories(car.FullPath).ToList())
                        {
                            if (!Directory.Exists(existingTrackDir)) continue;
                            string folderName = Path.GetFileName(existingTrackDir);
                            if (IsSeasonFolderName(folderName) || IsMalformedMetadataFolder(folderName)) continue;

                            string canonicalTrack = CanonicalizeTrackCandidate(folderName, trackLookup, trackAliases);
                            if (string.IsNullOrEmpty(canonicalTrack)) continue;

                            string canonTrackDir = Path.Combine(car.FullPath, canonicalTrack);
                            if (existingTrackDir.Equals(canonTrackDir, StringComparison.OrdinalIgnoreCase)) continue;

                            bool targetAlreadyExists = Directory.Exists(canonTrackDir);
                            string normFolder = NormalizeTrackKey(folderName);
                            bool isKnownVariantFolder =
                                normFolder.StartsWith("watkins") ||
                                normFolder.Equals("glen", StringComparison.OrdinalIgnoreCase) ||
                                normFolder.StartsWith("atlanta") ||
                                normFolder.Equals("autoclub", StringComparison.OrdinalIgnoreCase) ||
                                normFolder.Equals("autoclubspeedway", StringComparison.OrdinalIgnoreCase) ||
                                normFolder.Equals("california", StringComparison.OrdinalIgnoreCase) ||
                                normFolder.Equals("laguna", StringComparison.OrdinalIgnoreCase) ||
                                normFolder.Equals("nurburgring", StringComparison.OrdinalIgnoreCase) ||
                                targetAlreadyExists;

                            if (isKnownVariantFolder)
                            {
                                if (!targetAlreadyExists && !dryRun)
                                {
                                    Directory.CreateDirectory(canonTrackDir);
                                    createdCount++;
                                }

                                foreach (string vf in Directory.GetFiles(existingTrackDir, "*.sto", SearchOption.AllDirectories))
                                {
                                    string vfName = Path.GetFileName(vf);
                                    if (IsFileIgnored(vfName, rawIgnorePatterns)) continue;

                                    string mergeDestDir = canonTrackDir;
                                    if (useSeasonFolders)
                                    {
                                        string vfSeason = DetectSeasonTag(Path.GetFileNameWithoutExtension(vf));
                                        if (string.IsNullOrEmpty(vfSeason) && readStoContent)
                                            vfSeason = DetectSeasonTag(ReadStoMetadataText(vf));
                                        if (string.IsNullOrEmpty(vfSeason) && IsSeasonFolderName(Path.GetFileName(Path.GetDirectoryName(vf))))
                                            vfSeason = Path.GetFileName(Path.GetDirectoryName(vf));
                                        if (!string.IsNullOrEmpty(vfSeason))
                                            mergeDestDir = Path.Combine(mergeDestDir, vfSeason);
                                    }

                                    if (!Directory.Exists(mergeDestDir) && !dryRun)
                                    {
                                        Directory.CreateDirectory(mergeDestDir);
                                        createdCount++;
                                    }

                                    MoveSetupSafely(vf, mergeDestDir, vfName, dryRun, dupMode, undoOps);
                                    LogMsg("[MERGED]     " + car.RelPath + Path.DirectorySeparatorChar + folderName + Path.DirectorySeparatorChar + vfName + "  -->  " + mergeDestDir.Substring(car.FullPath.Length + 1), "#3FB950");
                                    movedCount++;
                                }
                            }
                        }

                        string[] carSetups = Directory.GetFiles(car.FullPath, "*.sto", SearchOption.TopDirectoryOnly);
                        foreach (string file in carSetups)
                        {
                            string fileName = Path.GetFileName(file);
                            if (IsFileIgnored(fileName, rawIgnorePatterns))
                            {
                                LogMsg("[IGNORED]    Skipped by filter: " + car.RelPath + Path.DirectorySeparatorChar + fileName, "#8B949E");
                                continue;
                            }

                            string baseName = Path.GetFileNameWithoutExtension(file);
                            string track = findTrack(baseName);
                            if (string.IsNullOrEmpty(track) && readStoContent)
                            {
                                string stoText = ReadStoMetadataText(file);
                                if (!string.IsNullOrEmpty(stoText))
                                {
                                    track = findTrack(stoText);
                                    if (!string.IsNullOrEmpty(track))
                                        LogMsg("[FILE TRACK] Read inside " + fileName + "  -->  " + track, "#38BDF8");
                                }
                            }

                            if (!string.IsNullOrEmpty(track))
                            {
                                string season = null;
                                if (useSeasonFolders)
                                {
                                    season = DetectSeasonTag(baseName);
                                    if (string.IsNullOrEmpty(season) && readStoContent)
                                    {
                                        string seasonStoText = ReadStoMetadataText(file);
                                        season = DetectSeasonTag(seasonStoText);
                                    }
                                }

                                string targetDir = BuildTrackSeasonDestDir(car.FullPath, track, season, useSeasonFolders);

                                if (!Directory.Exists(targetDir))
                                {
                                    if (!dryRun) Directory.CreateDirectory(targetDir);
                                    LogMsg("[NEW FOLDER] Created " + targetDir.Substring(setupsDir.Length + 1), "#58A6FF");
                                    createdCount++;
                                }
                                MoveSetupSafely(file, targetDir, fileName, dryRun, dupMode, undoOps);
                                LogMsg("[SORTED]     " + car.RelPath + Path.DirectorySeparatorChar + fileName + "  -->  " + targetDir.Substring(setupsDir.Length + 1), "#3FB950");
                                movedCount++;
                            }
                            else
                            {
                                LogMsg("[UNSORTED]   Unknown track: " + car.RelPath + Path.DirectorySeparatorChar + fileName, "#F85149");
                                unmatchedList.Add(new UnmatchedItem { Display = car.RelPath + Path.DirectorySeparatorChar + fileName, FullPath = file, FileName = fileName, CarRelPath = car.RelPath });
                            }
                        }

                        if (useSeasonFolders && Directory.Exists(car.FullPath))
                        {
                            foreach (string subDir in Directory.GetDirectories(car.FullPath))
                            {
                                string subName = Path.GetFileName(subDir);
                                if (IsSeasonFolderName(subName) || IsMalformedMetadataFolder(subName)) continue;

                                foreach (string trackFile in Directory.GetFiles(subDir, "*.sto", SearchOption.AllDirectories))
                                {
                                    string trackFileName = Path.GetFileName(trackFile);
                                    if (IsFileIgnored(trackFileName, rawIgnorePatterns)) continue;

                                    string parentDir = Path.GetDirectoryName(trackFile);
                                    if (IsSeasonFolderName(Path.GetFileName(parentDir))) continue;

                                    string trackBase = Path.GetFileNameWithoutExtension(trackFile);
                                    string season = DetectSeasonTag(trackBase);
                                    if (string.IsNullOrEmpty(season) && readStoContent)
                                        season = DetectSeasonTag(ReadStoMetadataText(trackFile));

                                    if (!string.IsNullOrEmpty(season))
                                    {
                                        string seasonTargetDir = Path.Combine(parentDir, season);
                                        if (!Directory.Exists(seasonTargetDir))
                                        {
                                            if (!dryRun) Directory.CreateDirectory(seasonTargetDir);
                                            LogMsg("[SEASON DIR] Created " + seasonTargetDir.Substring(setupsDir.Length + 1), "#58A6FF");
                                            createdCount++;
                                        }
                                        MoveSetupSafely(trackFile, seasonTargetDir, trackFileName, dryRun, dupMode, undoOps);
                                        LogMsg("[SEASON SORT] " + car.RelPath + Path.DirectorySeparatorChar + trackFileName + "  -->  " + seasonTargetDir.Substring(setupsDir.Length + 1), "#3FB950");
                                        movedCount++;
                                    }
                                }
                            }

                            foreach (string legacySeasonDir in Directory.GetDirectories(car.FullPath).Where(d => IsSeasonFolderName(Path.GetFileName(d))))
                            {
                                string legacySeasonName = Path.GetFileName(legacySeasonDir);
                                foreach (string legacyFile in Directory.GetFiles(legacySeasonDir, "*.sto", SearchOption.AllDirectories))
                                {
                                    string legacyFileName = Path.GetFileName(legacyFile);
                                    if (IsFileIgnored(legacyFileName, rawIgnorePatterns)) continue;

                                    string relInsideSeason = Path.GetDirectoryName(legacyFile).Substring(legacySeasonDir.Length).Trim(Path.DirectorySeparatorChar);
                                    string legacyBase = Path.GetFileNameWithoutExtension(legacyFile);

                                    string resolvedTrack = null;
                                    if (!string.IsNullOrEmpty(relInsideSeason))
                                    {
                                        string[] parts = relInsideSeason.Split(new[] { Path.DirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
                                        if (parts.Length > 0) resolvedTrack = CanonicalizeTrackCandidate(parts[0], trackLookup, trackAliases) ?? parts[0];
                                    }
                                    if (string.IsNullOrEmpty(resolvedTrack))
                                        resolvedTrack = findTrack(legacyBase);
                                    if (string.IsNullOrEmpty(resolvedTrack) && readStoContent)
                                        resolvedTrack = findTrack(ReadStoMetadataText(legacyFile));

                                    string season = DetectSeasonTag(legacyBase);
                                    if (string.IsNullOrEmpty(season) && readStoContent)
                                        season = DetectSeasonTag(ReadStoMetadataText(legacyFile));
                                    if (string.IsNullOrEmpty(season))
                                        season = legacySeasonName.ToUpperInvariant();

                                    if (!string.IsNullOrEmpty(resolvedTrack))
                                    {
                                        string migratedDir = BuildTrackSeasonDestDir(car.FullPath, resolvedTrack, season, true);
                                        if (!Directory.Exists(migratedDir))
                                        {
                                            if (!dryRun) Directory.CreateDirectory(migratedDir);
                                            LogMsg("[NEW FOLDER] Created " + migratedDir.Substring(setupsDir.Length + 1), "#58A6FF");
                                            createdCount++;
                                        }
                                        MoveSetupSafely(legacyFile, migratedDir, legacyFileName, dryRun, dupMode, undoOps);
                                        LogMsg("[SEASON TRACK] " + car.RelPath + Path.DirectorySeparatorChar + legacySeasonName + Path.DirectorySeparatorChar + legacyFileName + "  -->  " + migratedDir.Substring(setupsDir.Length + 1), "#3FB950");
                                        movedCount++;
                                    }
                                    else
                                    {
                                        LogMsg("[UNSORTED]   Unknown track in season folder: " + car.RelPath + Path.DirectorySeparatorChar + legacySeasonName + Path.DirectorySeparatorChar + legacyFileName, "#F85149");
                                        unmatchedList.Add(new UnmatchedItem { Display = car.RelPath + Path.DirectorySeparatorChar + legacySeasonName + Path.DirectorySeparatorChar + legacyFileName, FullPath = legacyFile, FileName = legacyFileName, CarRelPath = car.RelPath });
                                    }
                                }
                            }
                        }
                    }

                    if (cleanSeasons)
                    {
                        UpdateStats(movedCount, createdCount, removedSeasons, unmatchedList.Count, 92, "Removing empty leftover folders (including 2008 / 2022)...");
                        var allSubDirs = Directory.GetDirectories(setupsDir, "*", SearchOption.AllDirectories)
                            .OrderByDescending(d => d.Length)
                            .ToList();

                        foreach (string dir in allSubDirs)
                        {
                            if (!Directory.Exists(dir)) continue;
                            string folderName = Path.GetFileName(dir);
                            bool isRootCar = Path.GetDirectoryName(dir).Equals(setupsDir, StringComparison.OrdinalIgnoreCase);
                            bool isKnownTrack = officialTrackSet.Contains(folderName);
                            bool isYearOrSeasonFolder = IsSeasonFolderName(folderName);

                            if ((!isRootCar && !isKnownTrack && Directory.GetFileSystemEntries(dir).Length == 0) ||
                                (isYearOrSeasonFolder && Directory.GetFileSystemEntries(dir).Length == 0))
                            {
                                string relRemoved = dir.Substring(setupsDir.Length + 1);
                                if (!dryRun)
                                {
                                    Directory.Delete(dir, false);
                                    undoOps.Add(new UndoOperation { Action = "DELETE_EMPTY_DIR", SourcePath = dir });
                                }
                                LogMsg("[CLEANED]    Removed empty folder: " + relRemoved, "#A371F7");
                                removedSeasons++;
                            }
                        }
                    }

                    if (!dryRun && undoOps.Count > 0) SaveUndoLog(undoOps);

                    Dispatcher.Invoke(() =>
                    {
                        lstUnmatched.Items.Clear();
                        foreach (var item in unmatchedList) lstUnmatched.Items.Add(item);
                        tabUnmatched.Header = "Unmatched Files (" + unmatchedList.Count + ")";
                        cmbAssignCar.ItemsSource = carMap.Select(c => c.RelPath).OrderBy(x => x).ToList();
                        if (officialTracks.Count > 0)
                            knownOfficialTracks = officialTracks.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n).ToList();
                        cmbAssignTrack.ItemsSource = knownOfficialTracks.Count > 0 ? knownOfficialTracks : allTrackNames;
                    });

                    UpdateStats(movedCount, createdCount, removedSeasons, unmatchedList.Count, 100, "Completed! Sorted " + movedCount + " setup(s).");
                    LogMsg("\nDone! Sorted " + movedCount + " setup(s), created " + createdCount + " folder(s), cleaned " + removedSeasons + " empty folder(s), " + unmatchedList.Count + " unmatched.", "#58A6FF");
                }
                catch (Exception ex)
                {
                    LogMsg("[ERROR] " + ex.Message, "#F85149");
                }
                finally
                {
                    isSorting = false;
                    Dispatcher.Invoke(() => btnRunSort.IsEnabled = true);
                }
            });
        }

        private void AssignAndMove_Click(object sender, RoutedEventArgs e)
        {
            var selectedItems = lstUnmatched.SelectedItems.Cast<UnmatchedItem>().ToList();
            if (selectedItems.Count == 0)
            {
                MessageBox.Show("Select one or more files from the Unmatched Files list first.", "No Files Selected", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string targetCar = (cmbAssignCar.Text ?? "").Trim();
            string rawTrack = (cmbAssignTrack.Text ?? "").Trim();
            string keyword = Regex.Replace((txtLearnKeyword.Text ?? "").Trim(), "[^a-zA-Z0-9]", "").ToLowerInvariant();
            int dupMode = cmbDuplicateMode.SelectedIndex;

            if (string.IsNullOrEmpty(targetCar) && string.IsNullOrEmpty(rawTrack))
            {
                MessageBox.Show("Choose a Target Car Folder and/or Target Track Folder.", "Missing Destination", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string resolvedTrack = null;
            bool matchedOfficial = false;
            if (!string.IsNullOrEmpty(rawTrack))
                resolvedTrack = ResolveOfficialTrackFolderName(rawTrack, out matchedOfficial);

            List<UndoOperation> undoOps = new List<UndoOperation>();
            int movedBatch = 0;

            bool useSeasonFolders = cmbOrgMode.SelectedIndex == 1;
            bool readStoContent = chkReadStoContent.IsChecked == true;

            foreach (UnmatchedItem sel in selectedItems)
            {
                string carFolder = !string.IsNullOrEmpty(targetCar) ? targetCar : sel.CarRelPath;
                string destDir = setupsDir;
                if (!string.IsNullOrEmpty(carFolder)) destDir = Path.Combine(destDir, carFolder);

                if (!string.IsNullOrEmpty(resolvedTrack))
                    destDir = Path.Combine(destDir, resolvedTrack);

                if (useSeasonFolders)
                {
                    string season = DetectSeasonTag(Path.GetFileNameWithoutExtension(sel.FileName));
                    if (string.IsNullOrEmpty(season) && readStoContent && File.Exists(sel.FullPath))
                        season = DetectSeasonTag(ReadStoMetadataText(sel.FullPath));
                    if (!string.IsNullOrEmpty(season))
                        destDir = Path.Combine(destDir, season);
                }

                if (!Directory.Exists(destDir))
                {
                    Directory.CreateDirectory(destDir);
                    int currentFolders = 0;
                    int.TryParse(statFolders.Text, out currentFolders);
                    statFolders.Text = (currentFolders + 1).ToString();
                    string sourceTag = matchedOfficial ? "official iRacing track" : "custom folder";
                    LogMsg("[NEW FOLDER] Created " + destDir.Substring(setupsDir.Length + 1) + " (" + sourceTag + ")", "#58A6FF");
                }

                if (File.Exists(sel.FullPath))
                {
                    MoveSetupSafely(sel.FullPath, destDir, sel.FileName, false, dupMode, undoOps);
                    LogMsg("[MANUAL MOVE] " + sel.FileName + "  -->  " + destDir.Substring(setupsDir.Length + 1), "#3FB950");
                    movedBatch++;
                }

                lstUnmatched.Items.Remove(sel);
            }

            if (movedBatch > 0)
            {
                int currentSorted = 0;
                int.TryParse(statSorted.Text, out currentSorted);
                statSorted.Text = (currentSorted + movedBatch).ToString();
                SaveUndoLog(undoOps);
            }

            if (keyword.Length >= 2)
            {
                if (!string.IsNullOrEmpty(resolvedTrack))
                {
                    string cleanTrack = NormalizeTrackKey(resolvedTrack);
                    trackAliases[keyword] = cleanTrack;
                    var existing = customRules.FirstOrDefault(r => r.Type == "TRACK" && r.Keyword == keyword);
                    if (existing != null) existing.Target = cleanTrack;
                    else customRules.Add(new CustomAliasRule { Type = "TRACK", Keyword = keyword, Target = cleanTrack });
                }
                else if (!string.IsNullOrEmpty(targetCar))
                {
                    string cleanCar = targetCar.ToLowerInvariant();
                    carAliases[keyword] = cleanCar;
                    var existing = customRules.FirstOrDefault(r => r.Type == "CAR" && r.Keyword == keyword);
                    if (existing != null) existing.Target = cleanCar;
                    else customRules.Add(new CustomAliasRule { Type = "CAR", Keyword = keyword, Target = cleanCar });
                }
                SaveCustomAliases();
                LogMsg("[LEARNED]     Saved keyword '" + keyword + "' to iracing_sorter_custom_aliases.json.", "#58A6FF");
                txtLearnKeyword.Text = "";
            }

            int remaining = lstUnmatched.Items.Count;
            tabUnmatched.Header = "Unmatched Files (" + remaining + ")";
            statUnmatched.Text = remaining.ToString();
        }
    }
}
