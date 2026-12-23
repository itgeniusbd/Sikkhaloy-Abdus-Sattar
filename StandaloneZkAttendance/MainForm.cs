using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using StandaloneZkAttendance.Device;
using StandaloneZkAttendance.Models;
using StandaloneZkAttendance.Storage;
using StandaloneZkAttendance.Ui;

namespace StandaloneZkAttendance
{
    public class MainForm : Form
    {
        private readonly LocalStore _store = new LocalStore();
        private readonly ZkDeviceClient _client = new ZkDeviceClient();
        private List<PunchRecord> _punches = new List<PunchRecord>();
        private List<PunchRecord> _visiblePunches = new List<PunchRecord>();
        private ConnectionState _connectionState = ConnectionState.Disconnected;

        private TextBox _ipBox;
        private TextBox _portBox;
        private TextBox _commKeyBox;
        private TextBox _searchBox;
        private Button _todayFilterButton;
        private Button _allDatesFilterButton;
        private bool _todayOnly = true;
        private Button _connectButton;
        private Button _disconnectButton;
        private Button _todayButton;
        private Button _allButton;
        private Button _exportButton;
        private StatusPill _statusPill;
        private Label _deviceLabel;
        private Label _countLabel;
        private Label _emptyLabel;
        private Panel _errorBanner;
        private Label _errorLabel;
        private DataGridView _grid;
        private TableLayoutPanel _root;

        public MainForm()
        {
            Text = "হাজিরা — ZKTeco Attendance";
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(1320, 680);
            Size = new Size(1360, 760);
            Font = OfficeTheme.Body;
            BackColor = OfficeTheme.Paper;
            ForeColor = OfficeTheme.Ink;
            DoubleBuffered = true;
            KeyPreview = true;

            BuildUi();
            LoadSavedState();

            _client.LivePunch += OnLivePunch;
            _client.DeviceDisconnected += OnDeviceDisconnected;
            FormClosing += MainForm_FormClosing;
            Shown += MainForm_Shown;
        }

