using System;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;

namespace Mambo
{
    public sealed partial class Form1 : Form
    {
        private TextBox txtIp, txtLog;
        private NumericUpDown numPort;
        private Button btnConnect, btnThemeToggle;
        private bool memoryConnected;
        private bool darkMode;
        private ToolTip toolTips;
        private TabControl mainTabs;
        private TextBox txtDebug;
        private readonly object debugFileLock = new object();

        private TextBox txtAddress, txtValue, txtOriginal;
        private TextBox txtHex, txtFloat, txtDec, txtAscii;

        private TextBox txtSearchStart, txtSearchEnd, txtSearchValue, txtSearchValue2, txtSearchPokeValue;
        private ComboBox cmbSearchType, cmbSearchMode;
        private NumericUpDown numSearchMax, numSearchChunkMb;
        private DataGridView gridSearchResults;
        private ProgressBar progressSearch;
        private Label lblSearchProgress;
        private bool searchCancelRequested;
        private const int ScanUiPumpEveryWords = 4096;
        private readonly List<SearchResultItem> searchResults = new List<SearchResultItem>();

        private TextBox txtFsPath;
        private Label lblFsTitle, lblFsTitleId, lblFsProgress, lblTopTitleInfo;
        private NumericUpDown numFtpPort;
        private DataGridView gridFsEntries;
        private ProgressBar progressFs;
        private bool fsCancelRequested;
        private CancellationTokenSource fsCancellationSource;
        private string currentFsPath = "/vol/content";
        private string currentTitleName = "Current Title Files";
        private string currentTitleId = "FTPiiU not tested";
        private string lastExtractionDestination;
        private readonly List<RemoteFileEntry> fsEntries = new List<RemoteFileEntry>();

        private const uint MaxDumpChunkLength = 0x01000000;

        private ListBox lstProjects, lstMods;
        private TextBox txtProjectName, txtModName, txtSdCardPath, txtSdTitleId;
        private Label lblWorkspacePath, lblSdStatus;

        private string WorkspaceRoot
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mambo", "Projects"); }
        }

        private string CurrentProjectName
        {
            get { return SanitizeFolderName(string.IsNullOrWhiteSpace(currentTitleName) ? "Current Title" : currentTitleName); }
        }

        private string CurrentProjectPath
        {
            get { return Path.Combine(WorkspaceRoot, CurrentProjectName); }
        }

        private TextBox txtDumpStart, txtDumpEnd;
        private ComboBox cmbDumpFormat;
        private ProgressBar progressDump;
        private Label lblDumpProgress;

        private DataGridView gridMultiWrite;
        private TextBox txtMultiPaste;
        private NumericUpDown numMultiBatchSize, numMultiDelay;

        private TreeView treeCollection;
        private readonly List<CodeEntry> codeEntries = new List<CodeEntry>();
        private readonly List<string> collectionFolders = new List<string>();

        private readonly Dictionary<string, string> originalValuesByAddress = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private TextBox txtWriteLogWritten, txtWriteLogRestore;
        private readonly List<string> writeLogOrder = new List<string>();
        private readonly Dictionary<string, string> writeLogWrittenByAddress = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> writeLogRestoreByAddress = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private const string FolderTagPrefix = "FOLDER:";
        private const char FolderSeparator = '/';

        public Form1()
        {
            Text = "MIYABI v20.9";
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(1180, 820);
            Size = new Size(1240, 860);
            LoadOptionalIcon();
            BuildUi();
            ApplyThemeToControlTree(this);
            CfAfterBuild(); // Address tools: drag & drop, hover info, shortcuts, window memory, tab switches
            UpdateThemeToggleButton();
            DebugWrite("APPLICATION", "MIYABI started. Build: " + Application.ProductVersion);
        }

        private void LoadOptionalIcon()
        {
            try
            {
                string dir = Application.StartupPath;

                for (int i = 0; i < 5 && !string.IsNullOrEmpty(dir); i++)
                {
                    string icoPath = Path.Combine(dir, "MIYABI.ico");
                    if (!File.Exists(icoPath)) icoPath = Path.Combine(dir, "Mambo.ico");
                    if (File.Exists(icoPath))
                    {
                        Icon = new Icon(icoPath);
                        return;
                    }

                    string pngPath = Path.Combine(dir, "MIYABI.png");
                    if (!File.Exists(pngPath)) pngPath = Path.Combine(dir, "mamboicon.png");
                    if (File.Exists(pngPath))
                    {
                        using (Bitmap bitmap = new Bitmap(pngPath))
                        {
                            IntPtr handle = bitmap.GetHicon();
                            Icon = Icon.FromHandle(handle);
                        }

                        return;
                    }

                    DirectoryInfo parent = Directory.GetParent(dir);
                    dir = parent == null ? null : parent.FullName;
                }
            }
            catch
            {
                // Icon is optional.
            }
        }