        private void BuildUi()
        {
            _root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 5,
                BackColor = OfficeTheme.Paper,
                Padding = new Padding(0)
            };
            _root.RowStyles.Clear();
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 88));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));

            _root.Controls.Add(BuildHeader(), 0, 0);
            _root.Controls.Add(BuildSettingsBar(), 0, 1);
            _root.Controls.Add(BuildWorkBar(), 0, 2);
            _root.Controls.Add(BuildGridHost(), 0, 3);
            _root.Controls.Add(BuildFooter(), 0, 4);
            Controls.Add(_root);
        }

        private Control BuildHeader()
        {
            var header = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = OfficeTheme.ForestDeep,
                Padding = new Padding(20, 12, 20, 12)
            };

            var title = new Label
            {
                AutoSize = true,
                Font = OfficeTheme.Title,
                ForeColor = OfficeTheme.HeaderInk,
                Text = "হাজিরা",
                Location = new Point(20, 16)
            };

            var subtitle = new Label
            {
                AutoSize = true,
                Font = OfficeTheme.Small,
                ForeColor = OfficeTheme.ForestTint,
                Text = "ZKTeco Attendance  ·  স্কুল অফিস",
                Location = new Point(108, 24)
            };

            _statusPill = new StatusPill
            {
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Width = 320
            };
            header.Resize += (sender, args) =>
            {
                _statusPill.Location = new Point(header.Width - _statusPill.Width - 20, 18);
            };

            header.Controls.Add(title);
            header.Controls.Add(subtitle);
            header.Controls.Add(_statusPill);
            return header;
        }

        private Control BuildSettingsBar()
        {
            var bar = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = OfficeTheme.Surface,
                Padding = new Padding(20, 12, 20, 12)
            };

            var flow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                WrapContents = false,
                BackColor = OfficeTheme.Surface
            };

            flow.Controls.Add(FieldGroup("Device IP / ডিভাইস IP", out _ipBox, 168, "192.168.0.201"));
            flow.Controls.Add(FieldGroup("Port / পোর্ট", out _portBox, 80, "4370"));
            flow.Controls.Add(FieldGroup("Comm Key / কম কী", out _commKeyBox, 110, "2015"));

            _connectButton = OfficeTheme.PrimaryButton("সংযোগ / Connect");
            _connectButton.Click += ConnectButton_Click;
            _disconnectButton = OfficeTheme.SecondaryButton("বিচ্ছিন্ন / Disconnect");
            _disconnectButton.Click += DisconnectButton_Click;
            _disconnectButton.Enabled = false;

            flow.Controls.Add(_connectButton);
            flow.Controls.Add(_disconnectButton);

            _deviceLabel = new Label
            {
                AutoSize = true,
                ForeColor = OfficeTheme.InkSoft,
                Font = OfficeTheme.Small,
                Margin = new Padding(16, 24, 0, 0),
                Text = ""
            };
            flow.Controls.Add(_deviceLabel);

            bar.Controls.Add(flow);
            return bar;
        }

        private Control BuildWorkBar()
        {
            var bar = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = OfficeTheme.Paper,
                Padding = new Padding(20, 10, 20, 8)
            };

            var flow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                WrapContents = false,
                BackColor = OfficeTheme.Paper
            };

            flow.Controls.Add(FieldGroup("খুঁজুন / Search", out _searchBox, 220, ""));
            _searchBox.TextChanged += SearchBox_TextChanged;

            var dateGroup = new Panel
            {
                Width = 318,
                Height = 56,
                Margin = new Padding(0, 0, 12, 0)
            };
            var dateCaption = OfficeTheme.Caption("তারিখ / Date");
            dateCaption.Location = new Point(0, 0);
            dateGroup.Controls.Add(dateCaption);
            _todayFilterButton = OfficeTheme.PrimaryButton("আজ / Today");
            _todayFilterButton.Margin = new Padding(0);
            _todayFilterButton.Location = new Point(0, 18);
            _todayFilterButton.Click += TodayFilterButton_Click;
            _allDatesFilterButton = OfficeTheme.SecondaryButton("সব তারিখ / All dates");
            _allDatesFilterButton.Margin = new Padding(0);
            _allDatesFilterButton.Location = new Point(126, 18);
            _allDatesFilterButton.Click += AllDatesFilterButton_Click;
            dateGroup.Controls.Add(_todayFilterButton);
            dateGroup.Controls.Add(_allDatesFilterButton);
            flow.Controls.Add(dateGroup);

            _todayButton = OfficeTheme.SecondaryButton("আজকের পাঞ্চ নামান / Download today");
            _todayButton.Click += TodayButton_Click;
            _todayButton.Enabled = false;
            _allButton = OfficeTheme.SecondaryButton("সব পাঞ্চ নামান / Download all");
            _allButton.Click += AllButton_Click;
            _allButton.Enabled = false;
            _exportButton = OfficeTheme.SecondaryButton("এক্সপোর্ট / Export");
            _exportButton.Click += ExportButton_Click;

            flow.Controls.Add(_todayButton);
            flow.Controls.Add(_allButton);
            flow.Controls.Add(_exportButton);
            bar.Controls.Add(flow);
            return bar;
        }

        private Control BuildGridHost()
        {
            var host = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(20, 0, 20, 8),
                BackColor = OfficeTheme.Paper
            };

            _errorBanner = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 44,
                BackColor = OfficeTheme.ErrorWash,
                Padding = new Padding(12, 6, 12, 6),
                Visible = false
            };
            _errorLabel = new Label
            {
                Dock = DockStyle.Fill,
                AutoSize = false,
                BackColor = OfficeTheme.ErrorWash,
                ForeColor = OfficeTheme.Error,
                Font = OfficeTheme.Body,
                TextAlign = ContentAlignment.MiddleLeft,
                UseMnemonic = false
            };
            _errorBanner.Controls.Add(_errorLabel);

            _grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false,
                BackgroundColor = OfficeTheme.Surface,
                BorderStyle = BorderStyle.None,
                RowHeadersVisible = false,
                EnableHeadersVisualStyles = false,
                GridColor = OfficeTheme.Line,
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
                ColumnHeadersHeight = 36,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                ScrollBars = ScrollBars.Vertical
            };
            _grid.RowTemplate.Height = 32;
            _grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = OfficeTheme.Forest,
                ForeColor = OfficeTheme.HeaderInk,
                Font = OfficeTheme.BodyBold,
                SelectionBackColor = OfficeTheme.Forest,
                SelectionForeColor = OfficeTheme.HeaderInk,
                Padding = new Padding(8, 0, 8, 0)
            };
            _grid.DefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = OfficeTheme.Surface,
                ForeColor = OfficeTheme.Ink,
                Font = OfficeTheme.Body,
                SelectionBackColor = OfficeTheme.Selection,
                SelectionForeColor = OfficeTheme.Ink,
                Padding = new Padding(8, 0, 8, 0)
            };
            _grid.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = OfficeTheme.RowAlt,
                ForeColor = OfficeTheme.Ink,
                SelectionBackColor = OfficeTheme.Selection,
                SelectionForeColor = OfficeTheme.Ink
            };

            _grid.Columns.Add("UserId", "User ID / আইডি");
            _grid.Columns.Add("UserName", "Name / নাম");
            _grid.Columns.Add("PunchTime", "Time / সময়");
            _grid.Columns.Add("Verify", "Verify / যাচাই");
            _grid.Columns.Add("InOut", "In/Out / প্রবেশ-প্রস্থান");
            _grid.Columns.Add("WorkCode", "Work Code / কোড");
            _grid.Columns.Add("Source", "Source / উৎস");

            _emptyLabel = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = OfficeTheme.InkSoft,
                Font = OfficeTheme.Body,
                BackColor = OfficeTheme.Surface,
                Visible = false
            };

            host.Controls.Add(_emptyLabel);
            host.Controls.Add(_grid);
            host.Controls.Add(_errorBanner);
            return host;
        }

        private Control BuildFooter()
        {
            var footer = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = OfficeTheme.Surface,
                Padding = new Padding(0)
            };
            _countLabel = new Label
            {
                AutoSize = false,
                BackColor = OfficeTheme.Surface,
                ForeColor = OfficeTheme.InkSoft,
                Font = OfficeTheme.Small,
                TextAlign = ContentAlignment.MiddleLeft,
                UseMnemonic = false,
                Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
                Location = new Point(20, 10),
                Size = new Size(1160, 22),
                Text = "পাঞ্চ এই পিসিতে সেভ থাকে। অ্যাপ বন্ধ করে খুললেও তালিকা থাকবে।"
            };
            footer.Controls.Add(_countLabel);
            footer.Resize += (sender, args) =>
            {
                _countLabel.Width = Math.Max(200, footer.ClientSize.Width - 40);
            };
            return footer;
        }

        private static Panel FieldGroup(string caption, out TextBox box, int width, string value)
        {
            var captionWidth = TextRenderer.MeasureText(caption, OfficeTheme.Small).Width;
            var group = new Panel
            {
                Width = Math.Max(width, captionWidth) + 12,
                Height = 56,
                Margin = new Padding(0, 0, 12, 0)
            };
            var label = OfficeTheme.Caption(caption);
            label.Location = new Point(0, 0);
            box = OfficeTheme.Field(width);
            box.Text = value;
            box.Location = new Point(0, 20);
            group.Controls.Add(label);
            group.Controls.Add(box);
            return group;
        }

        private void MainForm_Shown(object sender, EventArgs e)
        {
            ZkSdkBootstrap.EnsureInstalled(this);
            if (!ZkSdkBootstrap.IsSdkInstalled())
            {
                SetConnectionState(ConnectionState.Error, "SDK নেই / SDK missing");
                ShowError("ZKTeco SDK ইনস্টল হয়নি। Administrator অনুমতি দিয়ে SDK ইনস্টল করুন, তারপর সংযোগ করুন।");
            }
        }

        private void LoadSavedState()
        {
            var settings = _store.LoadSettings();
            _ipBox.Text = settings.DeviceIp;
            _portBox.Text = settings.Port.ToString();
            _commKeyBox.Text = settings.CommKey.ToString();
            _punches = _store.LoadPunches();
            SetConnectionState(ConnectionState.Disconnected, "সংযোগ হয়নি / Not connected");
            UpdateDateFilterButtons();
            BindGrid();
            if (_punches.Count > 0)
                SetCountText("আগের সেভ করা পাঞ্চ: " + _punches.Count + " টি। সংযোগ করে নতুন পাঞ্চ নামান। দেখানো হচ্ছে " + _visiblePunches.Count + " টি।");
        }

        private void ConnectButton_Click(object sender, EventArgs e)
        {
            DeviceSettings settings;
            if (!TryReadSettings(out settings))
                return;

            _store.SaveSettings(settings);
            ClearError();
            SetBusy(true, ConnectionState.Connecting, "সংযোগ হচ্ছে / Connecting…");
            try
            {
                if (!ZkSdkBootstrap.IsSdkInstalled())
                    ZkSdkBootstrap.EnsureInstalled(this);

                var result = _client.Connect(settings.DeviceIp, settings.Port, settings.CommKey);
                if (!result.Success)
                {
                    SetConnectedUi(false);
                    SetConnectionState(ConnectionState.Error, "সংযোগ হয়নি / Connection failed");
                    ShowError(result.Message);
                    return;
                }

                _deviceLabel.Text = FormatDeviceInfo(result);
                SetConnectedUi(true);
                SetConnectionState(ConnectionState.Connected, "সংযুক্ত / Connected");
                DownloadAndStore(DateTime.Today, DateTime.Today.AddDays(1), "আজকের পাঞ্চ নামানো হয়েছে");
            }
            finally
            {
                SetBusy(false, _connectionState, null);
            }
        }

        private void DisconnectButton_Click(object sender, EventArgs e)
        {
            _client.Disconnect();
            SetConnectedUi(false);
            _deviceLabel.Text = "";
            ClearError();
            SetConnectionState(ConnectionState.Disconnected, "সংযোগ বিচ্ছিন্ন / Disconnected");
        }

        private void TodayButton_Click(object sender, EventArgs e)
        {
            DownloadAndStore(DateTime.Today, DateTime.Today.AddDays(1), "আজকের পাঞ্চ নামানো হয়েছে");
        }

        private void AllButton_Click(object sender, EventArgs e)
        {
            DownloadAndStore(null, null, "ডিভাইসের সব পাঞ্চ নামানো হয়েছে");
        }

        private void SearchBox_TextChanged(object sender, EventArgs e)
        {
            BindGrid();
        }

        private void TodayFilterButton_Click(object sender, EventArgs e)
        {
            _todayOnly = true;
            UpdateDateFilterButtons();
            BindGrid();
        }

        private void AllDatesFilterButton_Click(object sender, EventArgs e)
        {
            _todayOnly = false;
            UpdateDateFilterButtons();
            BindGrid();
        }

        private void UpdateDateFilterButtons()
        {
            if (_todayOnly)
            {
                StyleFilterButton(_todayFilterButton, true);
                StyleFilterButton(_allDatesFilterButton, false);
            }
            else
            {
                StyleFilterButton(_allDatesFilterButton, true);
                StyleFilterButton(_todayFilterButton, false);
            }
        }

        private static void StyleFilterButton(Button button, bool selected)
        {
            button.UseVisualStyleBackColor = false;
            button.FlatStyle = FlatStyle.Flat;
            if (selected)
            {
                button.BackColor = OfficeTheme.Forest;
                button.ForeColor = OfficeTheme.HeaderInk;
                button.FlatAppearance.BorderSize = 0;
            }
            else
            {
                button.BackColor = OfficeTheme.Surface;
                button.ForeColor = OfficeTheme.Ink;
                button.FlatAppearance.BorderSize = 1;
                button.FlatAppearance.BorderColor = OfficeTheme.Line;
            }
            button.Invalidate();
        }

        private void ExportButton_Click(object sender, EventArgs e)
        {
            if (_visiblePunches.Count == 0)
            {
                ShowError("এক্সপোর্ট করার মতো পাঞ্চ নেই। আগে পাঞ্চ নামান বা তারিখের ফিল্টার বদলান।");
                return;
            }

            using (var dialog = new SaveFileDialog())
            {
                dialog.Filter = "CSV (*.csv)|*.csv";
                dialog.FileName = "hajira-" + DateTime.Today.ToString("yyyy-MM-dd") + ".csv";
                dialog.Title = "পাঞ্চ এক্সপোর্ট / Export punches";
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;

                try
                {
                    PunchExport.WriteCsv(dialog.FileName, _visiblePunches);
                    ClearError();
                    SetCountText("এক্সপোর্ট হয়েছে: " + dialog.FileName);
                }
                catch (Exception ex)
                {
                    ShowError("এক্সপোর্ট হয়নি। ফাইলটি অন্য প্রোগ্রামে খোলা থাকলে বন্ধ করে আবার চেষ্টা করুন। " + ex.Message);
                }
            }
        }

        private void DownloadAndStore(DateTime? fromInclusive, DateTime? toExclusive, string successPrefix)
        {
            if (!_client.IsConnected)
            {
                ShowError("আগে ডিভাইসে সংযোগ করুন। তারপর পাঞ্চ নামান।");
                return;
            }

            SetBusy(true, _connectionState, null);
            try
            {
                string error;
                var downloaded = _client.DownloadLogs(fromInclusive, toExclusive, out error);
                if (!string.IsNullOrEmpty(error))
                {
                    SetConnectionState(ConnectionState.Error, "পাঞ্চ নামানো যায়নি / Download failed");
                    ShowError(error);
                    return;
                }

                _punches = _store.MergeAndSave(downloaded);
                ClearError();
                if (_client.IsConnected)
                    SetConnectionState(ConnectionState.Connected, "সংযুক্ত / Connected");
                BindGrid();
                SetCountText(successPrefix + "। নতুন/মোট: " + downloaded.Count + " / " + _punches.Count +
                    "  ·  দেখানো হচ্ছে " + _visiblePunches.Count + " টি");
            }
            finally
            {
                SetBusy(false, _connectionState, null);
            }
        }

        private void OnLivePunch(PunchRecord punch)
        {
            if (IsDisposed)
                return;

            if (InvokeRequired)
            {
                BeginInvoke(new Action<PunchRecord>(OnLivePunch), punch);
                return;
            }

            _punches = _store.MergeAndSave(new[] { punch });
            BindGrid();
            SetCountText("লাইভ পাঞ্চ: User " + punch.UserId + "  " + punch.PunchTime +
                "  ·  দেখানো হচ্ছে " + _visiblePunches.Count + " টি");
        }

        private void OnDeviceDisconnected()
        {
            if (IsDisposed)
                return;

            if (InvokeRequired)
            {
                BeginInvoke(new Action(OnDeviceDisconnected));
                return;
            }

            SetConnectedUi(false);
            SetConnectionState(ConnectionState.Error, "সংযোগ কেটে গেছে / Device disconnected");
            ShowError("ডিভাইসের সংযোগ কেটে গেছে। কেবল, IP এবং একই LAN কিনা দেখে আবার সংযোগ করুন।");
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            DeviceSettings settings;
            if (TryReadSettings(out settings, false))
                _store.SaveSettings(settings);

            _client.LivePunch -= OnLivePunch;
            _client.DeviceDisconnected -= OnDeviceDisconnected;
            _client.Dispose();
        }

        private void BindGrid()
        {
            var query = (_searchBox.Text ?? "").Trim();
            IEnumerable<PunchRecord> rows = _punches;
            if (_todayOnly)
                rows = rows.Where(p => p.PunchDateTime.Date == DateTime.Today);
            if (query.Length > 0)
            {
                rows = rows.Where(p =>
                    Contains(p.UserId, query) ||
                    Contains(p.UserName, query) ||
                    Contains(p.PunchTime, query) ||
                    Contains(p.VerifyLabel, query) ||
                    Contains(p.InOutLabel, query));
            }

            _visiblePunches = rows.ToList();
            _grid.Rows.Clear();
            foreach (var punch in _visiblePunches)
            {
                _grid.Rows.Add(
                    punch.UserId,
                    punch.UserName,
                    punch.PunchTime,
                    punch.VerifyLabel,
                    punch.InOutLabel,
                    punch.WorkCode,
                    punch.Source);
            }

            var empty = _visiblePunches.Count == 0;
            _emptyLabel.Visible = empty;
            _grid.Visible = !empty;
            if (empty)
            {
                var hasError = !string.IsNullOrEmpty(_errorLabel.Text);
                if (hasError && _punches.Count == 0)
                {
                    _errorBanner.Visible = false;
                    _emptyLabel.ForeColor = OfficeTheme.Error;
                    _emptyLabel.Text = _errorLabel.Text;
                }
                else
                {
                    _errorBanner.Visible = hasError;
                    _emptyLabel.ForeColor = OfficeTheme.InkSoft;
                    if (_punches.Count == 0)
                        _emptyLabel.Text = "এখনো কোনো পাঞ্চ নেই।\nডিভাইসে সংযোগ করুন, তারপর আজকের পাঞ্চ নামান।";
                    else if (query.Length > 0)
                        _emptyLabel.Text = "এই খোঁজে কোনো পাঞ্চ মেলেনি।\nনাম, User ID বা সময় বদলে আবার খুঁজুন।";
                    else
                        _emptyLabel.Text = "আজকের কোনো পাঞ্চ নেই।\nসব তারিখ দেখতে ফিল্টার বদলান, অথবা ডিভাইস থেকে পাঞ্চ নামান।";
                }
            }
            else if (!string.IsNullOrEmpty(_errorLabel.Text))
            {
                _errorBanner.Visible = true;
            }

            _exportButton.Enabled = _visiblePunches.Count > 0;
            SetCountText("দেখানো হচ্ছে " + _visiblePunches.Count + " টি  ·  মোট সেভ " + _punches.Count +
                " টি  ·  পাঞ্চ এই পিসিতে থাকে");
        }

        private void SetCountText(string text)
        {
            _countLabel.Text = text ?? "";
            _countLabel.Refresh();
        }

        private bool TryReadSettings(out DeviceSettings settings, bool showErrors = true)
        {
            settings = DeviceSettings.CreateDefault();
            settings.DeviceIp = (_ipBox.Text ?? "").Trim();

            int port;
            if (!int.TryParse((_portBox.Text ?? "").Trim(), out port) || port <= 0 || port > 65535)
            {
                if (showErrors)
                    ShowError("Port 1 থেকে 65535 এর মধ্যে একটি সংখ্যা দিন।");
                return false;
            }

            int commKey;
            if (!int.TryParse((_commKeyBox.Text ?? "").Trim(), out commKey) || commKey < 0 || commKey > 999999)
            {
                if (showErrors)
                    ShowError("Comm Key 0 থেকে 999999 এর মধ্যে একটি সংখ্যা দিন।");
                return false;
            }

            if (string.IsNullOrWhiteSpace(settings.DeviceIp))
            {
                if (showErrors)
                    ShowError("Device IP দিন। ডিফল্ট ঠিকানা 192.168.0.201।");
                return false;
            }

            settings.Port = port;
            settings.CommKey = commKey;
            return true;
        }

        private void SetConnectedUi(bool connected)
        {
            _connectButton.Enabled = !connected;
            _disconnectButton.Enabled = connected;
            _todayButton.Enabled = connected;
            _allButton.Enabled = connected;
            _ipBox.Enabled = !connected;
            _portBox.Enabled = !connected;
            _commKeyBox.Enabled = !connected;
            AcceptButton = connected ? _todayButton : _connectButton;
        }

        private void SetConnectionState(ConnectionState state, string caption)
        {
            _connectionState = state;
            _statusPill.SetState(state, caption);
        }

        private void SetBusy(bool busy, ConnectionState state, string caption)
        {
            UseWaitCursor = busy;
            _connectButton.Enabled = !busy && !_client.IsConnected;
            _disconnectButton.Enabled = !busy && _client.IsConnected;
            _todayButton.Enabled = !busy && _client.IsConnected;
            _allButton.Enabled = !busy && _client.IsConnected;
            if (caption != null)
                SetConnectionState(state, caption);
        }

        private void ShowError(string message)
        {
            _errorLabel.Text = message ?? "";
            _errorLabel.Visible = true;
            if (_visiblePunches.Count == 0 && _punches.Count == 0)
            {
                _errorBanner.Visible = false;
                _emptyLabel.Visible = true;
                _emptyLabel.ForeColor = OfficeTheme.Error;
                _emptyLabel.Text = message ?? "";
                _grid.Visible = false;
            }
            else
            {
                _errorBanner.Visible = true;
                _errorBanner.BringToFront();
                _errorLabel.Refresh();
                if (_visiblePunches.Count == 0)
                    BindGrid();
            }
            if (!_client.IsConnected &&
                _connectionState != ConnectionState.Connecting &&
                _connectionState != ConnectionState.Error)
                SetConnectionState(ConnectionState.Error, "ত্রুটি / Error");
        }

        private void ClearError()
        {
            _errorLabel.Text = "";
            _errorBanner.Visible = false;
            if (_emptyLabel != null)
                _emptyLabel.ForeColor = OfficeTheme.InkSoft;
            BindGrid();
        }

        private static string FormatDeviceInfo(DeviceConnectResult result)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(result.SerialNumber))
                parts.Add("SN " + result.SerialNumber);
            if (!string.IsNullOrWhiteSpace(result.DeviceModel))
                parts.Add(result.DeviceModel);
            if (!string.IsNullOrWhiteSpace(result.FirmwareVersion))
                parts.Add(result.FirmwareVersion);
            return string.Join("  ·  ", parts);
        }

        private static bool Contains(string value, string query)
        {
            return !string.IsNullOrEmpty(value) &&
                   value.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