        // Logo next to the version in the top bar (MIYABI_logo.png next to the exe). Optional.
        private PictureBox LoadTopLogo()
        {
            try
            {
                string path = Path.Combine(Application.StartupPath, "MIYABI_logo.png");
                if (!File.Exists(path)) return null;
                Image img;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read)) img = Image.FromStream(fs);
                int h = 30;
                int w = Math.Max(1, img.Width * h / Math.Max(1, img.Height));
                var bmp = new Bitmap(img, new Size(w, h));
                img.Dispose();
                var pb = new PictureBox { Image = bmp, Size = new Size(w, h), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Transparent, Margin = new Padding(0, 0, 6, 0) };
                Tip(pb, "MIYABI");
                return pb;
            }
            catch
            {
                return null;
            }
        }

        private void BuildUi()
        {
            toolTips = new ToolTip();
            toolTips.AutoPopDelay = 15000;
            toolTips.InitialDelay = 400;
            toolTips.ReshowDelay = 100;
            toolTips.ShowAlways = true;

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(10) };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 66));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 34));
            Controls.Add(root);

            var top = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
            PictureBox logo = LoadTopLogo();
            if (logo != null) top.Controls.Add(logo);
            else top.Controls.Add(new Label { Text = "MIYABI", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Padding = new Padding(0, 7, 4, 0) });
            top.Controls.Add(new Label { Text = "v20.9", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Padding = new Padding(0, 7, 8, 0) });
            lblTopTitleInfo = new Label { Text = "Title: Not detected", AutoSize = true, Padding = new Padding(0, 7, 18, 0) };
            Tip(lblTopTitleInfo, "The running game: name and title ID, read automatically when you connect (plugin v6.1), or through FTPiiU, or the name you set.");
            top.Controls.Add(lblTopTitleInfo);
            var btnGameName = new Button { Text = "Set Game Name...", AutoSize = true };
            btnGameName.Click += delegate { try { GiSetNameByHand(); } catch (Exception ex) { HandleException("Set Game Name", ex); } };
            Tip(btnGameName, "Type a name for the running game yourself (only needed when MIYABI can't read it).");
            top.Controls.Add(btnGameName);
            top.Controls.Add(new Label { Text = "Wii U IP:", AutoSize = true, Padding = new Padding(0, 7, 0, 0) });
            txtIp = new TextBox { Text = "192.168.0.173", Width = 130 };
            Tip(txtIp, "IP address of the Wii U running the Mambo plugin.");
            top.Controls.Add(txtIp);
            top.Controls.Add(new Label { Text = "Port:", AutoSize = true, Padding = new Padding(12, 7, 0, 0) });
            numPort = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = 7333, Width = 70 };
            Tip(numPort, "TCP port used by the Mambo plugin. Default is 7333.");
            top.Controls.Add(numPort);

            btnConnect = new Button { Text = "Connect", Width = 100 };
            btnConnect.Click += async delegate { await RunSafeAsync(ToggleMemoryConnectionAsync); };
            Tip(btnConnect, "Tests the Mambo plugin connection. After connecting, click again to disconnect.");
            top.Controls.Add(btnConnect);
            ReconnectSetup(top);
            AddButton(top, "Clear Log", 90, delegate { txtLog.Clear(); }, "Clears the log box.");
            btnThemeToggle = new Button { Text = "🌙", Width = 42 };
            btnThemeToggle.Click += delegate { ToggleTheme(); };
            Tip(btnThemeToggle, "Toggles light mode and dark mode.");
            top.Controls.Add(btnThemeToggle);
            root.Controls.Add(top, 0, 0);

            mainTabs = new TabControl { Dock = DockStyle.Fill, ShowToolTips = true };
            AddTab(mainTabs, BuildReadWriteTab(), "Read, write, and restore a single 32-bit address.");
            AddTab(mainTabs, BuildAddressTesterTab(), "Find out what an address does: blink, sweep, freeze, nearby memory and notes.");
            AddTab(mainTabs, BuildCodeTab(), "Disassembler: find which game code uses an address and see what a function reads.");
            AddTab(mainTabs, FdBuildFinderTab(), "Search values, compare two game states, find float tables and text.");
            AddTab(mainTabs, McBuildTab(), "Your finds as codes that MIYABI applies while you play.");
            AddTab(mainTabs, ChtBuildTab(), "Cheats with many lines that switch on and off as one (like 3-line god mode).");
            AddTab(mainTabs, LtBuildTab(), "Breakpoints, copy every frame, button activators, position slots and a memory viewer (needs MiniGeckou v6).");
            AddTab(mainTabs, CrBuildTab(), "Crash reports: where the game crashed, why, who called it and whether one of your codes is involved (needs MiniGeckou v0.8.4).");
            AddTab(mainTabs, TmBuildTab(), "Clock, stopwatch with laps and a countdown for timing tests.");
            AddTab(mainTabs, PgBuildTab(), "Your own progress list: to do, in progress, on hold, done, not possible - with notes and codes per item.");
            AddTab(mainTabs, PtrBuildTab(), "Pointer scanner, pointer calculator and number converter, for things that move every game start.");
            AddTab(mainTabs, BuildSearchTab(), "Full range chunked scan for hex, float, decimal, or ASCII values.");
            AddTab(mainTabs, BuildCurrentTitleFilesTab(), "Browse and extract files from the currently running title under /vol/content.");
            AddTab(mainTabs, BuildDumpTab(), "Dump a memory range as TXT or BIN.");
            AddTab(mainTabs, BdBuildTab(), "Big dumps: whole game code + data at once, ready-made ranges, compare dumps, find text in dumps.");
            AddTab(mainTabs, BuildMultiWriteTab(), "Cheat Engine-style address/value table for many writes.");
            AddTab(mainTabs, BuildWriteLogTab(), "Clean list of written values and restore values.");
            AddTab(mainTabs, BuildCollectionTab(), "Save code notes into folders.");
            AddTab(mainTabs, BuildDebugTab(), "View, copy, save, and clear detailed application error logs.");
            root.Controls.Add(mainTabs, 0, 1);

            txtLog = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Both, Font = new Font("Consolas", 10f), WordWrap = false };
            Tip(txtLog, "Connection, read, write, dump, and error output.");
            root.Controls.Add(txtLog, 0, 2);
        }

        private void AddTab(TabControl tabs, TabPage page, string tip)
        {
            page.ToolTipText = tip;
            tabs.TabPages.Add(page);
        }

        private TabPage BuildReadWriteTab()
        {
            var page = new TabPage("Read / Write");
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(10) };
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.Controls.Add(panel);

            var fields = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false };
            fields.Controls.Add(new Label { Text = "Address:", AutoSize = true, Padding = new Padding(0, 7, 0, 0) });
            txtAddress = new TextBox { Text = "10502E54", Width = 230 };
            txtAddress.TextChanged += delegate { RefreshOriginalForCurrentAddress(); };
            Tip(txtAddress, "8-digit 32-bit address, for example 10502E54.");
            fields.Controls.Add(txtAddress);
            fields.Controls.Add(new Label { Text = "Value:", AutoSize = true, Padding = new Padding(12, 7, 0, 0) });
            txtValue = new TextBox { Text = "40000000", Width = 145 };
            Tip(txtValue, "8-digit value to write, for example 40000000 for float 2.0.");
            fields.Controls.Add(txtValue);
            fields.Controls.Add(new Label { Text = "Original value:", AutoSize = true, Padding = new Padding(12, 7, 0, 0) });
            txtOriginal = new TextBox { Width = 145, ReadOnly = true };
            Tip(txtOriginal, "Captured real original value. Restore writes this value only.");
            fields.Controls.Add(txtOriginal);
            // v18.9: Read / Write / Restore sit right behind the Original value box
            AddButton(fields, "Read", 90, async delegate { await RunSafeAsync(ReadAsync); }, "Reads the current address and captures original value only if it was not already captured.");
            AddButton(fields, "Write", 90, async delegate { await RunSafeAsync(WriteAsync); }, "Captures the real original value first, then writes the value.");
            AddButton(fields, "Restore Original", 135, async delegate { await RunSafeAsync(RestoreOriginalAsync); }, "Writes the captured original value back. It will not use the last written value.");
            panel.Controls.Add(fields, 0, 0);

            // v18.9: Float + and Float - on two lines (6 each), under the Address box
            var actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(0, 2, 0, 4) };
            var plusRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            var minusRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            foreach (float amount in new float[] { 1f, 5f, 10f, 20f, 50f, 100f })
            {
                float delta = amount;
                AddButton(plusRow, "Float +" + amount.ToString("0", CultureInfo.InvariantCulture), 90, delegate { AdjustValueFloat(delta); }, "Adds " + amount.ToString("0", CultureInfo.InvariantCulture) + ".0 to the value box as a float.");
            }
            foreach (float amount in new float[] { 1f, 5f, 10f, 20f, 50f, 100f })
            {
                float delta = -amount;
                AddButton(minusRow, "Float -" + amount.ToString("0", CultureInfo.InvariantCulture), 90, delegate { AdjustValueFloat(delta); }, "Subtracts " + amount.ToString("0", CultureInfo.InvariantCulture) + ".0 from the value box as a float.");
            }
            actions.Controls.Add(plusRow);
            actions.Controls.Add(minusRow);
            panel.Controls.Add(actions, 0, 1);

            // v19.8: the converter boxes had disappeared (docked table inside an auto-size box collapsed).
            // Now plain rows without docking, so the box always shows them. Plus a UTF-16 text tool.
            var converter = new GroupBox { Text = "Converter", Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8) };
            Tip(converter, "Convert between hex, float, decimal, and ASCII. Also makes UTF-16 text lines.");
            var conv = new FlowLayoutPanel { Location = new Point(10, 22), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false };

            var row1 = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            row1.Controls.Add(new Label { Text = "Hex:", AutoSize = true, Padding = new Padding(0, 7, 0, 0) });
            txtHex = new TextBox { Width = 135 };
            Tip(txtHex, "8-digit hex value.");
            row1.Controls.Add(txtHex);
            row1.Controls.Add(new Label { Text = "Float:", AutoSize = true, Padding = new Padding(8, 7, 0, 0) });
            txtFloat = new TextBox { Width = 135 };
            Tip(txtFloat, "Float value, for example 2 or 1.5.");
            row1.Controls.Add(txtFloat);
            row1.Controls.Add(new Label { Text = "Dec:", AutoSize = true, Padding = new Padding(8, 7, 0, 0) });
            txtDec = new TextBox { Width = 135 };
            Tip(txtDec, "Unsigned decimal value.");
            row1.Controls.Add(txtDec);
            row1.Controls.Add(new Label { Text = "ASCII:", AutoSize = true, Padding = new Padding(8, 7, 0, 0) });
            txtAscii = new TextBox { Width = 135 };
            Tip(txtAscii, "Up to 4 ASCII characters converted into one 32-bit value.");
            row1.Controls.Add(txtAscii);
            conv.Controls.Add(row1);

            var cb = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            AddButton(cb, "Hex → All", 110, ConvertFromHex, "Decode hex into float, decimal, and ASCII.");
            AddButton(cb, "Float → Hex", 110, ConvertFloatToHex, "Encode float as 32-bit hex.");
            AddButton(cb, "Dec → Hex", 110, ConvertDecToHex, "Encode decimal as 32-bit hex.");
            AddButton(cb, "ASCII → Hex", 110, ConvertAsciiToHex, "Encode ASCII into 32-bit hex.");
            AddButton(cb, "Use Hex as Value", 130, delegate { txtValue.Text = CleanHex(txtHex.Text); }, "Copies the converter hex into the write value box.");
            conv.Controls.Add(cb);

            conv.Controls.Add(BuildUtf16Tool());

            converter.Controls.Add(conv);
            panel.Controls.Add(converter, 0, 2);

            return page;
        }

        private TabPage BuildSearchTab()
        {
            var page = new TabPage("Search");
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 8, Padding = new Padding(10) };
            for (int i = 0; i < 6; i++) panel.ColumnStyles.Add(new ColumnStyle(i % 2 == 0 ? SizeType.AutoSize : SizeType.Absolute, i % 2 == 0 ? 0 : 170));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.Controls.Add(panel);

            panel.Controls.Add(new Label { Text = "Start address:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            txtSearchStart = new TextBox { Text = "10500000", Width = 150 };
            Tip(txtSearchStart, "First address to scan. Large ranges are dumped in chunks.");
            panel.Controls.Add(txtSearchStart, 1, 0);
            panel.Controls.Add(new Label { Text = "End address:", AutoSize = true, Anchor = AnchorStyles.Left }, 2, 0);
            txtSearchEnd = new TextBox { Text = "13000000", Width = 150 };
            Tip(txtSearchEnd, "End address for the scan range. Example full MK8 area: 13000000.");
            panel.Controls.Add(txtSearchEnd, 3, 0);

            panel.Controls.Add(new Label { Text = "Search type:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
            cmbSearchMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
            cmbSearchMode.Items.AddRange(new object[] { "Exact Value", "Unknown Initial Value", "Changed Value", "Unchanged Value", "Increased Value", "Decreased Value", "Greater Than", "Less Than", "Between" });
            cmbSearchMode.SelectedIndex = 0;
            cmbSearchMode.SelectedIndexChanged += delegate { UpdateSearchModeUi(); };
            Tip(cmbSearchMode, "First Scan starts a new search. Next Scan filters the current results with any type. Changed/Increased/Decreased compare with the previous scan.");
            panel.Controls.Add(cmbSearchMode, 1, 1);

            panel.Controls.Add(new Label { Text = "Value type:", AutoSize = true, Anchor = AnchorStyles.Left }, 2, 1);
            cmbSearchType = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
            cmbSearchType.Items.AddRange(new object[] { "Hex", "Float", "Dec", "ASCII" });
            cmbSearchType.SelectedIndex = 0;
            Tip(cmbSearchType, "How values are converted and compared.");
            panel.Controls.Add(cmbSearchType, 3, 1);

            panel.Controls.Add(new Label { Text = "Value:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
            txtSearchValue = new TextBox { Text = "3F800000", Width = 150 };
            Tip(txtSearchValue, "Main value. Used by Exact, Greater Than, Less Than, and Between.");
            panel.Controls.Add(txtSearchValue, 1, 2);
            panel.Controls.Add(new Label { Text = "Value 2:", AutoSize = true, Anchor = AnchorStyles.Left }, 2, 2);
            txtSearchValue2 = new TextBox { Text = "40000000", Width = 150 };
            Tip(txtSearchValue2, "Second value for Between searches.");
            panel.Controls.Add(txtSearchValue2, 3, 2);
            panel.Controls.Add(new Label { Text = "Max:", AutoSize = true, Anchor = AnchorStyles.Left }, 4, 2);
            numSearchMax = new NumericUpDown { Minimum = 0, Maximum = 1000000000, Value = 0, Width = 120 };
            Tip(numSearchMax, "Maximum matches to keep. 0 means unlimited/no scan result cap.");
            panel.Controls.Add(numSearchMax, 5, 2);

            panel.Controls.Add(new Label { Text = "Chunk MB:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 3);
            numSearchChunkMb = new NumericUpDown { Minimum = 1, Maximum = 16, Value = 4, Width = 120 };
            Tip(numSearchChunkMb, "Dump chunk size. Smaller chunks make Stop Scan respond sooner. 16 MB is the plugin-safe maximum.");
            panel.Controls.Add(numSearchChunkMb, 1, 3);
            panel.Controls.Add(new Label { Text = "Poke/Add value:", AutoSize = true, Anchor = AnchorStyles.Left }, 2, 3);
            txtSearchPokeValue = new TextBox { Text = "40000000", Width = 150 };
            Tip(txtSearchPokeValue, "Value used by Mass Poke and Add to Multi-write. It uses the selected Value Type conversion.");
            panel.Controls.Add(txtSearchPokeValue, 3, 3);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            AddButton(buttons, "First Scan", 120, async delegate { await RunSafeAsync(SearchFirstScanAsync); }, "Exact/filtered scans now. Unknown/changed scans take the first snapshot.");
            AddButton(buttons, "Next Scan", 120, async delegate { await RunSafeAsync(SearchNextScanAsync); }, "Filters the current results with the chosen search type (Exact, Between, Decreased, ...).");
            AddButton(buttons, "Reset Scan", 120, ResetSearchSnapshot, "Clears the saved search snapshot and result table.");
            AddButton(buttons, "Stop Scan", 120, delegate { searchCancelRequested = true; }, "Requests the active scan to stop after the current chunk.");
            AddButton(buttons, "Save Results...", 110, SearchSaveResults, "Saves the result list (address + value) to a file, so you can continue later, even after a restart.");
            AddButton(buttons, "Load Results...", 110, SearchLoadResults, "Loads saved results. Then a Next Scan with 'Changed Value' compares the game now with the saved values - no new First Scan needed.");
            panel.Controls.Add(buttons, 0, 4);
            panel.SetColumnSpan(buttons, 6);

            var progressPanel = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 1 };
            progressPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            progressPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
            progressSearch = new ProgressBar { Dock = DockStyle.Fill, Minimum = 0, Maximum = 100, Height = 18 };
            lblSearchProgress = new Label { Text = "Idle", AutoSize = true, Anchor = AnchorStyles.Left };
            progressPanel.Controls.Add(progressSearch, 0, 0);
            progressPanel.Controls.Add(lblSearchProgress, 1, 0);
            panel.Controls.Add(progressPanel, 0, 5);
            panel.SetColumnSpan(progressPanel, 6);

            var resultActions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            AddButton(resultActions, "Dump Results", 115, DumpSearchResults, "Saves all current search results as TXT address/value lines or BIN address/value pairs.");
            AddButton(resultActions, "Copy Address", 115, delegate { CopySelectedSearchAddresses(); }, "Copies selected result addresses only.");
            AddButton(resultActions, "Copy All Addresses", 145, CopyAllSearchAddresses, "Copies every result address.");
            AddButton(resultActions, "Copy Addr+Value", 130, delegate { CopySelectedSearchAddressValues(); }, "Copies selected search results as ADDRESS VALUE lines.");
            AddButton(resultActions, "Copy All Addr+Value", 155, CopyAllSearchAddressValues, "Copies every search result as ADDRESS VALUE lines.");
            AddButton(resultActions, "Add Selected", 110, delegate { AddSearchResultsToMultiWrite(false); }, "Adds selected search results to the Multi-write table using the Poke/Add value.");
            AddButton(resultActions, "Add All", 90, delegate { AddSearchResultsToMultiWrite(true); }, "Adds all current search results to the Multi-write table using the Poke/Add value.");
            AddButton(resultActions, "Poke Selected", 120, async delegate { await RunSafeAsync(async delegate { await MassPokeSearchResultsAsync(false); }); }, "Writes the Poke/Add value to all selected search result addresses.");
            AddButton(resultActions, "Poke All", 95, async delegate { await RunSafeAsync(async delegate { await MassPokeSearchResultsAsync(true); }); }, "Writes the Poke/Add value to every current search result address.");
            AddButton(resultActions, "Remove Selected", 125, delegate { SearchRemoveSelected(); }, "Deletes the selected addresses from the result list (the game is not changed).");
            AddButton(resultActions, "Keep Selected", 115, delegate { SearchKeepSelected(); }, "Keeps only the selected addresses and deletes the rest from the list.");
            AddButton(resultActions, "Delete All Addresses", 150, delegate { SearchClearList(); }, "Deletes every address from the result list in one click (your Start/End/type boxes stay as they are).");
            panel.Controls.Add(resultActions, 0, 6);
            panel.SetColumnSpan(resultActions, 6);

            gridSearchResults = new DataGridView { Dock = DockStyle.Fill, AllowUserToAddRows = false, ReadOnly = true, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = true, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
            Tip(gridSearchResults, "Full scan results. Max 0 means MIYABI keeps adding results until the scan ends or you stop it.");
            AddGridColumn(gridSearchResults, "Address", "Address");
            AddGridColumn(gridSearchResults, "Value", "Value");
            AddGridColumn(gridSearchResults, "OldValue", "Old Value");
            gridSearchResults.VirtualMode = true;
            gridSearchResults.CellValueNeeded += GridSearchResults_CellValueNeeded;
            gridSearchResults.CellDoubleClick += GridSearchResults_CellDoubleClick;
            gridSearchResults.KeyDown += GridSearchResults_KeyDown;
            gridSearchResults.ContextMenuStrip = BuildSearchResultsMenu();
            panel.Controls.Add(gridSearchResults, 0, 7);
            panel.SetColumnSpan(gridSearchResults, 6);

            UpdateSearchModeUi();
            return page;
        }

        private TabPage BuildCurrentTitleFilesTab()
        {
            var page = new TabPage("Current Game Files");
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(10) };
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.Controls.Add(panel);

            var titlePanel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
            titlePanel.Controls.Add(new Label { Text = "Source:", AutoSize = true, Padding = new Padding(0, 7, 0, 0) });
            lblFsTitle = new Label { Text = currentTitleName, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Padding = new Padding(0, 7, 15, 0) };
            titlePanel.Controls.Add(lblFsTitle);
            titlePanel.Controls.Add(new Label { Text = "FTP server:", AutoSize = true, Padding = new Padding(0, 7, 0, 0) });
            lblFsTitleId = new Label { Text = currentTitleId, AutoSize = true, Font = new Font("Consolas", 9f), Padding = new Padding(0, 7, 0, 0) };
            titlePanel.Controls.Add(lblFsTitleId);
            panel.Controls.Add(titlePanel, 0, 0);

            var pathPanel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false };
            pathPanel.Controls.Add(new Label { Text = "Remote path:", AutoSize = true, Padding = new Padding(0, 7, 0, 0) });
            txtFsPath = new TextBox { Text = currentFsPath, Width = 430 };
            Tip(txtFsPath, "Only the current title content mount and its subfolders are allowed: /vol/content.");
            pathPanel.Controls.Add(txtFsPath);
            AddButton(pathPanel, "Go", 70, async delegate { await RunSafeAsync(LoadFsDirectoryFromTextAsync); }, "Opens the path entered in the path box.");
            AddButton(pathPanel, "Up", 70, async delegate { await RunSafeAsync(NavigateFsUpAsync); }, "Opens the parent folder without leaving /vol/content.");
            AddButton(pathPanel, "Refresh", 90, async delegate { await RunSafeAsync(RefreshCurrentFsDirectoryAsync); }, "Reloads the current folder.");
            panel.Controls.Add(pathPanel, 0, 1);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
            actions.Controls.Add(new Label { Text = "FTPiiU port:", AutoSize = true, Padding = new Padding(0, 7, 0, 0) });
            numFtpPort = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = 21, Width = 75 };
            Tip(numFtpPort, "FTPiiU port shown in the Aroma plugin menu. Default is 21.");
            actions.Controls.Add(numFtpPort);
            AddButton(actions, "Test FTP", 95, async delegate { await RunSafeAsync(TestFtpConnectionAsync); }, "Tests FTPiiU using the Wii U IP above and this FTP port, then opens /vol/content.");
            AddButton(actions, "Extract Selected", 130, async delegate { await RunSafeAsync(ExtractSelectedFsEntriesAsync); }, "Extracts the selected files or folders directly into the chosen location while preserving the game folders below /vol/content.");
            AddButton(actions, "Extract This Folder", 145, async delegate { await RunSafeAsync(ExtractCurrentFsFolderAsync); }, "Extracts the currently open folder directly into the chosen location while preserving its game folder structure.");
            AddButton(actions, "Stop Extraction", 120, CancelFsOperation, "Cancels the active FTP extraction and deletes the incomplete .part file.");
            panel.Controls.Add(actions, 0, 2);

            var note = new Label
            {
                Text = "Uses FTPiiU and is limited to /fs/vol/content, shown here as /vol/content. Double-click a folder to open it.",
                Dock = DockStyle.Top,
                AutoSize = true
            };
            panel.Controls.Add(note, 0, 3);

            var progressPanel = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 1 };
            progressPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            progressPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 330));
            progressFs = new ProgressBar { Dock = DockStyle.Fill, Minimum = 0, Maximum = 100, Height = 18 };
            lblFsProgress = new Label { Text = "Idle", AutoSize = true, Anchor = AnchorStyles.Left };
            progressPanel.Controls.Add(progressFs, 0, 0);
            progressPanel.Controls.Add(lblFsProgress, 1, 0);
            panel.Controls.Add(progressPanel, 0, 4);

            gridFsEntries = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                ReadOnly = true,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = true,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                VirtualMode = true
            };
            Tip(gridFsEntries, "Files and folders returned by FTPiiU from /fs/vol/content.");
            AddGridColumn(gridFsEntries, "Name", "Name");
            AddGridColumn(gridFsEntries, "Type", "Type");
            AddGridColumn(gridFsEntries, "Size", "Size");
            gridFsEntries.Columns[0].FillWeight = 62;
            gridFsEntries.Columns[1].FillWeight = 14;
            gridFsEntries.Columns[2].FillWeight = 24;
            gridFsEntries.CellValueNeeded += GridFsEntries_CellValueNeeded;
            gridFsEntries.CellDoubleClick += GridFsEntries_CellDoubleClick;
            panel.Controls.Add(gridFsEntries, 0, 5);

            return page;
        }



        private TabPage BuildProjectsTab()
        {
            var page = new TabPage("Projects");
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(10) };
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.Controls.Add(panel);

            lblWorkspacePath = new Label { AutoSize = true, Text = "Workspace: " + WorkspaceRoot, Padding = new Padding(0, 5, 0, 8) };
            panel.Controls.Add(lblWorkspacePath, 0, 0);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
            txtProjectName = new TextBox { Width = 220, Text = CurrentProjectName };
            actions.Controls.Add(new Label { Text = "Project name:", AutoSize = true, Padding = new Padding(0, 7, 0, 0) });
            actions.Controls.Add(txtProjectName);
            AddButton(actions, "Create Project", 115, delegate { CreateProject(); }, "Creates Extracted Files, Mods, and Backups folders.");
            AddButton(actions, "Open Project", 105, delegate { OpenSelectedProject(); }, "Opens the selected project in File Explorer.");
            AddButton(actions, "Refresh", 80, delegate { RefreshProjects(); }, "Refreshes the project list.");
            panel.Controls.Add(actions, 0, 1);

            lstProjects = new ListBox { Dock = DockStyle.Fill };
            panel.Controls.Add(lstProjects, 0, 2);
            panel.Controls.Add(new Label { AutoSize = true, Text = "Game file extraction asks you where the files should be saved." }, 0, 3);
            page.Enter += delegate { RefreshProjects(); };
            return page;
        }

        private TabPage BuildModsTab()
        {
            var page = new TabPage("Mods");
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(10) };
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.Controls.Add(panel);

            panel.Controls.Add(new Label { AutoSize = true, Text = "Local mod workspace and SD card deployment", Padding = new Padding(0, 5, 0, 8) }, 0, 0);

            var sdActions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
            sdActions.Controls.Add(new Label { Text = "SD card:", AutoSize = true, Padding = new Padding(0, 7, 0, 0) });
            txtSdCardPath = new TextBox { Width = 250, ReadOnly = true };
            sdActions.Controls.Add(txtSdCardPath);
            AddButton(sdActions, "Select SD Card", 110, delegate { SelectSdCard(); }, "Select the root of the SD card, such as E:\\.");
            sdActions.Controls.Add(new Label { Text = "Title ID:", AutoSize = true, Padding = new Padding(12, 7, 0, 0) });
            txtSdTitleId = new TextBox { Width = 155, CharacterCasing = CharacterCasing.Upper, MaxLength = 16 };
            sdActions.Controls.Add(txtSdTitleId);
            AddButton(sdActions, "Save", 65, delegate { SaveSdSettings(); }, "Saves the SD card path and 16-digit Wii U Title ID.");
            panel.Controls.Add(sdActions, 0, 1);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
            txtModName = new TextBox { Width = 190, Text = "New Mod" };
            actions.Controls.Add(new Label { Text = "Mod name:", AutoSize = true, Padding = new Padding(0, 7, 0, 0) });
            actions.Controls.Add(txtModName);
            AddButton(actions, "Create Mod", 95, delegate { CreateMod(); }, "Creates a content folder for a new mod.");
            AddButton(actions, "Add Edited File", 115, delegate { AddEditedFileToSelectedMod(); }, "Copies an edited file into the selected mod while preserving its game content path.");
            AddButton(actions, "Deploy to SD", 100, delegate { DeploySelectedModToSd(); }, "Copies the selected mod to SD:/sdcafiine/<TitleID>/<ModName>/content.");
            AddButton(actions, "Enable / Disable", 120, delegate { ToggleSelectedMod(); }, "Toggles a .disabled suffix on the selected local mod folder.");
            AddButton(actions, "Open Folder", 95, delegate { OpenSelectedMod(); }, "Opens the selected mod folder.");
            AddButton(actions, "Delete", 70, delegate { DeleteSelectedMod(); }, "Deletes the selected local mod folder after confirmation.");
            AddButton(actions, "Refresh", 75, delegate { RefreshMods(); }, "Refreshes the mod list.");
            panel.Controls.Add(actions, 0, 2);

            lstMods = new ListBox { Dock = DockStyle.Fill };
            panel.Controls.Add(lstMods, 0, 3);
            lblSdStatus = new Label { AutoSize = true, Text = "Select the SD card root and enter the game's 16-digit Title ID before deployment.", Padding = new Padding(0, 7, 0, 0) };
            panel.Controls.Add(lblSdStatus, 0, 4);
            page.Enter += delegate { LoadSdSettings(); RefreshMods(); };
            return page;
        }

        private static string SanitizeFolderName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Current Title";
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name.Trim();
        }

        private string EnsureCurrentProject()
        {
            string path = CurrentProjectPath;
            Directory.CreateDirectory(Path.Combine(path, "Extracted Files"));
            Directory.CreateDirectory(Path.Combine(path, "Mods"));
            Directory.CreateDirectory(Path.Combine(path, "Backups"));
            return path;
        }

        private void CreateProject()
        {
            string name = SanitizeFolderName(txtProjectName == null ? CurrentProjectName : txtProjectName.Text);
            string path = Path.Combine(WorkspaceRoot, name);
            Directory.CreateDirectory(Path.Combine(path, "Extracted Files"));
            Directory.CreateDirectory(Path.Combine(path, "Mods"));
            Directory.CreateDirectory(Path.Combine(path, "Backups"));
            Log("Project ready: " + path);
            RefreshProjects();
        }

        private void RefreshProjects()
        {
            if (lstProjects == null) return;
            Directory.CreateDirectory(WorkspaceRoot);
            lstProjects.Items.Clear();
            foreach (string dir in Directory.GetDirectories(WorkspaceRoot)) lstProjects.Items.Add(Path.GetFileName(dir));
            if (lblWorkspacePath != null) lblWorkspacePath.Text = "Workspace: " + WorkspaceRoot;
        }

        private void OpenSelectedProject()
        {
            string name = lstProjects != null && lstProjects.SelectedItem != null ? lstProjects.SelectedItem.ToString() : CurrentProjectName;
            string path = Path.Combine(WorkspaceRoot, name);
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }

        private string ModsPath { get { return Path.Combine(EnsureCurrentProject(), "Mods"); } }

        private void RefreshMods()
        {
            if (lstMods == null) return;
            Directory.CreateDirectory(ModsPath);
            lstMods.Items.Clear();
            foreach (string dir in Directory.GetDirectories(ModsPath))
            {
                string name = Path.GetFileName(dir);
                lstMods.Items.Add(name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? "[OFF] " + name.Substring(0, name.Length - 9) : "[ON]  " + name);
            }
        }

        private string GetSelectedModPath()
        {
            if (lstMods == null || lstMods.SelectedItem == null) return string.Empty;
            string item = lstMods.SelectedItem.ToString();
            string name = item.Length > 6 ? item.Substring(6) : item;
            string enabled = Path.Combine(ModsPath, name);
            string disabled = enabled + ".disabled";
            return Directory.Exists(enabled) ? enabled : disabled;
        }

        private void CreateMod()
        {
            string name = SanitizeFolderName(txtModName == null ? "New Mod" : txtModName.Text);
            string path = Path.Combine(ModsPath, name, "content");
            Directory.CreateDirectory(path);
            Log("Mod created: " + path);
            RefreshMods();
        }

        private void ToggleSelectedMod()
        {
            string path = GetSelectedModPath();
            if (string.IsNullOrEmpty(path)) { Log("Mods: select a mod first."); return; }
            bool disabled = path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
            string target = disabled ? path.Substring(0, path.Length - 9) : path + ".disabled";
            Directory.Move(path, target);
            RefreshMods();
        }

        private void OpenSelectedMod()
        {
            string path = GetSelectedModPath();
            if (string.IsNullOrEmpty(path)) { Log("Mods: select a mod first."); return; }
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }

        private void DeleteSelectedMod()
        {
            string path = GetSelectedModPath();
            if (string.IsNullOrEmpty(path)) { Log("Mods: select a mod first."); return; }
            if (MessageBox.Show(this, "Delete this local mod folder?\n" + path, "Delete Mod", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            Directory.Delete(path, true);
            RefreshMods();
        }

        private string SdSettingsPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mambo", "sdcard.json"); }
        }

        private sealed class SdCardSettings
        {
            public string SdCardPath { get; set; }
            public string TitleId { get; set; }
        }

        private void LoadSdSettings()
        {
            try
            {
                if (!File.Exists(SdSettingsPath)) return;
                SdCardSettings settings = JsonSerializer.Deserialize<SdCardSettings>(File.ReadAllText(SdSettingsPath));
                if (settings == null) return;
                if (txtSdCardPath != null) txtSdCardPath.Text = settings.SdCardPath ?? string.Empty;
                if (txtSdTitleId != null) txtSdTitleId.Text = settings.TitleId ?? string.Empty;
                UpdateSdStatus();
            }
            catch (Exception ex)
            {
                Log("Could not load SD card settings: " + ex.Message);
            }
        }

        private void SaveSdSettings()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SdSettingsPath));
                var settings = new SdCardSettings
                {
                    SdCardPath = txtSdCardPath == null ? string.Empty : txtSdCardPath.Text.Trim(),
                    TitleId = txtSdTitleId == null ? string.Empty : txtSdTitleId.Text.Trim().ToUpperInvariant()
                };
                File.WriteAllText(SdSettingsPath, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
                Log("SD card settings saved.");
                UpdateSdStatus();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not save SD card settings.\n" + ex.Message, "MIYABI", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void SelectSdCard()
        {
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "Select the root of your Wii U SD card";
                dialog.ShowNewFolderButton = false;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (txtSdCardPath != null) txtSdCardPath.Text = Path.GetFullPath(dialog.SelectedPath);
                SaveSdSettings();
            }
        }

        private void UpdateSdStatus()
        {
            if (lblSdStatus == null) return;
            string root = txtSdCardPath == null ? string.Empty : txtSdCardPath.Text.Trim();
            string titleId = txtSdTitleId == null ? string.Empty : txtSdTitleId.Text.Trim();
            lblSdStatus.Text = Directory.Exists(root) && IsValidTitleId(titleId)
                ? "Ready to deploy to: " + Path.Combine(root, "sdcafiine", titleId)
                : "Select the SD card root and enter the game's 16-digit Title ID before deployment.";
        }

        private static bool IsValidTitleId(string titleId)
        {
            if (string.IsNullOrWhiteSpace(titleId) || titleId.Length != 16) return false;
            foreach (char c in titleId)
                if (!Uri.IsHexDigit(c)) return false;
            return true;
        }

        private void AddEditedFileToSelectedMod()
        {
            string modPath = GetSelectedModPath();
            if (string.IsNullOrEmpty(modPath))
            {
                MessageBox.Show(this, "Select or create a mod first.", "MIYABI", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string extractedRoot = Path.Combine(EnsureCurrentProject(), "Extracted Files");
            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = "Select an edited game file";
                dialog.InitialDirectory = Directory.Exists(extractedRoot) ? extractedRoot : EnsureCurrentProject();
                dialog.Filter = "All files (*.*)|*.*";
                if (dialog.ShowDialog(this) != DialogResult.OK) return;

                string relative = TryGetContentRelativePath(dialog.FileName, extractedRoot);
                if (string.IsNullOrEmpty(relative))
                {
                    relative = PromptForText("Original game path", "Enter the path below /vol/content for this file:", Path.GetFileName(dialog.FileName));
                    if (string.IsNullOrWhiteSpace(relative)) return;
                    relative = NormalizeLocalRelativePath(relative);
                }

                string contentRoot = Path.Combine(modPath, "content");
                string destination = Path.Combine(contentRoot, relative);
                string destinationDirectory = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(destinationDirectory)) Directory.CreateDirectory(destinationDirectory);
                File.Copy(dialog.FileName, destination, true);
                Log("Added to mod: content/" + relative.Replace('\\', '/'));
                MessageBox.Show(this, "File added to the selected mod:\ncontent/" + relative.Replace('\\', '/'), "MIYABI", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private static string TryGetContentRelativePath(string filePath, string extractedRoot)
        {
            string fullFile = Path.GetFullPath(filePath);
            string fullRoot = Path.GetFullPath(extractedRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!fullFile.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)) return string.Empty;
            string relative = fullFile.Substring(fullRoot.Length).Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            string volContent = "vol" + Path.DirectorySeparatorChar + "content" + Path.DirectorySeparatorChar;
            string content = "content" + Path.DirectorySeparatorChar;
            if (relative.StartsWith(volContent, StringComparison.OrdinalIgnoreCase)) relative = relative.Substring(volContent.Length);
            else if (relative.StartsWith(content, StringComparison.OrdinalIgnoreCase)) relative = relative.Substring(content.Length);
            return NormalizeLocalRelativePath(relative);
        }

        private static string NormalizeLocalRelativePath(string path)
        {
            path = (path ?? string.Empty).Trim().Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            while (path.StartsWith(Path.DirectorySeparatorChar.ToString())) path = path.Substring(1);
            string prefix = "vol" + Path.DirectorySeparatorChar + "content" + Path.DirectorySeparatorChar;
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) path = path.Substring(prefix.Length);
            if (path.StartsWith("content" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) path = path.Substring(8);
            if (path.Contains(".." + Path.DirectorySeparatorChar) || path == "..") throw new IOException("The relative path cannot contain '..'.");
            return path;
        }

        private void DeploySelectedModToSd()
        {
            string modPath = GetSelectedModPath();
            if (string.IsNullOrEmpty(modPath))
            {
                MessageBox.Show(this, "Select a mod first.", "MIYABI", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string sdRoot = txtSdCardPath == null ? string.Empty : txtSdCardPath.Text.Trim();
            string titleId = txtSdTitleId == null ? string.Empty : txtSdTitleId.Text.Trim().ToUpperInvariant();
            if (!Directory.Exists(sdRoot))
            {
                MessageBox.Show(this, "Select a valid SD card root first.", "MIYABI", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!IsValidTitleId(titleId))
            {
                MessageBox.Show(this, "Enter the game's 16-digit hexadecimal Title ID.", "MIYABI", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string sourceContent = Path.Combine(modPath, "content");
            if (!Directory.Exists(sourceContent) || Directory.GetFiles(sourceContent, "*", SearchOption.AllDirectories).Length == 0)
            {
                MessageBox.Show(this, "The selected mod does not contain any files yet.", "MIYABI", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string modName = Path.GetFileName(modPath);
            if (modName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)) modName = modName.Substring(0, modName.Length - 9);
            string destination = Path.Combine(sdRoot, "sdcafiine", titleId, modName, "content");
            try
            {
                CopyDirectory(sourceContent, destination);
                SaveSdSettings();
                Log("Mod deployed to SD: " + destination);
                MessageBox.Show(this, "Mod deployed successfully:\n" + destination, "MIYABI", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Deployment failed.\n" + ex.Message, "MIYABI", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static void CopyDirectory(string source, string destination)
        {
            Directory.CreateDirectory(destination);
            foreach (string directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(source, directory);
                Directory.CreateDirectory(Path.Combine(destination, relative));
            }
            foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(source, file);
                string target = Path.Combine(destination, relative);
                string targetDirectory = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(targetDirectory)) Directory.CreateDirectory(targetDirectory);
                File.Copy(file, target, true);
            }
        }

        private string PromptForText(string title, string message, string defaultValue)
        {
            using (var form = new Form())
            using (var input = new TextBox())
            using (var ok = new Button())
            using (var cancel = new Button())
            {
                form.Text = title;
                form.StartPosition = FormStartPosition.CenterParent;
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.MinimizeBox = false;
                form.MaximizeBox = false;
                form.ClientSize = new Size(520, 135);
                var label = new Label { Left = 12, Top = 12, Width = 495, Text = message };
                input.Left = 12; input.Top = 40; input.Width = 495; input.Text = defaultValue ?? string.Empty;
                ok.Text = "OK"; ok.Left = 350; ok.Top = 82; ok.Width = 75; ok.DialogResult = DialogResult.OK;
                cancel.Text = "Cancel"; cancel.Left = 432; cancel.Top = 82; cancel.Width = 75; cancel.DialogResult = DialogResult.Cancel;
                form.Controls.AddRange(new Control[] { label, input, ok, cancel });
                form.AcceptButton = ok;
                form.CancelButton = cancel;
                return form.ShowDialog(this) == DialogResult.OK ? input.Text.Trim() : string.Empty;
            }
        }

        private TabPage BuildDumpTab()
        {
            var page = new TabPage("Dump");
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 3, Padding = new Padding(10) };
            for (int i = 0; i < 6; i++) panel.ColumnStyles.Add(new ColumnStyle(i % 2 == 0 ? SizeType.AutoSize : SizeType.Absolute, i % 2 == 0 ? 0 : 170));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.Controls.Add(panel);

            panel.Controls.Add(new Label { Text = "Start address:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            txtDumpStart = new TextBox { Text = "10500000", Width = 150 };
            Tip(txtDumpStart, "First address to dump.");
            panel.Controls.Add(txtDumpStart, 1, 0);
            panel.Controls.Add(new Label { Text = "End address:", AutoSize = true, Anchor = AnchorStyles.Left }, 2, 0);
            txtDumpEnd = new TextBox { Text = "10600000", Width = 150 };
            Tip(txtDumpEnd, "End address. MIYABI converts this into DUMP start + length for the plugin.");
            panel.Controls.Add(txtDumpEnd, 3, 0);
            panel.Controls.Add(new Label { Text = "Format:", AutoSize = true, Anchor = AnchorStyles.Left }, 4, 0);
            cmbDumpFormat = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
            cmbDumpFormat.Items.AddRange(new object[] { "TXT", "BIN" });
            cmbDumpFormat.SelectedIndex = 0;
            Tip(cmbDumpFormat, "TXT saves readable address/hex/ASCII. BIN saves raw bytes.");
            panel.Controls.Add(cmbDumpFormat, 5, 0);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            AddButton(buttons, "Dump", 120, async delegate { await RunSafeAsync(DumpAsync); }, "Dumps the selected range as TXT or BIN.");
            panel.Controls.Add(buttons, 0, 1);
            panel.SetColumnSpan(buttons, 6);

            var progressPanel = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            progressPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            progressPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            progressDump = new ProgressBar { Dock = DockStyle.Fill, Height = 24, Minimum = 0, Maximum = 100 };
            lblDumpProgress = new Label { Text = "Ready", AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(8, 4, 0, 0) };
            progressPanel.Controls.Add(progressDump, 0, 0);
            progressPanel.Controls.Add(lblDumpProgress, 1, 0);
            panel.Controls.Add(progressPanel, 0, 2);
            panel.SetColumnSpan(progressPanel, 6);

            return page;
        }

        private TabPage BuildMultiWriteTab()
        {
            var page = new TabPage("Multi-write");
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(10) };
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 62));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 38));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.Controls.Add(panel);

            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            AddButton(top, "Add Row", 90, AddMultiWriteRow, "Adds one editable address/value row.");
            AddButton(top, "Remove Selected", 130, RemoveSelectedMultiWriteRows, "Removes selected rows from the table.");
            AddButton(top, "Paste Into Table", 130, PasteMultiWritesIntoTable, "Parses address/value lines from the paste box into the table.");
            AddButton(top, "Enable / Disable All", 150, ToggleAllMultiWriteRows, "One click enables all rows; the next click disables all rows.");
            AddButton(top, "Write Enabled", 120, async delegate { await RunSafeAsync(MultiWriteEnabledAsync); }, "Writes all checked rows with retries and pacing.");
            AddButton(top, "Restore Enabled", 125, async delegate { await RunSafeAsync(MultiRestoreEnabledAsync); }, "Writes each checked row's captured Original value back.");
            AddButton(top, "Load", 85, LoadWritesFile, "Loads address/value lines into the paste box.");
            AddButton(top, "Save", 85, SaveWritesFile, "Saves current table as address/value lines.");
            top.Controls.Add(new Label { Text = "Batch:", AutoSize = true, Padding = new Padding(10, 7, 0, 0) });
            numMultiBatchSize = new NumericUpDown { Minimum = 1, Maximum = 1000, Value = 25, Width = 70 };
            Tip(numMultiBatchSize, "Number of writes before MIYABI pauses briefly.");
            top.Controls.Add(numMultiBatchSize);
            top.Controls.Add(new Label { Text = "Delay ms:", AutoSize = true, Padding = new Padding(10, 7, 0, 0) });
            numMultiDelay = new NumericUpDown { Minimum = 0, Maximum = 5000, Value = 10, Width = 80 };
            Tip(numMultiDelay, "Delay after each row. Increase this if the connection times out on huge writes.");
            top.Controls.Add(numMultiDelay);
            panel.Controls.Add(top, 0, 0);

            gridMultiWrite = new DataGridView { Dock = DockStyle.Fill, AllowUserToAddRows = true, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = true, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
            Tip(gridMultiWrite, "Cheat Engine-style table. Type addresses and values directly, then check Enabled and write.");
            var enabled = new DataGridViewCheckBoxColumn { Name = "Enabled", HeaderText = "Enabled", Width = 70, FillWeight = 35 };
            gridMultiWrite.Columns.Add(enabled);
            AddGridColumn(gridMultiWrite, "Address", "Address");
            AddGridColumn(gridMultiWrite, "Value", "Value");
            AddGridColumn(gridMultiWrite, "Original", "Original");
            AddGridColumn(gridMultiWrite, "Status", "Status");
            gridMultiWrite.Columns["Original"].ReadOnly = true;
            gridMultiWrite.Columns["Status"].ReadOnly = true;
            panel.Controls.Add(gridMultiWrite, 0, 1);

            txtMultiPaste = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Both, Font = new Font("Consolas", 10f), WordWrap = false };
            Tip(txtMultiPaste, "Paste many address/value lines here, then click Paste Into Table. v18.5: the address can also be a pointer, e.g. [[10C6C320]+0]+20 00000000 (no spaces inside the pointer).");
            txtMultiPaste.Text = "Paste address/value lines here, then click Paste Into Table.";
            panel.Controls.Add(txtMultiPaste, 0, 2);

            var note = new Label { Text = "Format: ADDRESS VALUE   Example: 10502E54 40000000", Dock = DockStyle.Top, AutoSize = true };
            panel.Controls.Add(note, 0, 3);

            return page;
        }

        private TabPage BuildWriteLogTab()
        {
            var page = new TabPage("Write Log");
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(10) };
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.Controls.Add(panel);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
            AddButton(actions, "Copy Written Values", 150, CopyWrittenValuesLog, "Copies only ADDRESS VALUE lines for values MIYABI wrote.");
            AddButton(actions, "Copy Restore Values", 150, CopyRestoreValuesLog, "Copies only ADDRESS VALUE lines for captured originals.");
            AddButton(actions, "Save Written Values", 150, SaveWrittenValuesLog, "Saves the written-value log as a text file.");
            AddButton(actions, "Save Restore Values", 150, SaveRestoreValuesLog, "Saves the restore-value log as a text file.");
            AddButton(actions, "Clear Write Log", 130, ClearWriteLog, "Clears only the write log and restore log boxes.");
            panel.Controls.Add(actions, 0, 0);

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, SplitterDistance = 575 };
            panel.Controls.Add(split, 0, 1);

            var writtenBox = new GroupBox { Text = "Written Values", Dock = DockStyle.Fill, Padding = new Padding(8) };
            txtWriteLogWritten = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Both, Font = new Font("Consolas", 10f), WordWrap = false, ReadOnly = true };
            Tip(txtWriteLogWritten, "Clean write history: ADDRESS VALUE only.");
            writtenBox.Controls.Add(txtWriteLogWritten);
            split.Panel1.Controls.Add(writtenBox);

            var restoreBox = new GroupBox { Text = "Restore Values", Dock = DockStyle.Fill, Padding = new Padding(8) };
            txtWriteLogRestore = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Both, Font = new Font("Consolas", 10f), WordWrap = false, ReadOnly = true };
            Tip(txtWriteLogRestore, "Clean restore block using captured original values: ADDRESS VALUE only.");
            restoreBox.Controls.Add(txtWriteLogRestore);
            split.Panel2.Controls.Add(restoreBox);

            return page;
        }

        private TabPage BuildDebugTab()
        {
            var page = new TabPage("Debug");
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(8) };
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
            AddButton(actions, "Copy Debug Log", 125, CopyDebugLog, "Copies the complete debug log.");
            AddButton(actions, "Save Debug Log As...", 145, SaveDebugLogAs, "Saves the complete debug log to a chosen file.");
            AddButton(actions, "Open Log Folder", 125, OpenDebugLogFolder, "Opens the folder containing the persistent debug log.");
            AddButton(actions, "Clear Debug Log", 125, ClearDebugLog, "Clears the on-screen and persistent debug log.");
            panel.Controls.Add(actions, 0, 0);

            txtDebug = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Font = new Font("Consolas", 9.5f)
            };
            try
            {
                if (File.Exists(GetDebugLogPath()))
                    txtDebug.Text = File.ReadAllText(GetDebugLogPath());
            }
            catch
            {
                // Loading an old debug log is optional.
            }

            panel.Controls.Add(txtDebug, 0, 1);
            page.Controls.Add(panel);
            return page;
        }

        private TabPage BuildCollectionTab()
        {
            var page = new TabPage("Code Collection");
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(10) };
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.Controls.Add(panel);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            AddButton(buttons, "Add Folder", 110, AddCollectionFolder, "Creates a folder for grouping codes.");
            AddButton(buttons, "Add Code", 100, delegate { OpenCodeEditor(null); }, "Opens a new code editor tab.");
            AddButton(buttons, "Edit Selected", 115, EditSelectedCode, "Opens the selected code in an editor tab.");
            AddButton(buttons, "Delete Selected", 125, DeleteSelectedCollectionItem, "Deletes the selected code or folder.");
            AddButton(buttons, "Load", 85, LoadCollectionJson, "Loads a MIYABI code collection JSON file.");
            AddButton(buttons, "Save", 85, SaveCollectionJson, "Saves folders and codes to a MIYABI code collection JSON file.");
            panel.Controls.Add(buttons, 0, 0);

            treeCollection = new TreeView { Dock = DockStyle.Fill, HideSelection = false, AllowDrop = true };
            Tip(treeCollection, "Folders contain your saved code entries. Drag folders into other folders to make subfolders. Drag codes into folders to move them.");
            treeCollection.NodeMouseDoubleClick += delegate { EditSelectedCode(); };
            treeCollection.ItemDrag += CollectionTree_ItemDrag;
            treeCollection.DragEnter += CollectionTree_DragEnter;
            treeCollection.DragOver += CollectionTree_DragOver;
            treeCollection.DragDrop += CollectionTree_DragDrop;
            panel.Controls.Add(treeCollection, 0, 1);
            RefreshCollectionTree();

            return page;
        }

        private void AddButton(FlowLayoutPanel panel, string text, int width, Action action, string tip)
        {
            var button = new Button { Text = text, Width = width };
            button.Click += delegate
            {
                try { action(); }
                catch (Exception ex) { HandleException("Button: " + text, ex); }
            };
            Tip(button, tip);
            panel.Controls.Add(button);
        }

        private void AddButton(FlowLayoutPanel panel, string text, int width, Func<Task> action, string tip)
        {
            var button = new Button { Text = text, Width = width };
            button.Click += async delegate { await action(); };
            Tip(button, tip);
            panel.Controls.Add(button);
        }

        private void Tip(Control control, string text)
        {
            if (toolTips != null && control != null && !string.IsNullOrEmpty(text))
                toolTips.SetToolTip(control, text);
        }

        private void ToggleTheme()
        {
            darkMode = !darkMode;
            ApplyThemeToControlTree(this);
            UpdateThemeToggleButton();
            Log(darkMode ? "Dark mode enabled." : "Light mode enabled.");
        }

        private void UpdateThemeToggleButton()
        {
            if (btnThemeToggle == null) return;
            btnThemeToggle.Text = darkMode ? "☀" : "🌙";
        }

        private void ApplyThemeToControlTree(Control root)
        {
            if (root == null) return;

            Color formBack = darkMode ? Color.FromArgb(32, 32, 36) : SystemColors.Control;
            Color panelBack = darkMode ? Color.FromArgb(37, 37, 40) : SystemColors.Control;
            Color inputBack = darkMode ? Color.FromArgb(45, 45, 48) : SystemColors.Window;
            Color buttonBack = darkMode ? Color.FromArgb(63, 63, 70) : SystemColors.Control;
            Color fore = darkMode ? Color.Gainsboro : SystemColors.ControlText;

            SuspendLayout();
            try
            {
                ApplyThemeRecursive(root, formBack, panelBack, inputBack, buttonBack, fore);
            }
            finally
            {
                ResumeLayout(true);
            }
        }

        private void ApplyThemeRecursive(Control control, Color formBack, Color panelBack, Color inputBack, Color buttonBack, Color fore)
        {
            if (control == null) return;

            control.ForeColor = fore;

            if (control is Form)
            {
                control.BackColor = formBack;
            }
            else if (control is TabPage || control is TableLayoutPanel || control is FlowLayoutPanel || control is Panel || control is GroupBox)
            {
                control.BackColor = panelBack;
            }
            else if (control is TextBox || control is ComboBox || control is NumericUpDown || control is ListBox || control is TreeView)
            {
                control.BackColor = inputBack;
            }
            else if (control is Button)
            {
                control.BackColor = buttonBack;
            }
            else if (control is DataGridView grid)
            {
                control.BackColor = panelBack;
                grid.BackgroundColor = panelBack;
                grid.GridColor = darkMode ? Color.DimGray : SystemColors.ControlDark;
                grid.EnableHeadersVisualStyles = false;
                grid.ColumnHeadersDefaultCellStyle.BackColor = buttonBack;
                grid.ColumnHeadersDefaultCellStyle.ForeColor = fore;
                grid.RowHeadersDefaultCellStyle.BackColor = buttonBack;
                grid.RowHeadersDefaultCellStyle.ForeColor = fore;
                grid.DefaultCellStyle.BackColor = inputBack;
                grid.DefaultCellStyle.ForeColor = fore;
                grid.DefaultCellStyle.SelectionBackColor = darkMode ? Color.FromArgb(70, 70, 78) : SystemColors.Highlight;
                grid.DefaultCellStyle.SelectionForeColor = darkMode ? Color.WhiteSmoke : SystemColors.HighlightText;
            }
            else if (control is Label)
            {
                control.BackColor = panelBack;
            }
            else if (control is TabControl)
            {
                control.BackColor = panelBack;
            }

            foreach (Control child in control.Controls)
                ApplyThemeRecursive(child, formBack, panelBack, inputBack, buttonBack, fore);
        }

        private async Task RunSafeAsync(Func<Task> action)
        {
            SetButtons(false);
            try { await action(); }
            catch (Exception ex) { HandleException(action.Method.Name, ex); }
            finally { SetButtons(true); }
        }

        private void SetButtons(bool enabled)
        {
            foreach (Control control in ControlsRecursive(this))
            {
                Button button = control as Button;
                if (button == null) continue;

                bool isStopButton = button.Text.StartsWith("Stop", StringComparison.OrdinalIgnoreCase);
                button.Enabled = enabled || isStopButton;
            }
        }

        private static IEnumerable<Control> ControlsRecursive(Control root)
        {
            foreach (Control child in root.Controls)
            {
                yield return child;
                foreach (Control grandChild in ControlsRecursive(child)) yield return grandChild;
            }
        }

        private async Task ToggleMemoryConnectionAsync()
        {
            if (memoryConnected)
            {
                memoryConnected = false;
                btnConnect.Text = "Connect";
                Log("Disconnected from the Mambo plugin.");
                return;
            }

            string reply = await SendCommandAsync("PING", 3000, null);
            if (reply.StartsWith("OK ", StringComparison.OrdinalIgnoreCase))
            {
                memoryConnected = true;
                btnConnect.Text = "Disconnect";
                Log("Successfully connected (" + reply.Trim() + ")." + (reply.IndexOf("MINIGECKOU 7", StringComparison.OrdinalIgnoreCase) >= 0 ? " Plugin v7: Live Tools with WORKING breakpoints available."
                    : reply.IndexOf("MINIGECKOU 6", StringComparison.OrdinalIgnoreCase) >= 0 ? " Plugin v6: Live Tools available (breakpoints need plugin v0.7.0 - update the plugin)."
                    : reply.IndexOf("MINIGECKOU 5", StringComparison.OrdinalIgnoreCase) >= 0 ? " Plugin v5: code patches, fast dumps and quick searches work. Live Tools needs v6." : ""));
                pluginHasDumpBin = null;
                pluginHasSearchRange = null;
                await GiDetectAsync();
            }
            else
            {
                memoryConnected = false;
                btnConnect.Text = "Connect";
                Log("Connect failed: " + reply);
            }
        }

        private async Task ReadAsync()
        {
            string address = CleanHex(txtAddress.Text);
            string reply = await SendCommandAsync("READ32 " + address, 5000, null);
            Log("Read " + address + " -> " + reply);

            string hex = ExtractOkHex(reply);
            if (hex.Length == 8)
            {
                txtValue.Text = hex;

                if (!originalValuesByAddress.ContainsKey(address))
                {
                    originalValuesByAddress[address] = hex;
                    Log("Captured original " + address + " " + hex);
                }

                txtOriginal.Text = originalValuesByAddress[address];

                SetConverterFromHex(hex);
                LogDecoded(hex);
            }
        }

        private async Task WriteAsync()
        {
            string address = CleanHex(txtAddress.Text);
            string value = CleanHex(txtValue.Text);

            if (!IsEightHex(address) || !IsEightHex(value))
            {
                Log("Write failed: address and value must be 8 hex digits.");
                return;
            }

            bool captured = await EnsureOriginalCapturedAsync(address, null);
            if (!captured)
            {
                Log("Could not capture original value before write. Write cancelled.");
                return;
            }

            txtOriginal.Text = originalValuesByAddress[address];

            string write = await SendCommandAsync("WRITE32 " + address + " " + value, 5000, null);
            Log("Write " + address + " " + value + " -> " + write);
            if (write.StartsWith("OK", StringComparison.OrdinalIgnoreCase)) RegisterWriteLog(address, value);

            string after = await SendCommandAsync("READ32 " + address, 5000, null);
            string afterHex = ExtractOkHex(after);
            if (afterHex.Length == 8)
            {
                txtValue.Text = afterHex;
                SetConverterFromHex(afterHex);
                LogDecoded(afterHex);
            }
        }

        private async Task RestoreOriginalAsync()
        {
            string address = CleanHex(txtAddress.Text);

            if (!IsEightHex(address))
            {
                Log("Restore failed: address must be 8 hex digits.");
                return;
            }

            string original;
            if (!originalValuesByAddress.TryGetValue(address, out original) || !IsEightHex(original))
            {
                Log("Restore failed: no real original value captured for " + address + ".");
                Log("Read the address first, or write from this version so MIYABI captures the original before writing.");
                return;
            }

            string reply = await SendCommandAsync("WRITE32 " + address + " " + original, 5000, null);
            Log("Restore original " + address + " " + original + " -> " + reply);
            if (reply.StartsWith("OK", StringComparison.OrdinalIgnoreCase)) RegisterWriteLog(address, original);

            txtValue.Text = original;
            txtOriginal.Text = original;
            SetConverterFromHex(original);
        }

        private void ClearSearchResults()
        {
            searchResults.Clear();
            if (gridSearchResults != null) gridSearchResults.RowCount = 0;
        }

        private void AddSearchResult(uint address, uint value, uint oldValue, bool hasOld)
        {
            searchResults.Add(new SearchResultItem { Address = address, Value = value, OldValue = oldValue, HasOldValue = hasOld });
        }

        private const int SearchGridMaxRows = 200000;

        private void RefreshSearchResultsGridCount()
        {
            if (gridSearchResults == null) return;
            // v19.1: lowering RowCount from hundreds of thousands removes rows one by one and froze MIYABI
            // for minutes. Clearing first is instant. The list also shows at most 200,000 rows.
            int want = Math.Min(searchResults.Count, SearchGridMaxRows);
            if (want < gridSearchResults.RowCount) gridSearchResults.RowCount = 0;
            gridSearchResults.RowCount = want;
            gridSearchResults.Invalidate();
            if (searchResults.Count > SearchGridMaxRows)
                Log("Showing the first " + SearchGridMaxRows.ToString("N0", CultureInfo.InvariantCulture) + " of " + searchResults.Count.ToString("N0", CultureInfo.InvariantCulture) + " results in the list (all of them are still used by Next Scan).");
        }

        private void GridSearchResults_CellValueNeeded(object sender, DataGridViewCellValueEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= searchResults.Count) return;
            SearchResultItem item = searchResults[e.RowIndex];
            if (e.ColumnIndex == 0) e.Value = item.Address.ToString("X8", CultureInfo.InvariantCulture);
            else if (e.ColumnIndex == 1) e.Value = item.Value.ToString("X8", CultureInfo.InvariantCulture);
            else if (e.ColumnIndex == 2) e.Value = item.HasOldValue ? item.OldValue.ToString("X8", CultureInfo.InvariantCulture) : string.Empty;
        }

        private ContextMenuStrip BuildSearchResultsMenu()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("Copy Address", null, delegate { CopySelectedSearchAddresses(); });
            menu.Items.Add("Copy Address + Value", null, delegate { CopySelectedSearchAddressValues(); });
            menu.Items.Add("Open in Read / Write", null, delegate { OpenSelectedSearchResultInWriteTab(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Add Selected to Multi-write", null, delegate { AddSearchResultsToMultiWrite(false); });
            menu.Items.Add("Add All to Multi-write", null, delegate { AddSearchResultsToMultiWrite(true); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Mass Poke Selected", null, async delegate { await RunSafeAsync(delegate { return MassPokeSearchResultsAsync(false); }); });
            menu.Items.Add("Mass Poke All", null, async delegate { await RunSafeAsync(delegate { return MassPokeSearchResultsAsync(true); }); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Dump All Results", null, delegate { DumpSearchResults(); });
            QmAddSearchExtras(menu);
            return menu;
        }

        private void GridSearchResults_CellDoubleClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0) return;
            OpenSearchResultInWriteTab(e.RowIndex);
        }

        private void GridSearchResults_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.C)
            {
                CopySelectedSearchAddressValues();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Delete)
            {
                SearchRemoveSelected();
                e.Handled = true;
            }
        }

        private void OpenSelectedSearchResultInWriteTab()
        {
            int rowIndex = GetBestSelectedSearchRowIndex();
            if (rowIndex < 0) { Log("No search result selected."); return; }
            OpenSearchResultInWriteTab(rowIndex);
        }

        private void OpenSearchResultInWriteTab(int rowIndex)
        {
            if (rowIndex < 0 || rowIndex >= searchResults.Count) return;
            SearchResultItem item = searchResults[rowIndex];
            string address = item.Address.ToString("X8", CultureInfo.InvariantCulture);
            string value = item.Value.ToString("X8", CultureInfo.InvariantCulture);

            txtAddress.Text = address;
            txtValue.Text = value;
            txtOriginal.Text = GetKnownOriginal(address);
            SetConverterFromHex(value);
            SelectTabByText("Read / Write");
            Log("Opened search result in Read / Write: " + address + " " + value);
        }

        private int GetBestSelectedSearchRowIndex()
        {
            if (gridSearchResults == null) return -1;
            if (gridSearchResults.CurrentCell != null && gridSearchResults.CurrentCell.RowIndex >= 0) return gridSearchResults.CurrentCell.RowIndex;
            if (gridSearchResults.SelectedRows.Count > 0) return gridSearchResults.SelectedRows[0].Index;
            return -1;
        }

        private List<SearchResultItem> GetSearchResultItems(bool all)
        {
            var items = new List<SearchResultItem>();
            if (all)
            {
                items.AddRange(searchResults);
                return items;
            }

            var indexes = new List<int>();
            if (gridSearchResults != null)
            {
                foreach (DataGridViewRow row in gridSearchResults.SelectedRows)
                {
                    if (row.Index >= 0 && row.Index < searchResults.Count && !indexes.Contains(row.Index)) indexes.Add(row.Index);
                }

                if (indexes.Count == 0 && gridSearchResults.CurrentCell != null)
                {
                    int index = gridSearchResults.CurrentCell.RowIndex;
                    if (index >= 0 && index < searchResults.Count) indexes.Add(index);
                }
            }

            indexes.Sort();
            foreach (int index in indexes) items.Add(searchResults[index]);
            return items;
        }

        private void CopySelectedSearchAddresses()
        {
            var items = GetSearchResultItems(false);
            if (items.Count == 0) { Log("No search result selected."); return; }

            var sb = new StringBuilder();
            foreach (SearchResultItem item in items) sb.AppendLine(item.Address.ToString("X8", CultureInfo.InvariantCulture));
            Clipboard.SetText(sb.ToString().TrimEnd());
            Log("Copied " + items.Count.ToString(CultureInfo.InvariantCulture) + " search result address(es).");
        }

        private void CopyAllSearchAddresses()
        {
            if (searchResults.Count == 0) { Log("No search results to copy."); return; }
            var sb = new StringBuilder();
            foreach (SearchResultItem item in searchResults) sb.AppendLine(item.Address.ToString("X8", CultureInfo.InvariantCulture));
            Clipboard.SetText(sb.ToString());
            Log("Copied all " + searchResults.Count.ToString(CultureInfo.InvariantCulture) + " search addresses.");
        }

        private void CopyAllSearchAddressValues()
        {
            if (searchResults.Count == 0) { Log("No search results to copy."); return; }
            Clipboard.SetText(FormatSearchResultAddressValueLines(new List<SearchResultItem>(searchResults)));
            Log("Copied all " + searchResults.Count.ToString(CultureInfo.InvariantCulture) + " search address/value pairs.");
        }

        private void CopySelectedSearchAddressValues()
        {
            var items = GetSearchResultItems(false);
            if (items.Count == 0) { Log("No search result selected."); return; }

            Clipboard.SetText(FormatSearchResultAddressValueLines(items));
            Log("Copied " + items.Count.ToString(CultureInfo.InvariantCulture) + " search result address/value line(s).");
        }

        private string FormatSearchResultAddressValueLines(List<SearchResultItem> items)
        {
            var sb = new StringBuilder();
            foreach (SearchResultItem item in items)
            {
                sb.Append(item.Address.ToString("X8", CultureInfo.InvariantCulture));
                sb.Append(' ');
                sb.AppendLine(item.Value.ToString("X8", CultureInfo.InvariantCulture));
            }
            return sb.ToString().TrimEnd();
        }

        private byte[] BuildSearchResultsBinary(List<SearchResultItem> items)
        {
            using (var ms = new MemoryStream())
            {
                foreach (SearchResultItem item in items)
                {
                    WriteUInt32BE(ms, item.Address);
                    WriteUInt32BE(ms, item.Value);
                }
                return ms.ToArray();
            }
        }

        private static void WriteUInt32BE(Stream stream, uint value)
        {
            stream.WriteByte((byte)((value >> 24) & 0xFF));
            stream.WriteByte((byte)((value >> 16) & 0xFF));
            stream.WriteByte((byte)((value >> 8) & 0xFF));
            stream.WriteByte((byte)(value & 0xFF));
        }

        private void DumpSearchResults()
        {
            var items = GetSearchResultItems(true);
            if (items.Count == 0) { Log("No search results to dump."); return; }

            using (var dialog = new SaveFileDialog())
            {
                dialog.FileName = "search_results_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".txt";
                dialog.Filter = "Text search results (*.txt)|*.txt|Binary search results (*.bin)|*.bin";
                dialog.FilterIndex = 1;
                dialog.DefaultExt = "txt";
                dialog.AddExtension = true;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;

                if (dialog.FilterIndex == 2 || Path.GetExtension(dialog.FileName).Equals(".bin", StringComparison.OrdinalIgnoreCase))
                {
                    string fileName = Path.ChangeExtension(dialog.FileName, ".bin");
                    File.WriteAllBytes(fileName, BuildSearchResultsBinary(items));
                    Log("Saved BIN search results: " + fileName + " (" + items.Count.ToString(CultureInfo.InvariantCulture) + " address/value pairs)");
                }
                else
                {
                    string fileName = Path.ChangeExtension(dialog.FileName, ".txt");
                    File.WriteAllText(fileName, FormatSearchResultAddressValueLines(items), Encoding.UTF8);
                    Log("Saved TXT search results: " + fileName + " (" + items.Count.ToString(CultureInfo.InvariantCulture) + " address/value lines)");
                }
            }
        }

        private bool TryGetSearchPokeHex(out string hexValue)
        {
            hexValue = string.Empty;
            try
            {
                string raw = txtSearchPokeValue == null ? string.Empty : txtSearchPokeValue.Text;
                if (string.IsNullOrWhiteSpace(raw))
                {
                    Log("Poke/Add value is empty.");
                    return false;
                }

                hexValue = ConvertSearchValueToHex(raw);
                if (!IsEightHex(hexValue))
                {
                    Log("Poke/Add value did not convert to 8 hex digits.");
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                Log("Invalid Poke/Add value: " + ex.Message);
                return false;
            }
        }

        private void AddSearchResultsToMultiWrite(bool all)
        {
            var items = GetSearchResultItems(all);
            if (items.Count == 0) { Log(all ? "No search results to add." : "No selected search results to add."); return; }

            string value;
            if (!TryGetSearchPokeHex(out value)) return;

            foreach (SearchResultItem item in items)
            {
                string address = item.Address.ToString("X8", CultureInfo.InvariantCulture);
                int index = gridMultiWrite.Rows.Add();
                DataGridViewRow row = gridMultiWrite.Rows[index];
                row.Cells["Enabled"].Value = true;
                row.Cells["Address"].Value = address;
                row.Cells["Value"].Value = value;
                row.Cells["Original"].Value = GetKnownOriginal(address);
                row.Cells["Status"].Value = "Ready";
            }

            SelectTabByText("Multi-write");
            Log("Added " + items.Count.ToString(CultureInfo.InvariantCulture) + " search result(s) to Multi-write with value " + value + ".");
        }

        private async Task MassPokeSearchResultsAsync(bool all)
        {
            var items = GetSearchResultItems(all);
            if (items.Count == 0) { Log(all ? "No search results to poke." : "No selected search results to poke."); return; }

            string value;
            if (!TryGetSearchPokeHex(out value)) return;

            int batchSize = numMultiBatchSize == null ? 25 : (int)numMultiBatchSize.Value;
            int delayMs = numMultiDelay == null ? 10 : (int)numMultiDelay.Value;
            int ok = 0, failed = 0, count = 0;

            Log("Mass poke count: " + items.Count.ToString(CultureInfo.InvariantCulture) + " value " + value);

            foreach (SearchResultItem item in items)
            {
                string address = item.Address.ToString("X8", CultureInfo.InvariantCulture);
                bool captured = await EnsureOriginalCapturedAsync(address, null);
                if (!captured)
                {
                    failed++;
                    Log("Mass poke original capture failed: " + address);
                    continue;
                }

                string reply = await SendCommandWithRetryAsync("WRITE32 " + address + " " + value, 8000, null, 2);
                bool success = reply.StartsWith("OK", StringComparison.OrdinalIgnoreCase);
                if (success)
                {
                    ok++;
                    RegisterWriteLog(address, value);
                }
                else
                {
                    failed++;
                    Log("Mass poke failed: " + address + " " + reply);
                }

                count++;
                if (delayMs > 0) await Task.Delay(delayMs);
                if (batchSize > 0 && count % batchSize == 0) await Task.Delay(Math.Max(50, delayMs * 5));
                PumpUi();
            }

            Log("Mass poke done. OK=" + ok.ToString(CultureInfo.InvariantCulture) + " Failed=" + failed.ToString(CultureInfo.InvariantCulture));
        }

        private void SelectTabByText(string text)
        {
            if (mainTabs == null) return;
            foreach (TabPage page in mainTabs.TabPages)
            {
                if (string.Equals(page.Text, text, StringComparison.OrdinalIgnoreCase))
                {
                    mainTabs.SelectedTab = page;
                    return;
                }
            }
        }





        private static bool ShouldPumpUi(int iteration)
        {
            return (iteration & (ScanUiPumpEveryWords - 1)) == 0;
        }

        private void PumpUi()
        {
            Application.DoEvents();
        }

        private static long GetMaxResults(NumericUpDown numeric)
        {
            if (numeric == null) return 0;
            return decimal.ToInt64(numeric.Value);
        }

        private uint GetSearchChunkLength()
        {
            uint mb = numSearchChunkMb == null ? 16u : (uint)numSearchChunkMb.Value;
            uint bytes = mb * 1024u * 1024u;
            if (bytes == 0 || bytes > MaxDumpChunkLength) bytes = MaxDumpChunkLength;
            return bytes;
        }


        private async Task<byte[]> DumpChunkBytesAsync(uint start, uint length, int timeoutMs)
        {
            if (length == 0) return new byte[0];
            if (length > MaxDumpChunkLength) length = MaxDumpChunkLength;

            DumpReply reply = await DumpBytesStreamAsync(start, length, timeoutMs);
            if (reply.Error != null)
            {
                Log(reply.Error);
                return null;
            }

            return reply.Bytes;
        }

        private static uint ReadUInt32BE(byte[] bytes, int offset)
        {
            return ((uint)bytes[offset] << 24) | ((uint)bytes[offset + 1] << 16) | ((uint)bytes[offset + 2] << 8) | bytes[offset + 3];
        }

        private void SetProgress(ProgressBar bar, Label label, int percent, string text)
        {
            if (bar != null)
            {
                if (percent < 0) percent = 0;
                if (percent > 100) percent = 100;
                bar.Value = percent;
            }

            if (label != null) label.Text = text;
        }

        private void UpdateRangeProgress(ProgressBar bar, Label label, uint start, uint end, uint current, string text)
        {
            ulong total = (ulong)(end - start);
            ulong done = current <= start ? 0UL : (ulong)(current - start);
            int percent = total == 0 ? 0 : (int)Math.Min(100UL, done * 100UL / total);
            SetProgress(bar, label, percent, text + " " + percent.ToString(CultureInfo.InvariantCulture) + "%");
        }

        private void UpdateSearchModeUi()
        {
            if (txtSearchValue == null || txtSearchValue2 == null || cmbSearchMode == null) return;

            string mode = Convert.ToString(cmbSearchMode.SelectedItem);
            bool needsValue = mode == "Exact Value" || mode == "Greater Than" || mode == "Less Than" || mode == "Between";
            bool needsValue2 = mode == "Between";

            txtSearchValue.Enabled = needsValue;
            txtSearchValue2.Enabled = needsValue2;
        }

        private async Task TestFtpConnectionAsync()
        {
            SetFsProgress(0, "Connecting to FTPiiU");
            FtpIiuClient client = CreateFtpClient();
            await client.TestConnectionAsync(CancellationToken.None);
            await RecognizeCurrentTitleAsync(client, CancellationToken.None);
            RefreshFsTitleLabels();
            Log("FTPiiU connection successful: " + GetFtpEndpointText() + ".");
            Log("Detected title: " + currentTitleName + " [" + currentTitleId + "]");
            await LoadFsDirectoryAsync("/vol/content");
        }

        private async Task RecognizeCurrentTitleAsync(FtpIiuClient client, CancellationToken cancellationToken)
        {
            currentTitleName = "Unknown Title";
            currentTitleId = "Unknown ID";

            string[] metadataPaths = { "/vol/meta/meta.xml", "/vol/content/meta/meta.xml" };
            Exception lastError = null;
            foreach (string path in metadataPaths)
            {
                try
                {
                    byte[] bytes = await client.DownloadFileBytesAsync(path, cancellationToken);
                    string xml = Encoding.UTF8.GetString(bytes);
                    XDocument document = XDocument.Parse(xml);

                    string titleId = ReadXmlValue(document, "title_id");
                    string name = ReadPreferredTitleName(document);

                    if (!string.IsNullOrWhiteSpace(titleId))
                        currentTitleId = titleId.Trim().ToUpperInvariant();
                    if (!string.IsNullOrWhiteSpace(name))
                        currentTitleName = name.Trim();

                    if (currentTitleId != "Unknown ID" || currentTitleName != "Unknown Title")
                        return;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                }
            }

            Log("Title recognition could not read /vol/meta/meta.xml" + (lastError == null ? "." : ": " + lastError.Message));
        }

        private static string ReadPreferredTitleName(XDocument document)
        {
            string[] preferred = { "longname_en", "shortname_en", "longname_ja", "shortname_ja" };
            foreach (string elementName in preferred)
            {
                string value = ReadXmlValue(document, elementName);
                if (!string.IsNullOrWhiteSpace(value)) return value;
            }

            foreach (XElement element in document.Descendants())
            {
                string local = element.Name.LocalName;
                if ((local.StartsWith("longname_", StringComparison.OrdinalIgnoreCase) || local.StartsWith("shortname_", StringComparison.OrdinalIgnoreCase)) &&
                    !string.IsNullOrWhiteSpace(element.Value))
                    return element.Value;
            }
            return null;
        }

        private static string ReadXmlValue(XDocument document, string localName)
        {
            foreach (XElement element in document.Descendants())
                if (element.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase))
                    return element.Value;
            return null;
        }

        private void RefreshFsTitleLabels()
        {
            if (lblFsTitle != null) lblFsTitle.Text = currentTitleName;
            if (lblFsTitleId != null) lblFsTitleId.Text = currentTitleId;
            if (lblTopTitleInfo != null) lblTopTitleInfo.Text = "Game: " + currentTitleName + " | " + currentTitleId;
            GiRemember(currentTitleId, currentTitleName);
        }

        private async Task LoadFsDirectoryFromTextAsync()
        {
            string requested = txtFsPath == null ? currentFsPath : txtFsPath.Text;
            await LoadFsDirectoryAsync(requested);
        }

        private async Task RefreshCurrentFsDirectoryAsync()
        {
            await LoadFsDirectoryAsync(currentFsPath);
        }

        private async Task NavigateFsUpAsync()
        {
            string path = NormalizeFsPath(currentFsPath);
            if (path.Equals("/vol/content", StringComparison.OrdinalIgnoreCase))
            {
                await LoadFsDirectoryAsync(path);
                return;
            }

            int slash = path.LastIndexOf('/');
            string parent = slash <= "/vol/content".Length ? "/vol/content" : path.Substring(0, slash);
            await LoadFsDirectoryAsync(parent);
        }

        private async Task LoadFsDirectoryAsync(string path)
        {
            path = NormalizeFsPath(path);
            SetFsProgress(0, "Listing " + path);
            List<RemoteFileEntry> entries = await ListRemoteDirectoryAsync(path, CancellationToken.None);

            currentFsPath = path;
            RefreshFsTitleLabels();
            if (txtFsPath != null) txtFsPath.Text = currentFsPath;
            fsEntries.Clear();
            fsEntries.AddRange(entries);
            if (gridFsEntries != null) rowCountSet(gridFsEntries, fsEntries.Count);
            SetFsProgress(100, entries.Count.ToString(CultureInfo.InvariantCulture) + " entries");
            Log("FTPiiU listed " + path + ": " + entries.Count.ToString(CultureInfo.InvariantCulture) + " entries.");
        }

        private static void rowCountSet(DataGridView grid, int count)
        {
            grid.RowCount = count;
            grid.Invalidate();
        }

        private async Task<List<RemoteFileEntry>> ListRemoteDirectoryAsync(string path, CancellationToken cancellationToken)
        {
            path = NormalizeFsPath(path);
            List<FtpIiuClient.FtpDirectoryEntry> ftpEntries = await CreateFtpClient().ListDirectoryAsync(ToFtpIiuPath(path), cancellationToken);
            var entries = new List<RemoteFileEntry>(ftpEntries.Count);
            foreach (FtpIiuClient.FtpDirectoryEntry ftpEntry in ftpEntries)
            {
                if (!IsSafeRemoteEntryName(ftpEntry.Name)) continue;
                entries.Add(new RemoteFileEntry
                {
                    Name = ftpEntry.Name,
                    FullPath = CombineRemotePath(path, ftpEntry.Name),
                    IsDirectory = ftpEntry.IsDirectory,
                    Size = ftpEntry.Size
                });
            }
            return entries;
        }

        private void GridFsEntries_CellValueNeeded(object sender, DataGridViewCellValueEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= fsEntries.Count) return;
            RemoteFileEntry item = fsEntries[e.RowIndex];
            if (e.ColumnIndex == 0) e.Value = item.Name;
            else if (e.ColumnIndex == 1) e.Value = item.IsDirectory ? "Folder" : "File";
            else if (e.ColumnIndex == 2) e.Value = item.IsDirectory ? string.Empty : (item.Size < 0 ? "Unknown" : FormatFileSize(item.Size));
        }

        private async void GridFsEntries_CellDoubleClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= fsEntries.Count) return;
            RemoteFileEntry item = fsEntries[e.RowIndex];
            if (!item.IsDirectory) return;
            await RunSafeAsync(async delegate { await LoadFsDirectoryAsync(item.FullPath); });
        }

        private List<RemoteFileEntry> GetSelectedFsEntries()
        {
            var result = new List<RemoteFileEntry>();
            var used = new HashSet<int>();

            if (gridFsEntries != null)
            {
                foreach (DataGridViewRow row in gridFsEntries.SelectedRows)
                {
                    int index = row.Index;
                    if (index >= 0 && index < fsEntries.Count && used.Add(index)) result.Add(fsEntries[index]);
                }

                if (result.Count == 0 && gridFsEntries.CurrentCell != null)
                {
                    int index = gridFsEntries.CurrentCell.RowIndex;
                    if (index >= 0 && index < fsEntries.Count) result.Add(fsEntries[index]);
                }
            }

            return result;
        }

        private async Task ExtractSelectedFsEntriesAsync()
        {
            List<RemoteFileEntry> selected = GetSelectedFsEntries();
            if (selected.Count == 0)
            {
                Log("Extraction: select at least one file or folder first.");
                return;
            }

            string destination = SelectExtractionDestination();
            if (string.IsNullOrEmpty(destination)) return;

            BeginFsOperation();
            int files = 0;
            try
            {
                foreach (RemoteFileEntry entry in selected)
                {
                    if (fsCancelRequested) break;
                    files += await ExtractRemoteEntryAsync(entry, destination, 0);
                }
            }
            catch (OperationCanceledException) when (fsCancelRequested)
            {
                // The Stop Extraction button requested cancellation.
            }
            FinishExtraction(files);
        }

        private async Task ExtractCurrentFsFolderAsync()
        {
            string destination = SelectExtractionDestination();
            if (string.IsNullOrEmpty(destination)) return;

            BeginFsOperation();
            int files = 0;
            try
            {
                files = await ExtractRemoteDirectoryAsync(NormalizeFsPath(currentFsPath), destination, 0);
            }
            catch (OperationCanceledException) when (fsCancelRequested)
            {
                // The Stop Extraction button requested cancellation.
            }
            FinishExtraction(files);
        }

        private string SelectExtractionDestination()
        {
            string defaultDestination = !string.IsNullOrWhiteSpace(lastExtractionDestination) &&
                                        Directory.Exists(lastExtractionDestination)
                ? lastExtractionDestination
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "Choose the folder that should directly contain the extracted game files and folders.";
                dialog.SelectedPath = defaultDestination;
                dialog.ShowNewFolderButton = true;

                if (dialog.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedPath))
                    return string.Empty;

                lastExtractionDestination = dialog.SelectedPath;
                Log("Extraction destination: " + lastExtractionDestination);
                return lastExtractionDestination;
            }
        }

        private async Task<int> ExtractRemoteEntryAsync(RemoteFileEntry entry, string destinationBase, int depth)
        {
            if (fsCancelRequested) return 0;
            if (entry == null) return 0;
            if (entry.IsDirectory) return await ExtractRemoteDirectoryAsync(entry.FullPath, destinationBase, depth + 1);
            return await ExtractRemoteFileAsync(entry, destinationBase) ? 1 : 0;
        }

        private async Task<int> ExtractRemoteDirectoryAsync(string remotePath, string destinationBase, int depth)
        {
            if (fsCancelRequested) return 0;
            if (depth > 128) throw new IOException("Remote folder nesting exceeds the safe depth limit.");

            remotePath = NormalizeFsPath(remotePath);
            string localDirectory = GetLocalExtractionPath(destinationBase, remotePath);
            Directory.CreateDirectory(localDirectory);
            SetFsProgress(0, "Listing " + remotePath);

            List<RemoteFileEntry> children = await ListRemoteDirectoryAsync(remotePath, GetFsCancellationToken());
            int files = 0;
            foreach (RemoteFileEntry child in children)
            {
                if (fsCancelRequested) break;
                files += await ExtractRemoteEntryAsync(child, destinationBase, depth);
            }

            return files;
        }

        private async Task<bool> ExtractRemoteFileAsync(RemoteFileEntry entry, string destinationBase)
        {
            if (entry == null || entry.IsDirectory || fsCancelRequested) return false;

            string localPath = GetLocalExtractionPath(destinationBase, entry.FullPath);
            string localDirectory = Path.GetDirectoryName(localPath);
            if (!string.IsNullOrEmpty(localDirectory)) Directory.CreateDirectory(localDirectory);

            string partialPath = localPath + ".part";
            if (File.Exists(partialPath)) File.Delete(partialPath);

            try
            {
                CancellationToken cancellationToken = GetFsCancellationToken();
                using (var output = new FileStream(partialPath, FileMode.Create, FileAccess.Write, FileShare.None, 131072, true))
                {
                    var progress = new Progress<long>(delegate(long transferred)
                    {
                        int percent = entry.Size > 0 ? (int)Math.Min(100L, transferred * 100L / entry.Size) : 0;
                        string totalText = entry.Size >= 0 ? " / " + FormatFileSize(entry.Size) : string.Empty;
                        SetFsProgress(percent, entry.Name + "  " + FormatFileSize(transferred) + totalText);
                    });

                    await CreateFtpClient().DownloadFileAsync(
                        ToFtpIiuPath(entry.FullPath),
                        output,
                        entry.Size,
                        progress,
                        cancellationToken);
                }

                if (fsCancelRequested)
                {
                    if (File.Exists(partialPath)) File.Delete(partialPath);
                    return false;
                }

                if (File.Exists(localPath)) File.Delete(localPath);
                File.Move(partialPath, localPath);
                Log("Extracted through FTPiiU: " + entry.FullPath + " -> " + localPath);
                return true;
            }
            catch
            {
                if (File.Exists(partialPath)) File.Delete(partialPath);
                throw;
            }
        }

        private void FinishExtraction(int files)
        {
            if (fsCancelRequested)
            {
                SetFsProgress(progressFs == null ? 0 : progressFs.Value, "Stopped");
                Log("FTP extraction stopped. Completed files: " + files.ToString(CultureInfo.InvariantCulture) + ".");
            }
            else
            {
                SetFsProgress(100, "Done - " + files.ToString(CultureInfo.InvariantCulture) + " files");
                Log("FTP extraction complete. Files extracted: " + files.ToString(CultureInfo.InvariantCulture) + ".");
            }

            if (fsCancellationSource != null)
            {
                fsCancellationSource.Dispose();
                fsCancellationSource = null;
            }
        }

        private void SetFsProgress(int percent, string text)
        {
            SetProgress(progressFs, lblFsProgress, percent, text);
        }

        private void BeginFsOperation()
        {
            if (fsCancellationSource != null) fsCancellationSource.Dispose();
            fsCancellationSource = new CancellationTokenSource();
            fsCancelRequested = false;
        }

        private void CancelFsOperation()
        {
            fsCancelRequested = true;
            if (fsCancellationSource != null) fsCancellationSource.Cancel();
            SetFsProgress(progressFs == null ? 0 : progressFs.Value, "Stopping...");
        }

        private CancellationToken GetFsCancellationToken()
        {
            return fsCancellationSource == null ? CancellationToken.None : fsCancellationSource.Token;
        }

        private FtpIiuClient CreateFtpClient()
        {
            string host = txtIp == null ? string.Empty : txtIp.Text.Trim();
            int ftpPort = numFtpPort == null ? 21 : decimal.ToInt32(numFtpPort.Value);
            return new FtpIiuClient(host, ftpPort, 30000);
        }

        private string GetFtpEndpointText()
        {
            string host = txtIp == null ? "?" : txtIp.Text.Trim();
            int ftpPort = numFtpPort == null ? 21 : decimal.ToInt32(numFtpPort.Value);
            return host + ":" + ftpPort.ToString(CultureInfo.InvariantCulture);
        }

        private static string ToFtpIiuPath(string contentPath)
        {
            return "/fs" + NormalizeFsPath(contentPath);
        }

        private string GetLocalExtractionPath(string destinationBase, string remotePath)
        {
            remotePath = NormalizeFsPath(remotePath);

            // The selected folder is the extraction root. Only the game's own
            // directory structure below /vol/content is recreated locally.
            if (remotePath.Equals("/vol/content", StringComparison.OrdinalIgnoreCase))
                return destinationBase;

            string relative = remotePath.Substring("/vol/content/".Length);
            string[] parts = relative.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            string local = destinationBase;
            foreach (string part in parts) local = Path.Combine(local, SanitizeLocalName(part));
            return local;
        }

        private static string SanitizeLocalName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "unnamed";
            string invalid = new string(Path.GetInvalidFileNameChars()) + "/\\";
            var builder = new StringBuilder(name.Length);
            foreach (char c in name)
                builder.Append(invalid.IndexOf(c) >= 0 || char.IsControl(c) ? '_' : c);

            string cleaned = builder.ToString().Trim().TrimEnd('.');
            if (cleaned.Length == 0) return "unnamed";

            string deviceName = Path.GetFileNameWithoutExtension(cleaned).ToUpperInvariant();
            if (deviceName == "CON" || deviceName == "PRN" || deviceName == "AUX" || deviceName == "NUL" ||
                (deviceName.Length == 4 && (deviceName.StartsWith("COM", StringComparison.Ordinal) || deviceName.StartsWith("LPT", StringComparison.Ordinal)) &&
                 deviceName[3] >= '1' && deviceName[3] <= '9'))
                cleaned = "_" + cleaned;

            return cleaned;
        }

        private static string NormalizeFsPath(string path)
        {
            path = (path ?? string.Empty).Trim().Replace('\\', '/');
            if (path.Length == 0) path = "/vol/content";
            if (!path.StartsWith("/", StringComparison.Ordinal)) path = "/vol/content/" + path;

            string[] rawParts = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            var parts = new List<string>();
            foreach (string raw in rawParts)
            {
                if (raw == ".") continue;
                if (raw == "..")
                {
                    if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
                    continue;
                }
                parts.Add(raw);
            }

            string normalized = "/" + string.Join("/", parts.ToArray());
            if (!normalized.Equals("/vol/content", StringComparison.OrdinalIgnoreCase) &&
                !normalized.StartsWith("/vol/content/", StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("The current-game browser is limited to /vol/content.");

            return normalized;
        }

        private static string CombineRemotePath(string parent, string name)
        {
            if (!IsSafeRemoteEntryName(name)) throw new InvalidDataException("Unsafe remote entry name.");
            parent = NormalizeFsPath(parent);
            return parent.EndsWith("/", StringComparison.Ordinal) ? parent + name : parent + "/" + name;
        }

        private static bool IsSafeRemoteEntryName(string name)
        {
            return !string.IsNullOrWhiteSpace(name) && name != "." && name != ".." &&
                name.IndexOf('/') < 0 && name.IndexOf('\\') < 0 && name.IndexOf('\0') < 0;
        }

        private static string EncodeProtocolText(string value)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(value ?? string.Empty));
        }

        private static string DecodeProtocolText(string value)
        {
            try
            {
                return Encoding.UTF8.GetString(Convert.FromBase64String(value ?? string.Empty));
            }
            catch (FormatException)
            {
                return value ?? string.Empty;
            }
        }

        private static string FormatFileSize(long bytes)
        {
            if (bytes < 0) return "Unknown";
            if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            string[] units = { "KB", "MB", "GB", "TB" };
            double value = bytes;
            int unit = -1;
            do
            {
                value /= 1024.0;
                unit++;
            }
            while (value >= 1024.0 && unit < units.Length - 1);

            return value.ToString(value >= 100 ? "0" : value >= 10 ? "0.0" : "0.00", CultureInfo.InvariantCulture) + " " + units[unit];
        }

        private async Task DumpAsync()
        {
            string startText = CleanHex(txtDumpStart.Text);
            string endText = CleanHex(txtDumpEnd.Text);

            if (!IsEightHex(startText) || !IsEightHex(endText))
            {
                Log("Dump failed: start and end must be 8 hex digits.");
                return;
            }

            uint start = ParseHexUInt(startText);
            uint end = ParseHexUInt(endText);

            if (end <= start)
            {
                Log("Dump failed: end address must be higher than start address.");
                return;
            }

            uint length = end - start;
            string lengthText = length.ToString("X8", CultureInfo.InvariantCulture);

            progressDump.Style = ProgressBarStyle.Marquee;
            progressDump.MarqueeAnimationSpeed = 30;
            lblDumpProgress.Text = "Dumping...";
            DumpReply reply;
            try
            {
                reply = await DumpBytesStreamAsync(start, length, 120000);
            }
            finally
            {
                progressDump.Style = ProgressBarStyle.Blocks;
                progressDump.MarqueeAnimationSpeed = 0;
            }
            if (reply.Error != null)
            {
                progressDump.Value = 0;
                lblDumpProgress.Text = "Failed";
                Log(reply.Error);
                return;
            }

            byte[] bytes = reply.Bytes;
            progressDump.Value = 100;
            lblDumpProgress.Text = "100% - " + bytes.Length.ToString(CultureInfo.InvariantCulture) + " bytes received";
            bool asBin = Convert.ToString(cmbDumpFormat.SelectedItem) == "BIN";

            using (var dialog = new SaveFileDialog())
            {
                dialog.FileName = "dump_" + startText + "_" + endText + (asBin ? ".bin" : ".txt");
                dialog.Filter = "Text dump (*.txt)|*.txt|Binary dump (*.bin)|*.bin";
                dialog.FilterIndex = asBin ? 2 : 1;
                dialog.DefaultExt = asBin ? "bin" : "txt";
                dialog.AddExtension = true;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;

                if (dialog.FilterIndex == 2 || Path.GetExtension(dialog.FileName).Equals(".bin", StringComparison.OrdinalIgnoreCase))
                {
                    string fileName = Path.ChangeExtension(dialog.FileName, ".bin");
                    File.WriteAllBytes(fileName, bytes);
                    Log("Saved BIN dump: " + fileName + " (" + bytes.Length + " bytes)");
                }
                else
                {
                    string fileName = Path.ChangeExtension(dialog.FileName, ".txt");
                    string dumpText = FormatDumpText(start, end, length, bytes);
                    File.WriteAllText(fileName, dumpText, Encoding.UTF8);
                    Log("Saved TXT dump: " + fileName + " (" + bytes.Length + " bytes)");
                }
            }
        }

        private void ToggleAllMultiWriteRows()
        {
            gridMultiWrite.EndEdit();
            bool hasDisabledRow = false;
            foreach (DataGridViewRow row in gridMultiWrite.Rows)
            {
                if (row.IsNewRow) continue;
                bool enabled = Convert.ToBoolean(row.Cells["Enabled"].Value ?? false, CultureInfo.InvariantCulture);
                if (!enabled) { hasDisabledRow = true; break; }
            }

            foreach (DataGridViewRow row in gridMultiWrite.Rows)
            {
                if (!row.IsNewRow) row.Cells["Enabled"].Value = hasDisabledRow;
            }

            gridMultiWrite.RefreshEdit();
            Log(hasDisabledRow ? "Enabled all Multi-write rows." : "Disabled all Multi-write rows.");
        }

        private void AddMultiWriteRow()
        {
            int index = gridMultiWrite.Rows.Add();
            DataGridViewRow row = gridMultiWrite.Rows[index];
            row.Cells["Enabled"].Value = true;
            row.Cells["Status"].Value = "Ready";
        }

        private void RemoveSelectedMultiWriteRows()
        {
            foreach (DataGridViewRow row in gridMultiWrite.SelectedRows)
            {
                if (!row.IsNewRow) gridMultiWrite.Rows.Remove(row);
            }
        }

        private void PasteMultiWritesIntoTable()
        {
            var writes = ParseWrites(txtMultiPaste.Text);
            if (writes.Count == 0)
            {
                Log("No valid address/value lines found in paste box.");
                return;
            }

            foreach (WriteItem item in writes)
            {
                int index = gridMultiWrite.Rows.Add();
                DataGridViewRow row = gridMultiWrite.Rows[index];
                row.Cells["Enabled"].Value = true;
                row.Cells["Address"].Value = item.Address;
                row.Cells["Value"].Value = item.Value;
                row.Cells["Original"].Value = GetKnownOriginal(item.Address);
                row.Cells["Status"].Value = "Ready";
            }

            Log("Added " + writes.Count + " writes to table.");
        }

        private async Task MultiWriteEnabledAsync()
        {
            gridMultiWrite.EndEdit();
            var rows = GetEnabledMultiRows();
            if (rows.Count == 0) { Log("No enabled writes found."); return; }

            int batchSize = (int)numMultiBatchSize.Value;
            int delayMs = (int)numMultiDelay.Value;
            int ok = 0, failed = 0, count = 0;

            Log("Multi-write count: " + rows.Count);

            foreach (DataGridViewRow row in rows)
            {
                string addrText = Convert.ToString(row.Cells["Address"].Value);
                string address = await MwResolveAddressAsync(addrText);
                string value = CleanHex(Convert.ToString(row.Cells["Value"].Value));

                if (address == null && IsPointerText(addrText))
                {
                    row.Cells["Status"].Value = "Pointer doesn't point anywhere right now";
                    failed++;
                    continue;
                }
                if (address == null || !IsEightHex(value))
                {
                    row.Cells["Status"].Value = "Invalid address/value";
                    failed++;
                    continue;
                }

                // v20.6: retry the original read, write, then READ BACK and retry. If a line still did not land,
                // STOP: rows after it (usually a hook into a cave) must never be written onto a broken cave.
                bool captured = false;
                for (int t = 0; t < 3 && !captured; t++)
                {
                    try { captured = await EnsureOriginalCapturedAsync(address, row); } catch (Exception) { captured = false; }
                    if (!captured) await Task.Delay(80);
                }
                bool success = false;
                string lastReply = "";
                if (captured)
                {
                    uint want = ParseHexUInt(value);
                    for (int t = 0; t < 4 && !success; t++)
                    {
                        try
                        {
                            lastReply = await SendCommandWithRetryAsync("WRITE32 " + address + " " + value, 8000, null, 2);
                            if ((lastReply ?? "").Trim().StartsWith("ERR", StringComparison.OrdinalIgnoreCase)) { success = false; }
                            else success = await AtRead32Async(ParseHexUInt(address)) == want;
                        }
                        catch (Exception ex) { lastReply = ex.Message; success = false; }
                        if (!success) await Task.Delay(80);
                    }
                }
                if (!success)
                {
                    row.Cells["Status"].Value = captured ? "FAILED (read back wrong) - STOPPED here" : "Original capture failed - STOPPED here";
                    failed++;
                    bool after = false;
                    int skipped = 0;
                    foreach (DataGridViewRow r2 in rows)
                    {
                        if (r2 == row) { after = true; continue; }
                        if (after) { r2.Cells["Status"].Value = "Not written (stopped after a failed line)"; skipped++; }
                    }
                    Log("Multi-write STOPPED at " + address + ": the line did not write after 4 tries (" + lastReply + "). " + skipped + " row(s) after it were NOT written, so no hook jumps into a half-written cave. Press Write again to retry.");
                    break;
                }
                row.Cells["Status"].Value = IsPointerText(addrText) ? "OK (" + address + ")" : "OK";
                ok++;
                RegisterWriteLog(address, value);

                count++;
                if (delayMs > 0) await Task.Delay(delayMs);
                if (batchSize > 0 && count % batchSize == 0) await Task.Delay(Math.Max(50, delayMs * 5));
            }

            Log("Multi-write done. OK=" + ok + " Failed=" + failed);
        }

        private async Task MultiRestoreEnabledAsync()
        {
            gridMultiWrite.EndEdit();
            var rows = GetEnabledMultiRows();
            if (rows.Count == 0) { Log("No enabled rows found."); return; }

            int batchSize = (int)numMultiBatchSize.Value;
            int delayMs = (int)numMultiDelay.Value;
            int ok = 0, failed = 0, count = 0;

            foreach (DataGridViewRow row in rows)
            {
                string address = await MwResolveAddressAsync(Convert.ToString(row.Cells["Address"].Value));
                string original = CleanHex(Convert.ToString(row.Cells["Original"].Value));

                if (address == null)
                {
                    row.Cells["Status"].Value = "Invalid address";
                    failed++;
                    continue;
                }

                if (!IsEightHex(original) && originalValuesByAddress.ContainsKey(address))
                    original = originalValuesByAddress[address];

                if (!IsEightHex(original))
                {
                    row.Cells["Status"].Value = "No original captured";
                    failed++;
                    continue;
                }

                string reply = await SendCommandWithRetryAsync("WRITE32 " + address + " " + original, 8000, null, 2);
                bool success = reply.StartsWith("OK", StringComparison.OrdinalIgnoreCase);
                row.Cells["Status"].Value = success ? "Restored" : reply;
                if (success)
                {
                    ok++;
                    RegisterWriteLog(address, original);
                }
                else failed++;

                count++;
                if (delayMs > 0) await Task.Delay(delayMs);
                if (batchSize > 0 && count % batchSize == 0) await Task.Delay(Math.Max(50, delayMs * 5));
            }

            Log("Multi-restore done. OK=" + ok + " Failed=" + failed);
        }

        private List<DataGridViewRow> GetEnabledMultiRows()
        {
            var result = new List<DataGridViewRow>();
            foreach (DataGridViewRow row in gridMultiWrite.Rows)
            {
                if (row.IsNewRow) continue;
                object value = row.Cells["Enabled"].Value;
                bool enabled = value == null || value == DBNull.Value || Convert.ToBoolean(value, CultureInfo.InvariantCulture);
                if (enabled) result.Add(row);
            }
            return result;
        }

        private async Task<bool> EnsureOriginalCapturedAsync(string address, DataGridViewRow row)
        {
            address = CleanHex(address);
            if (!IsEightHex(address)) return false;

            string original;
            if (originalValuesByAddress.TryGetValue(address, out original) && IsEightHex(original))
            {
                if (row != null) row.Cells["Original"].Value = original;
                return true;
            }

            string reply = await SendCommandWithRetryAsync("READ32 " + address, 8000, null, 2);
            string hex = ExtractOkHex(reply);
            if (!IsEightHex(hex)) return false;

            originalValuesByAddress[address] = hex;
            if (row != null) row.Cells["Original"].Value = hex;
            Log("Captured original " + address + " " + hex);
            return true;
        }

        private string GetKnownOriginal(string address)
        {
            address = CleanHex(address);
            string original;
            if (originalValuesByAddress.TryGetValue(address, out original)) return original;
            return string.Empty;
        }

        private async Task<string> SendCommandWithRetryAsync(string command, int timeoutMs, string readUntilFooter, int retries)
        {
            Exception last = null;
            string reply = string.Empty;

            for (int attempt = 0; attempt <= retries; attempt++)
            {
                try
                {
                    reply = await SendCommandAsync(command, timeoutMs, readUntilFooter);
                    if (!reply.StartsWith("ERR", StringComparison.OrdinalIgnoreCase)) return reply;
                }
                catch (Exception ex)
                {
                    last = ex;
                    DebugWrite("RETRY " + command, ex.ToString());
                }

                await Task.Delay(75 + attempt * 100);
            }

            if (last != null) return "FAILED " + last.Message;
            return reply.Length == 0 ? "FAILED no response" : reply;
        }

        private async Task<string> SendCommandAsync(string command, int timeoutMs, string readUntilFooter)
        {
            bool isPing = string.Equals(command, "PING", StringComparison.OrdinalIgnoreCase);
            if (!memoryConnected && !isPing)
                throw new InvalidOperationException("Connect to the Mambo plugin first.");

            string ip = txtIp.Text.Trim();
            int port = (int)numPort.Value;

            return await Task.Run(delegate
            {
                using (var client = new TcpClient())
                {
                    var connectTask = client.ConnectAsync(ip, port);
                    if (!connectTask.Wait(timeoutMs)) throw new TimeoutException("Connect timeout.");

                    client.ReceiveTimeout = timeoutMs;
                    client.SendTimeout = 3000;

                    using (NetworkStream stream = client.GetStream())
                    {
                        byte[] request = Encoding.ASCII.GetBytes(command + "\n");
                        stream.Write(request, 0, request.Length);
                        stream.Flush();

                        var buffer = new byte[8192];
                        var builder = new StringBuilder();

                        while (true)
                        {
                            int read = stream.Read(buffer, 0, buffer.Length);
                            if (read <= 0) break;

                            string chunk = Encoding.ASCII.GetString(buffer, 0, read);
                            builder.Append(chunk);

                            string current = builder.ToString();

                            if (readUntilFooter == null)
                            {
                                if (current.EndsWith("\n", StringComparison.Ordinal)) break;
                            }
                            else
                            {
                                bool footerReached = current.IndexOf(readUntilFooter, StringComparison.OrdinalIgnoreCase) >= 0;
                                bool errorLineReached = current.StartsWith("ERR", StringComparison.OrdinalIgnoreCase) &&
                                    current.EndsWith("\n", StringComparison.Ordinal);
                                if (footerReached || errorLineReached) break;
                            }
                        }

                        return builder.ToString().Trim();
                    }
                }
            });
        }

        private void RegisterWriteLog(string address, string value)
        {
            address = CleanHex(address);
            value = CleanHex(value);
            if (!IsEightHex(address) || !IsEightHex(value)) return;

            if (!writeLogWrittenByAddress.ContainsKey(address) && !writeLogRestoreByAddress.ContainsKey(address))
                writeLogOrder.Add(address);

            writeLogWrittenByAddress[address] = value;

            string original;
            if (originalValuesByAddress.TryGetValue(address, out original) && IsEightHex(original))
                writeLogRestoreByAddress[address] = original;

            RefreshWriteLogBoxes();
        }

        private void RefreshWriteLogBoxes()
        {
            if (txtWriteLogWritten != null) txtWriteLogWritten.Text = BuildWriteLogText(writeLogWrittenByAddress);
            if (txtWriteLogRestore != null) txtWriteLogRestore.Text = BuildWriteLogText(writeLogRestoreByAddress);
        }

        private string BuildWriteLogText(Dictionary<string, string> values)
        {
            var sb = new StringBuilder();
            foreach (string address in writeLogOrder)
            {
                string value;
                if (values.TryGetValue(address, out value) && IsEightHex(address) && IsEightHex(value))
                    sb.AppendLine(address.ToUpperInvariant() + " " + value.ToUpperInvariant());
            }
            return sb.ToString();
        }

        private void CopyWrittenValuesLog()
        {
            string text = BuildWriteLogText(writeLogWrittenByAddress);
            if (text.Length > 0) Clipboard.SetText(text);
        }

        private void CopyRestoreValuesLog()
        {
            string text = BuildWriteLogText(writeLogRestoreByAddress);
            if (text.Length > 0) Clipboard.SetText(text);
        }

        private void SaveWrittenValuesLog()
        {
            SaveWriteLogText("written_values.txt", BuildWriteLogText(writeLogWrittenByAddress));
        }

        private void SaveRestoreValuesLog()
        {
            SaveWriteLogText("restore_values.txt", BuildWriteLogText(writeLogRestoreByAddress));
        }

        private void SaveWriteLogText(string defaultName, string text)
        {
            using (var dialog = new SaveFileDialog())
            {
                dialog.FileName = defaultName;
                dialog.Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*";
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    File.WriteAllText(dialog.FileName, text, Encoding.UTF8);
                    Log("Saved: " + dialog.FileName);
                }
            }
        }

        private void ClearWriteLog()
        {
            writeLogOrder.Clear();
            writeLogWrittenByAddress.Clear();
            writeLogRestoreByAddress.Clear();
            RefreshWriteLogBoxes();
        }

        private void LoadWritesFile()
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*";
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    txtMultiPaste.Text = File.ReadAllText(dialog.FileName);
                    Log("Loaded: " + dialog.FileName);
                }
            }
        }

        private void SaveWritesFile()
        {
            gridMultiWrite.EndEdit();
            using (var dialog = new SaveFileDialog())
            {
                dialog.FileName = "writes.txt";
                dialog.Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*";
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    File.WriteAllText(dialog.FileName, BuildWritesTextFromTable(), Encoding.UTF8);
                    Log("Saved: " + dialog.FileName);
                }
            }
        }

        private string BuildWritesTextFromTable()
        {
            var sb = new StringBuilder();
            foreach (DataGridViewRow row in gridMultiWrite.Rows)
            {
                if (row.IsNewRow) continue;
                string rawAddr = (Convert.ToString(row.Cells["Address"].Value) ?? "").Trim();
                string address = IsPointerText(rawAddr) ? rawAddr : CleanHex(rawAddr);
                string value = CleanHex(Convert.ToString(row.Cells["Value"].Value));
                if ((IsEightHex(address) || IsPointerText(address)) && IsEightHex(value)) sb.AppendLine(address + " " + value);
            }
            return sb.ToString();
        }

        private void AddCollectionFolder()
        {
            string parentFolder = GetSelectedFolderForNewCode();
            string name = Prompt("Add Folder", "Folder name:", "New Folder");
            if (string.IsNullOrWhiteSpace(name)) return;

            name = NormalizeFolderPath(name);
            if (name.Length == 0) return;

            string path = CombineFolderPath(parentFolder, name);
            if (FolderExists(path))
            {
                Log("Folder already exists: " + path);
                return;
            }

            EnsureFolderPath(path);
            RefreshCollectionTree();
        }

        private void EditSelectedCode()
        {
            if (treeCollection == null || treeCollection.SelectedNode == null) return;
            CodeEntry entry = treeCollection.SelectedNode.Tag as CodeEntry;
            if (entry == null) return;
            OpenCodeEditor(entry);
        }

        private void DeleteSelectedCollectionItem()
        {
            if (treeCollection == null || treeCollection.SelectedNode == null) return;

            CodeEntry entry = treeCollection.SelectedNode.Tag as CodeEntry;
            if (entry != null)
            {
                codeEntries.Remove(entry);
                RefreshCollectionTree();
                return;
            }

            string folder = GetFolderPathFromNode(treeCollection.SelectedNode);
            if (!string.IsNullOrWhiteSpace(folder))
            {
                collectionFolders.RemoveAll(delegate (string f) { return IsSameFolderOrChild(f, folder); });
                foreach (CodeEntry code in codeEntries)
                {
                    if (IsSameFolderOrChild(code.Folder, folder)) code.Folder = string.Empty;
                }
                RefreshCollectionTree();
            }
        }

        private void OpenCodeEditor(CodeEntry existing)
        {
            CodeEntry editing = existing;
            bool isNew = editing == null;
            if (isNew)
            {
                editing = new CodeEntry();
                editing.Id = Guid.NewGuid().ToString("N");
                editing.Name = "New finding";
                editing.Address = CleanHex(txtAddress.Text);
                editing.OriginalValue = CleanHex(txtOriginal.Text);
                editing.Folder = GetSelectedFolderForNewCode();
            }

            var page = new TabPage(isNew ? "Add Code" : "Edit Code");
            page.ToolTipText = "Code editor with game, folder, address, original value, and notes.";
            page.Tag = editing;

            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 8, Padding = new Padding(10) };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            page.Controls.Add(panel);

            TextBox txtName = AddLabeledTextBox(panel, "Name:", 0, 0, editing.Name, "Code/finding name.");
            ComboBox cmbFolder = AddFolderCombo(panel, 2, 0, editing.Folder);
            TextBox txtGame = AddLabeledTextBox(panel, "Game:", 0, 1, editing.Game, "Manual game name, for example Mario Kart 8 or Splatoon.");
            TextBox txtTracks = AddLabeledTextBox(panel, "Track / Stage:", 2, 1, editing.Tracks, "Track, map, or stage name.");
            TextBox txtAddressBox = AddLabeledTextBox(panel, "Address:", 0, 2, editing.Address, "8-digit address.");
            TextBox txtOriginalBox = AddLabeledTextBox(panel, "Original value:", 2, 2, editing.OriginalValue, "Original 8-digit value.");
            TextBox txtHigher = AddLabeledTextBox(panel, "If higher than original value:", 0, 3, editing.Higher, "What happens when the value is higher.");
            panel.SetColumnSpan(txtHigher, 3);
            TextBox txtLower = AddLabeledTextBox(panel, "If lower than original value:", 0, 4, editing.Lower, "What happens when the value is lower.");
            panel.SetColumnSpan(txtLower, 3);
            TextBox txtZero = AddLabeledTextBox(panel, "If value is 00000000:", 0, 5, editing.Zero, "What happens when the value is zero.");
            panel.SetColumnSpan(txtZero, 3);

            panel.Controls.Add(new Label { Text = "Notes:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 6);
            TextBox txtNotes = new TextBox { Text = editing.Notes, Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Height = 120 };
            Tip(txtNotes, "Extra notes for this code.");
            panel.Controls.Add(txtNotes, 1, 6);
            panel.SetColumnSpan(txtNotes, 3);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            AddButton(buttons, "Save Code", 110, delegate
            {
                string name = txtName.Text.Trim();
                string address = CleanHex(txtAddressBox.Text);
                string original = CleanHex(txtOriginalBox.Text);

                if (name.Length == 0) name = "Unnamed finding";
                if (address.Length > 0 && !IsEightHex(address)) { Log("Code not saved: address must be blank or 8 hex digits."); return; }
                if (original.Length > 0 && !IsEightHex(original)) { Log("Code not saved: original value must be blank or 8 hex digits."); return; }

                string folder = NormalizeFolderPath(Convert.ToString(cmbFolder.Text));
                if (folder.Length > 0) EnsureFolderPath(folder);

                editing.Name = name;
                editing.Folder = folder;
                editing.Game = txtGame.Text.Trim();
                editing.Tracks = txtTracks.Text.Trim();
                editing.Address = address;
                editing.OriginalValue = original;
                editing.Higher = txtHigher.Text.Trim();
                editing.Lower = txtLower.Text.Trim();
                editing.Zero = txtZero.Text.Trim();
                editing.Notes = txtNotes.Text.Trim();

                if (isNew) codeEntries.Add(editing);
                RefreshCollectionTree();
                Log("Code saved: " + editing.Name);
                mainTabs.TabPages.Remove(page);
            }, "Saves this code into the selected folder. Leave folder blank for root.");
            AddButton(buttons, "Cancel", 90, delegate { mainTabs.TabPages.Remove(page); }, "Closes this editor tab without saving.");
            panel.Controls.Add(buttons, 0, 7);
            panel.SetColumnSpan(buttons, 4);

            mainTabs.TabPages.Add(page);
            mainTabs.SelectedTab = page;
        }

        private TextBox AddLabeledTextBox(TableLayoutPanel panel, string label, int col, int row, string value, string tip)
        {
            panel.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, col, row);
            TextBox box = new TextBox { Text = value ?? string.Empty, Dock = DockStyle.Fill };
            Tip(box, tip);
            panel.Controls.Add(box, col + 1, row);
            return box;
        }

        private ComboBox AddFolderCombo(TableLayoutPanel panel, int col, int row, string selected)
        {
            panel.Controls.Add(new Label { Text = "Folder:", AutoSize = true, Anchor = AnchorStyles.Left }, col, row);
            ComboBox combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill };
            foreach (string folder in collectionFolders) combo.Items.Add(folder);
            combo.Text = NormalizeFolderPath(selected);
            Tip(combo, "Folder for this code. Type a folder path like Object/Speed, or leave blank for root.");
            panel.Controls.Add(combo, col + 1, row);
            return combo;
        }

        private string GetSelectedFolderForNewCode()
        {
            if (treeCollection == null || treeCollection.SelectedNode == null) return string.Empty;

            CodeEntry code = treeCollection.SelectedNode.Tag as CodeEntry;
            if (code != null) return NormalizeFolderPath(code.Folder);

            return GetFolderPathFromNode(treeCollection.SelectedNode);
        }

        private bool FolderExists(string folder)
        {
            folder = NormalizeFolderPath(folder);
            if (folder.Length == 0) return true;

            foreach (string existing in collectionFolders)
                if (string.Equals(NormalizeFolderPath(existing), folder, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private void RefreshCollectionTree()
        {
            if (treeCollection == null) return;
            treeCollection.BeginUpdate();
            treeCollection.Nodes.Clear();

            var normalizedFolders = new List<string>();
            foreach (string folder in collectionFolders)
            {
                string normalized = NormalizeFolderPath(folder);
                if (normalized.Length > 0) EnsureFolderPath(normalized, normalizedFolders);
            }

            foreach (CodeEntry entry in codeEntries)
            {
                entry.Folder = NormalizeFolderPath(entry.Folder);
                if (entry.Folder.Length > 0) EnsureFolderPath(entry.Folder, normalizedFolders);
            }

            collectionFolders.Clear();
            collectionFolders.AddRange(normalizedFolders);

            var nodeByFolder = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);
            foreach (string folder in collectionFolders)
            {
                string parent = GetParentFolderPath(folder);
                TreeNode folderNode = new TreeNode(GetFolderLeafName(folder));
                folderNode.Tag = FolderTagPrefix + folder;
                nodeByFolder[folder] = folderNode;

                TreeNode parentNode;
                if (parent.Length > 0 && nodeByFolder.TryGetValue(parent, out parentNode)) parentNode.Nodes.Add(folderNode);
                else treeCollection.Nodes.Add(folderNode);
            }

            foreach (CodeEntry entry in codeEntries)
            {
                string folder = NormalizeFolderPath(entry.Folder);
                TreeNodeCollection targetNodes = treeCollection.Nodes;
                TreeNode folderNode;
                if (folder.Length > 0 && nodeByFolder.TryGetValue(folder, out folderNode)) targetNodes = folderNode.Nodes;
                targetNodes.Add(CreateCodeNode(entry));
            }

            treeCollection.ExpandAll();
            treeCollection.EndUpdate();
        }

        private TreeNode CreateCodeNode(CodeEntry entry)
        {
            string label = string.IsNullOrWhiteSpace(entry.Name) ? "Unnamed finding" : entry.Name;
            if (!string.IsNullOrWhiteSpace(entry.Game)) label += "  [" + entry.Game + "]";
            if (!string.IsNullOrWhiteSpace(entry.Address)) label += "  " + entry.Address;

            TreeNode codeNode = new TreeNode(label);
            codeNode.Tag = entry;
            return codeNode;
        }

        private void CollectionTree_ItemDrag(object sender, ItemDragEventArgs e)
        {
            TreeNode node = e.Item as TreeNode;
            if (node == null) return;
            DoDragDrop(node, DragDropEffects.Move);
        }

        private void CollectionTree_DragEnter(object sender, DragEventArgs e)
        {
            e.Effect = e.Data.GetDataPresent(typeof(TreeNode)) ? DragDropEffects.Move : DragDropEffects.None;
        }

        private void CollectionTree_DragOver(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(typeof(TreeNode)))
            {
                e.Effect = DragDropEffects.None;
                return;
            }

            Point point = treeCollection.PointToClient(new Point(e.X, e.Y));
            TreeNode target = treeCollection.GetNodeAt(point);
            treeCollection.SelectedNode = target;
            e.Effect = DragDropEffects.Move;
        }

        private void CollectionTree_DragDrop(object sender, DragEventArgs e)
        {
            TreeNode dragged = e.Data.GetData(typeof(TreeNode)) as TreeNode;
            if (dragged == null) return;

            Point point = treeCollection.PointToClient(new Point(e.X, e.Y));
            TreeNode target = treeCollection.GetNodeAt(point);
            string targetFolder = GetDropTargetFolder(target);

            CodeEntry draggedCode = dragged.Tag as CodeEntry;
            if (draggedCode != null)
            {
                draggedCode.Folder = targetFolder;
                RefreshCollectionTree();
                return;
            }

            string oldFolder = GetFolderPathFromNode(dragged);
            if (oldFolder.Length == 0) return;
            if (string.Equals(oldFolder, targetFolder, StringComparison.OrdinalIgnoreCase)) return;
            if (IsSameFolderOrChild(targetFolder, oldFolder))
            {
                Log("Cannot move a folder inside itself.");
                return;
            }

            string newFolder = CombineFolderPath(targetFolder, GetFolderLeafName(oldFolder));
            if (FolderExists(newFolder))
            {
                Log("Cannot move folder. Target already contains: " + newFolder);
                return;
            }

            MoveFolderPath(oldFolder, newFolder);
            RefreshCollectionTree();
        }

        private string GetDropTargetFolder(TreeNode target)
        {
            if (target == null) return string.Empty;

            CodeEntry code = target.Tag as CodeEntry;
            if (code != null) return NormalizeFolderPath(code.Folder);

            return GetFolderPathFromNode(target);
        }

        private string GetFolderPathFromNode(TreeNode node)
        {
            if (node == null) return string.Empty;
            string folder = node.Tag as string;
            if (folder != null && folder.StartsWith(FolderTagPrefix, StringComparison.Ordinal))
                return NormalizeFolderPath(folder.Substring(FolderTagPrefix.Length));
            return string.Empty;
        }

        private void MoveFolderPath(string oldFolder, string newFolder)
        {
            oldFolder = NormalizeFolderPath(oldFolder);
            newFolder = NormalizeFolderPath(newFolder);

            for (int i = 0; i < collectionFolders.Count; i++)
            {
                string folder = NormalizeFolderPath(collectionFolders[i]);
                if (!IsSameFolderOrChild(folder, oldFolder)) continue;
                string suffix = folder.Length == oldFolder.Length ? string.Empty : folder.Substring(oldFolder.Length + 1);
                collectionFolders[i] = CombineFolderPath(newFolder, suffix);
            }

            foreach (CodeEntry code in codeEntries)
            {
                string folder = NormalizeFolderPath(code.Folder);
                if (!IsSameFolderOrChild(folder, oldFolder)) continue;
                string suffix = folder.Length == oldFolder.Length ? string.Empty : folder.Substring(oldFolder.Length + 1);
                code.Folder = CombineFolderPath(newFolder, suffix);
            }
        }

        private void EnsureFolderPath(string folder)
        {
            EnsureFolderPath(folder, collectionFolders);
        }

        private void EnsureFolderPath(string folder, List<string> list)
        {
            folder = NormalizeFolderPath(folder);
            if (folder.Length == 0) return;

            string[] parts = folder.Split(FolderSeparator);
            string current = string.Empty;
            foreach (string partRaw in parts)
            {
                string part = partRaw.Trim();
                if (part.Length == 0) continue;
                current = CombineFolderPath(current, part);
                if (!ContainsFolder(list, current)) list.Add(current);
            }
        }

        private static bool ContainsFolder(List<string> list, string folder)
        {
            folder = NormalizeFolderPath(folder);
            foreach (string existing in list)
                if (string.Equals(NormalizeFolderPath(existing), folder, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool IsSameFolderOrChild(string folder, string parent)
        {
            folder = NormalizeFolderPath(folder);
            parent = NormalizeFolderPath(parent);
            if (parent.Length == 0) return folder.Length == 0;
            return string.Equals(folder, parent, StringComparison.OrdinalIgnoreCase)
                || folder.StartsWith(parent + FolderSeparator, StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeFolderPath(string folder)
        {
            folder = (folder ?? string.Empty).Replace('\\', FolderSeparator).Trim();
            while (folder.StartsWith(FolderSeparator.ToString(), StringComparison.Ordinal)) folder = folder.Substring(1);
            while (folder.EndsWith(FolderSeparator.ToString(), StringComparison.Ordinal)) folder = folder.Substring(0, folder.Length - 1);

            string[] parts = folder.Split(FolderSeparator);
            var cleaned = new List<string>();
            foreach (string partRaw in parts)
            {
                string part = partRaw.Trim();
                if (part.Length > 0) cleaned.Add(part);
            }
            return string.Join(FolderSeparator.ToString(), cleaned.ToArray());
        }

        private static string CombineFolderPath(string parent, string child)
        {
            parent = NormalizeFolderPath(parent);
            child = NormalizeFolderPath(child);
            if (parent.Length == 0) return child;
            if (child.Length == 0) return parent;
            return parent + FolderSeparator + child;
        }

        private static string GetParentFolderPath(string folder)
        {
            folder = NormalizeFolderPath(folder);
            int index = folder.LastIndexOf(FolderSeparator);
            if (index < 0) return string.Empty;
            return folder.Substring(0, index);
        }

        private static string GetFolderLeafName(string folder)
        {
            folder = NormalizeFolderPath(folder);
            int index = folder.LastIndexOf(FolderSeparator);
            if (index < 0) return folder;
            return folder.Substring(index + 1);
        }

        private void LoadCollectionJson()
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Filter = "MIYABI collection (*.json)|*.json|All files (*.*)|*.*";
                if (dialog.ShowDialog(this) != DialogResult.OK) return;

                string json = File.ReadAllText(dialog.FileName, Encoding.UTF8);
                CollectionFile file = JsonSerializer.Deserialize<CollectionFile>(json);
                codeEntries.Clear();
                collectionFolders.Clear();

                if (file != null)
                {
                    if (file.Folders != null) collectionFolders.AddRange(file.Folders);
                    if (file.Codes != null) codeEntries.AddRange(file.Codes);
                }

                RefreshCollectionTree();
                Log("Loaded collection: " + dialog.FileName);
            }
        }

        private void SaveCollectionJson()
        {
            using (var dialog = new SaveFileDialog())
            {
                dialog.FileName = "mambo_code_collection.json";
                dialog.Filter = "MIYABI collection (*.json)|*.json|All files (*.*)|*.*";
                dialog.DefaultExt = "json";
                dialog.AddExtension = true;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;

                var file = new CollectionFile();
                file.Folders = collectionFolders;
                file.Codes = codeEntries;

                var options = new JsonSerializerOptions { WriteIndented = true };
                string json = JsonSerializer.Serialize(file, options);
                File.WriteAllText(dialog.FileName, json, Encoding.UTF8);
                Log("Saved collection: " + dialog.FileName);
            }
        }

        private string Prompt(string title, string message, string defaultText)
        {
            using (var form = new Form())
            using (var label = new Label())
            using (var box = new TextBox())
            using (var ok = new Button())
            using (var cancel = new Button())
            {
                form.Text = title;
                form.StartPosition = FormStartPosition.CenterParent;
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.MinimizeBox = false;
                form.MaximizeBox = false;
                form.ClientSize = new Size(420, 120);

                label.Text = message;
                label.SetBounds(10, 10, 390, 20);
                box.Text = defaultText ?? string.Empty;
                box.SetBounds(10, 35, 390, 24);
                ok.Text = "OK";
                ok.SetBounds(230, 75, 80, 28);
                ok.DialogResult = DialogResult.OK;
                cancel.Text = "Cancel";
                cancel.SetBounds(320, 75, 80, 28);
                cancel.DialogResult = DialogResult.Cancel;

                form.Controls.AddRange(new Control[] { label, box, ok, cancel });
                form.AcceptButton = ok;
                form.CancelButton = cancel;

                if (form.ShowDialog(this) == DialogResult.OK) return box.Text;
                return string.Empty;
            }
        }

        private static void AddGridColumn(DataGridView grid, string name, string header)
        {
            var column = new DataGridViewTextBoxColumn();
            column.Name = name;
            column.HeaderText = header;
            column.SortMode = DataGridViewColumnSortMode.NotSortable;
            grid.Columns.Add(column);
        }

        // v18.5: true for pointer text like [[10B8C288]+2A4]+130 (Multi-write pointer support).
        private static bool IsPointerText(string t)
        {
            t = (t ?? "").Trim();
            return t.StartsWith("[") && t.IndexOf(']') > 0;
        }

        // v18.5: turns a Multi-write address cell (8 hex digits or a pointer) into 8 hex digits, or null.
        private async Task<string> MwResolveAddressAsync(string cellText)
        {
            string t = (cellText ?? "").Trim();
            if (IsPointerText(t))
            {
                uint? r = await PtrResolveTextAsync(t);
                return r.HasValue ? r.Value.ToString("X8", CultureInfo.InvariantCulture) : null;
            }
            string h = CleanHex(t);
            return IsEightHex(h) ? h : null;
        }

        private static List<WriteItem> ParseWrites(string text)
        {
            var result = new List<WriteItem>();

            using (var reader = new StringReader(text ?? string.Empty))
            {
                string line;

                while ((line = reader.ReadLine()) != null)
                {
                    int comment = line.IndexOf('#');
                    if (comment >= 0) line = line.Substring(0, comment);

                    line = line.Trim();
                    if (line.Length == 0) continue;

                    line = line.Replace(",", " ");
                    string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

                    string address = null;
                    string value = null;

                    if (parts.Length >= 3 &&
                        (parts[0].Equals("WRITE", StringComparison.OrdinalIgnoreCase) ||
                         parts[0].Equals("WRITE32", StringComparison.OrdinalIgnoreCase)))
                    {
                        address = CleanHex(parts[1]);
                        value = CleanHex(parts[2]);
                    }
                    else if (parts.Length >= 2)
                    {
                        address = CleanHex(parts[0]);
                        value = CleanHex(parts[1]);
                    }

                    // v18.5: an address may also be a pointer like [[10C6C320]+0]+20 (resolved when writing).
                    string rawAddr = (parts.Length >= 3 && (parts[0].Equals("WRITE", StringComparison.OrdinalIgnoreCase) || parts[0].Equals("WRITE32", StringComparison.OrdinalIgnoreCase))) ? parts[1] : (parts.Length >= 2 ? parts[0] : null);
                    if (rawAddr != null && rawAddr.StartsWith("[")) address = rawAddr.Trim();

                    if (address == null || value == null) continue;
                    if ((!IsEightHex(address) && !IsPointerText(address)) || !IsEightHex(value)) continue;

                    result.Add(new WriteItem { Address = address, Value = value });
                }
            }

            return result;
        }

        private void RefreshOriginalForCurrentAddress()
        {
            if (txtAddress == null || txtOriginal == null) return;

            string address = CleanHex(txtAddress.Text);

            if (IsEightHex(address) && originalValuesByAddress.ContainsKey(address))
                txtOriginal.Text = originalValuesByAddress[address];
            else
                txtOriginal.Clear();
        }

        private void SetOriginalValueForCurrentAddress(string original)
        {
            string address = CleanHex(txtAddress.Text);
            original = CleanHex(original);

            if (!IsEightHex(address) || !IsEightHex(original))
            {
                Log("Set Original failed: address and value must be 8 hex digits.");
                return;
            }

            originalValuesByAddress[address] = original;
            txtOriginal.Text = original;
            Log("Original set manually " + address + " " + original);
        }

        private void ConvertFromHex()
        {
            SetConverterFromHex(CleanHex(txtHex.Text));
        }

        private void ConvertFloatToHex()
        {
            float f = float.Parse(txtFloat.Text.Trim(), CultureInfo.InvariantCulture);
            SetConverterFromHex(FloatToHex(f));
        }

        private void ConvertDecToHex()
        {
            uint dec = uint.Parse(txtDec.Text.Trim(), CultureInfo.InvariantCulture);
            SetConverterFromHex(dec.ToString("X8", CultureInfo.InvariantCulture));
        }

        private void ConvertAsciiToHex()
        {
            SetConverterFromHex(AsciiToHex(txtAscii.Text));
        }

        private void SetConverterFromHex(string hex)
        {
            hex = CleanHex(hex);
            if (!IsEightHex(hex)) throw new InvalidOperationException("Hex must be 8 hex digits.");

            txtHex.Text = hex;
            txtFloat.Text = HexToFloat(hex).ToString(CultureInfo.InvariantCulture);
            txtDec.Text = ParseHexUInt(hex).ToString(CultureInfo.InvariantCulture);
            txtAscii.Text = HexToAscii(hex);
        }

        private void AdjustValueFloat(float delta)
        {
            string value = CleanHex(txtValue.Text);

            if (!IsEightHex(value))
            {
                Log("Float adjust failed: value must be 8 hex digits.");
                return;
            }

            float f = HexToFloat(value) + delta;
            string newHex = FloatToHex(f);

            txtValue.Text = newHex;
            SetConverterFromHex(newHex);
            Log("Value float adjusted to " + f.ToString(CultureInfo.InvariantCulture) + " / " + newHex);
        }

        private string ConvertSearchValueToHex(string rawValue)
        {
            string type = Convert.ToString(cmbSearchType.SelectedItem);
            return ParseSearchTypedValue(rawValue, type).ToString("X8", CultureInfo.InvariantCulture);
        }

        private static uint ParseSearchTypedValue(string rawValue, string type)
        {
            string value = (rawValue ?? string.Empty).Trim();

            if (type == "Float") return ParseHexUInt(FloatToHex(float.Parse(value, CultureInfo.InvariantCulture)));
            if (type == "Dec") return uint.Parse(value, CultureInfo.InvariantCulture);
            if (type == "ASCII") return ParseHexUInt(AsciiToHex(value));

            return ParseHexUInt(value);
        }

        private static int CompareSearchValues(uint left, uint right, string type)
        {
            if (type == "Float")
            {
                float lf = UIntToFloat(left);
                float rf = UIntToFloat(right);
                return lf.CompareTo(rf);
            }

            return left.CompareTo(right);
        }

        private static string FormatSearchReply(string reply, string start, string end, string value, string max)
        {
            if (string.IsNullOrWhiteSpace(reply)) return "No search response.";

            var output = new List<string>();
            output.Add("Search results");
            output.Add("Start: 0x" + start + "  End: 0x" + end + "  Value: 0x" + value + "  Max: " + max);

            var addresses = new List<string>();
            string matchesCount = null;
            string readsCount = null;
            bool limitHit = false;

            using (var reader = new StringReader(reply))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    line = line.Trim();
                    if (line.Length == 0) continue;

                    if (line.StartsWith("ERR ", StringComparison.OrdinalIgnoreCase))
                    {
                        output.Add(line);
                        return string.Join(Environment.NewLine, output);
                    }

                    if (line.Equals("LIMIT", StringComparison.OrdinalIgnoreCase))
                    {
                        limitHit = true;
                        continue;
                    }

                    if (line.StartsWith("END MATCHES ", StringComparison.OrdinalIgnoreCase))
                    {
                        string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 3) matchesCount = parts[2];
                        if (parts.Length >= 5) readsCount = parts[4];
                        continue;
                    }

                    if (line.StartsWith("OK SEARCH32", StringComparison.OrdinalIgnoreCase)) continue;

                    if (line.Length == 8 && IsHexString(line))
                    {
                        addresses.Add(line.ToUpperInvariant());
                        continue;
                    }

                    for (int i = 0; i + 7 < line.Length; i++)
                    {
                        string candidate = line.Substring(i, 8);
                        if (IsHexString(candidate) &&
                            (candidate.StartsWith("105", StringComparison.OrdinalIgnoreCase) ||
                             candidate.StartsWith("106", StringComparison.OrdinalIgnoreCase) ||
                             candidate.StartsWith("107", StringComparison.OrdinalIgnoreCase) ||
                             candidate.StartsWith("108", StringComparison.OrdinalIgnoreCase) ||
                             candidate.StartsWith("109", StringComparison.OrdinalIgnoreCase) ||
                             candidate.StartsWith("10A", StringComparison.OrdinalIgnoreCase) ||
                             candidate.StartsWith("10B", StringComparison.OrdinalIgnoreCase) ||
                             candidate.StartsWith("10C", StringComparison.OrdinalIgnoreCase)))
                        {
                            addresses.Add(candidate.ToUpperInvariant());
                            i += 7;
                        }
                    }
                }
            }

            if (!string.IsNullOrEmpty(matchesCount)) output.Add("Matches: " + matchesCount);
            if (!string.IsNullOrEmpty(readsCount)) output.Add("Reads: " + readsCount);
            if (limitHit) output.Add("LIMIT hit.");
            output.Add("Shown addresses: " + addresses.Count);
            output.Add(string.Empty);

            foreach (string address in addresses) output.Add(address);
            if (addresses.Count == 0) output.Add("No addresses found.");

            return string.Join(Environment.NewLine, output);
        }

        private static byte[] ParseDumpBytes(string text)
        {
            var bytes = new List<byte>();

            using (var reader = new StringReader(text ?? string.Empty))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (!line.StartsWith("DATA ", StringComparison.Ordinal)) continue;

                    string hex = line.Substring(5).Trim();
                    for (int i = 0; i + 1 < hex.Length; i += 2)
                        bytes.Add(Convert.ToByte(hex.Substring(i, 2), 16));
                }
            }

            return bytes.ToArray();
        }

        private static string FormatDumpText(uint start, uint end, uint length, byte[] bytes)
        {
            var output = new StringBuilder();

            output.AppendLine("MIYABI TXT Dump");
            output.AppendLine("Start:  0x" + start.ToString("X8", CultureInfo.InvariantCulture));
            output.AppendLine("End:    0x" + end.ToString("X8", CultureInfo.InvariantCulture));
            output.AppendLine("Length: 0x" + length.ToString("X8", CultureInfo.InvariantCulture));
            output.AppendLine("Bytes:  " + bytes.Length.ToString(CultureInfo.InvariantCulture));
            output.AppendLine();
            output.AppendLine("Address   Hex bytes                                           ASCII");
            output.AppendLine("--------  ------------------------------------------------  ----------------");

            for (int offset = 0; offset < bytes.Length; offset += 16)
            {
                uint address = start + (uint)offset;
                var hex = new StringBuilder();
                var ascii = new StringBuilder();

                for (int i = 0; i < 16; i++)
                {
                    int index = offset + i;

                    if (index < bytes.Length)
                    {
                        byte value = bytes[index];
                        hex.Append(value.ToString("X2", CultureInfo.InvariantCulture));
                        ascii.Append(FormatAsciiByte(value));
                    }
                    else
                    {
                        hex.Append("  ");
                        ascii.Append(' ');
                    }

                    if (i < 15) hex.Append(' ');
                }

                output.AppendLine(address.ToString("X8", CultureInfo.InvariantCulture) + ": " + hex.ToString() + "  " + ascii.ToString());
            }

            return output.ToString();
        }

        private static char FormatAsciiByte(byte value)
        {
            if (value >= 32 && value <= 126) return (char)value;
            return '.';
        }

        private void LogDecoded(string hex)
        {
            Log("  HEX:   0x" + hex);
            Log("  DEC:   " + ParseHexUInt(hex).ToString(CultureInfo.InvariantCulture));
            Log("  FLOAT: " + HexToFloat(hex).ToString(CultureInfo.InvariantCulture));
            Log("  ASCII: " + HexToAscii(hex));
        }

        private static string ExtractOkHex(string reply)
        {
            string[] parts = (reply ?? string.Empty).Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[0].Equals("OK", StringComparison.OrdinalIgnoreCase)) return CleanHex(parts[1]);
            return string.Empty;
        }

        private static string CleanHex(string text)
        {
            string s = (text ?? string.Empty).Trim();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            return s.ToUpperInvariant();
        }

        private static bool IsEightHex(string value)
        {
            value = CleanHex(value);
            return value.Length == 8 && IsHexString(value);
        }

        private static bool IsHexString(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;

            foreach (char c in value)
            {
                bool isHex = (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f');
                if (!isHex) return false;
            }

            return true;
        }

        private static uint ParseHexUInt(string hex)
        {
            return uint.Parse(CleanHex(hex), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }

        private static float HexToFloat(string hex)
        {
            uint u = ParseHexUInt(hex);
            return UIntToFloat(u);
        }

        private static float UIntToFloat(uint value)
        {
            byte[] little = BitConverter.GetBytes(value);
            return BitConverter.ToSingle(little, 0);
        }

        private static string FloatToHex(float value)
        {
            byte[] little = BitConverter.GetBytes(value);
            uint u = BitConverter.ToUInt32(little, 0);
            return u.ToString("X8", CultureInfo.InvariantCulture);
        }

        private static string HexToAscii(string hex)
        {
            hex = CleanHex(hex);
            var sb = new StringBuilder();

            for (int i = 0; i + 1 < hex.Length; i += 2)
            {
                byte b = Convert.ToByte(hex.Substring(i, 2), 16);
                sb.Append(b >= 32 && b <= 126 ? (char)b : '.');
            }

            return sb.ToString();
        }

        private static string AsciiToHex(string ascii)
        {
            ascii = ascii ?? string.Empty;
            byte[] bytes = Encoding.ASCII.GetBytes(ascii);
            var sb = new StringBuilder();

            for (int i = 0; i < 4; i++)
            {
                byte b = i < bytes.Length ? bytes[i] : (byte)0;
                sb.Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }

            return sb.ToString();
        }


        internal void HandleException(string context, Exception ex)
        {
            string message = ex == null ? "Unknown error." : ex.Message;
            Log("FAILED: " + message);
            DebugWrite(context, ex == null ? message : ex.ToString());
        }

        internal void DebugWrite(string context, string details)
        {
            string entry = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + "] [" + context + "]" + Environment.NewLine + details + Environment.NewLine + Environment.NewLine;

            if (txtDebug != null && !txtDebug.IsDisposed)
            {
                if (txtDebug.InvokeRequired) txtDebug.BeginInvoke(new Action<string>(AppendDebugText), entry);
                else AppendDebugText(entry);
            }

            try
            {
                lock (debugFileLock)
                {
                    Directory.CreateDirectory(GetDebugLogFolder());
                    File.AppendAllText(GetDebugLogPath(), entry, new UTF8Encoding(false));
                }
            }
            catch
            {
                // Debug logging must never crash the application.
            }
        }

        private void AppendDebugText(string entry)
        {
            if (txtDebug != null && !txtDebug.IsDisposed) txtDebug.AppendText(entry);
        }

        private string GetDebugLogFolder()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mambo", "Logs");
        }

        private string GetDebugLogPath()
        {
            return Path.Combine(GetDebugLogFolder(), "Mambo-debug.log");
        }

        private void CopyDebugLog()
        {
            string text = txtDebug != null && !txtDebug.IsDisposed ? txtDebug.Text : (File.Exists(GetDebugLogPath()) ? File.ReadAllText(GetDebugLogPath()) : string.Empty);
            if (text.Length == 0) { Log("Debug log is empty."); return; }
            Clipboard.SetText(text);
            Log("Debug log copied.");
        }

        private void SaveDebugLogAs()
        {
            using (var dialog = new SaveFileDialog { Filter = "Log file (*.log)|*.log|Text file (*.txt)|*.txt|All files (*.*)|*.*", FileName = "Mambo-debug-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".log" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string text = txtDebug != null && !txtDebug.IsDisposed ? txtDebug.Text : (File.Exists(GetDebugLogPath()) ? File.ReadAllText(GetDebugLogPath()) : string.Empty);
                File.WriteAllText(dialog.FileName, text, new UTF8Encoding(false));
                Log("Debug log saved: " + dialog.FileName);
            }
        }

        private void OpenDebugLogFolder()
        {
            Directory.CreateDirectory(GetDebugLogFolder());
            Process.Start(new ProcessStartInfo { FileName = GetDebugLogFolder(), UseShellExecute = true });
        }

        private void ClearDebugLog()
        {
            if (txtDebug != null && !txtDebug.IsDisposed) txtDebug.Clear();
            try { if (File.Exists(GetDebugLogPath())) File.Delete(GetDebugLogPath()); } catch (Exception ex) { Log("Could not clear debug log: " + ex.Message); }
            Log("Debug log cleared.");
        }

        private void Log(string text)
        {
            if (txtLog == null) return;
            if (txtLog.InvokeRequired)
            {
                txtLog.Invoke(new Action<string>(Log), text);
                return;
            }

            txtLog.AppendText("[" + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "] " + text + Environment.NewLine);
        }

        private sealed class RemoteFileEntry
        {
            public string Name { get; set; }
            public string FullPath { get; set; }
            public bool IsDirectory { get; set; }
            public long Size { get; set; }
        }

        private sealed class SearchResultItem
        {
            public uint Address { get; set; }
            public uint Value { get; set; }
            public uint OldValue { get; set; }
            public bool HasOldValue { get; set; }
        }


        private sealed class WriteItem
        {
            public string Address { get; set; }
            public string Value { get; set; }
        }

        public sealed class CodeEntry
        {
            public string Id { get; set; }
            public string Folder { get; set; }
            public string Game { get; set; }
            public string Name { get; set; }
            public string Address { get; set; }
            public string OriginalValue { get; set; }
            public string Higher { get; set; }
            public string Lower { get; set; }
            public string Zero { get; set; }
            public string Notes { get; set; }
            public string Tracks { get; set; }
        }

        public sealed class CollectionFile
        {
            public List<string> Folders { get; set; }
            public List<CodeEntry> Codes { get; set; }
        }
    }
}
