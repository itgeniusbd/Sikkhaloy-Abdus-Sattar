using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using StandaloneZkAttendance.Device;
using StandaloneZkAttendance.Models;
using StandaloneZkAttendance.Storage;

namespace StandaloneZkAttendance
{
    public class MainForm : Form
    {
        private readonly LocalStore _store = new LocalStore();
        private readonly ZkDeviceClient _client = new ZkDeviceClient();
        private List<PunchRecord> _punches = new List<PunchRecord>();

        private TextBox _ipBox;
        private TextBox _portBox;
        private TextBox _commKeyBox;
        private TextBox _searchBox;
        private Button _connectButton;
        private Button _disconnectButton;
        private Button _todayButton;
        private Button _allButton;
        private Label _statusLabel;
        private Label _deviceLabel;
        private DataGridView _grid;

        public MainForm()
        {
            Text = "হাজিরা — ZKTeco Attendance";
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(980, 620);
            Size = new Size(1100, 700);
            Font = new Font("Nirmala UI", 10F);
            BackColor = Color.FromArgb(238, 245, 249);

            BuildUi();
            LoadSavedState();

            _client.LivePunch += OnLivePunch;
            _client.DeviceDisconnected += OnDeviceDisconnected;
            FormClosing += MainForm_FormClosing;
            Shown += MainForm_Shown;
        }

        private void BuildUi()
        {
            var header = new Panel
            {
                Dock = DockStyle.Top,
                Height = 168,
                Padding = new Padding(16, 12, 16, 8),
                BackColor = Color.White
            };

            var title = new Label
            {
                AutoSize = true,
                Font = new Font("Nirmala UI", 16F, FontStyle.Bold),
                Text = "হাজিরা  ·  ZKTeco Attendance",
                Location = new Point(16, 10)
            };

            var hint = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(70, 70, 70),
                Text = "একই LAN-এর Windows পিসি থেকে ডিভাইসে সংযোগ করুন। কোনো ওয়েব লগইন লাগে না।",
                Location = new Point(18, 44)
            };

            var ipLabel = MakeLabel("Device IP", 18, 78);
            _ipBox = MakeTextBox(18, 100, 160, "192.168.0.201");

            var portLabel = MakeLabel("Port", 190, 78);
            _portBox = MakeTextBox(190, 100, 80, "4370");

            var commLabel = MakeLabel("Comm Key", 282, 78);
            _commKeyBox = MakeTextBox(282, 100, 90, "2015");

            _connectButton = MakeButton("সংযোগ / Connect", 390, 96, 150, Color.FromArgb(25, 118, 210));
            _connectButton.Click += ConnectButton_Click;

            _disconnectButton = MakeButton("বিচ্ছিন্ন / Disconnect", 548, 96, 170, Color.FromArgb(90, 90, 90));
            _disconnectButton.Click += DisconnectButton_Click;
            _disconnectButton.Enabled = false;

            _todayButton = MakeButton("আজকের পাঞ্চ", 726, 96, 130, Color.FromArgb(46, 125, 50));
            _todayButton.Click += TodayButton_Click;
            _todayButton.Enabled = false;

            _allButton = MakeButton("সব পাঞ্চ", 864, 96, 110, Color.FromArgb(0, 121, 107));
            _allButton.Click += AllButton_Click;
            _allButton.Enabled = false;

            _statusLabel = new Label
            {
                AutoSize = false,
                Location = new Point(18, 136),
                Size = new Size(700, 22),
                Text = "সংযোগ হয়নি / Not connected"
            };

            _deviceLabel = new Label
            {
                AutoSize = false,
                Location = new Point(720, 136),
                Size = new Size(340, 22),
                TextAlign = ContentAlignment.MiddleRight,
                Text = ""
            };

            header.Controls.Add(title);
            header.Controls.Add(hint);
            header.Controls.Add(ipLabel);
            header.Controls.Add(_ipBox);
            header.Controls.Add(portLabel);
            header.Controls.Add(_portBox);
            header.Controls.Add(commLabel);
            header.Controls.Add(_commKeyBox);
            header.Controls.Add(_connectButton);
            header.Controls.Add(_disconnectButton);
            header.Controls.Add(_todayButton);
            header.Controls.Add(_allButton);
            header.Controls.Add(_statusLabel);
            header.Controls.Add(_deviceLabel);

            var filterBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 44,
                Padding = new Padding(16, 8, 16, 8)
            };

            var searchLabel = MakeLabel("খুঁজুন / Search", 18, 12);
            _searchBox = MakeTextBox(130, 8, 220, "");
            _searchBox.TextChanged += SearchBox_TextChanged;

            var saveHint = new Label
            {
                AutoSize = true,
                Location = new Point(370, 12),
                ForeColor = Color.FromArgb(70, 70, 70),
                Text = "পাঞ্চ এই পিসিতে সেভ থাকে। অ্যাপ বন্ধ করে খুললেও তালিকা থাকবে।"
            };

            filterBar.Controls.Add(searchLabel);
            filterBar.Controls.Add(_searchBox);
            filterBar.Controls.Add(saveHint);

            _grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.None,
                RowHeadersVisible = false
            };
            _grid.Columns.Add("UserId", "User ID");
            _grid.Columns.Add("UserName", "Name / নাম");
            _grid.Columns.Add("PunchTime", "Time / সময়");
            _grid.Columns.Add("Verify", "Verify");
            _grid.Columns.Add("InOut", "In/Out");
            _grid.Columns.Add("WorkCode", "Work Code");
            _grid.Columns.Add("Source", "Source");

            Controls.Add(_grid);
            Controls.Add(filterBar);
            Controls.Add(header);
        }

        private void MainForm_Shown(object sender, EventArgs e)
        {
            ZkSdkBootstrap.EnsureInstalled(this);
        }

        private void LoadSavedState()
        {
            var settings = _store.LoadSettings();
            _ipBox.Text = settings.DeviceIp;
            _portBox.Text = settings.Port.ToString();
            _commKeyBox.Text = settings.CommKey.ToString();
            _punches = _store.LoadPunches();
            BindGrid();
            if (_punches.Count > 0)
                _statusLabel.Text = "আগের সেভ করা পাঞ্চ: " + _punches.Count + " টি। সংযোগ করে নতুন পাঞ্চ নামান।";
        }

        private void ConnectButton_Click(object sender, EventArgs e)
        {
            DeviceSettings settings;
            if (!TryReadSettings(out settings))
                return;

            _store.SaveSettings(settings);
            UseWaitCursor = true;
            _connectButton.Enabled = false;
            try
            {
                if (!ZkSdkBootstrap.IsSdkInstalled())
                    ZkSdkBootstrap.EnsureInstalled(this);

                var result = _client.Connect(settings.DeviceIp, settings.Port, settings.CommKey);
                _statusLabel.Text = result.Message;
                if (!result.Success)
                {
                    SetConnectedUi(false);
                    MessageBox.Show(this, result.Message, "Connect", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                _deviceLabel.Text = FormatDeviceInfo(result);
                SetConnectedUi(true);
                DownloadAndStore(DateTime.Today, DateTime.Today.AddDays(1), "আজকের পাঞ্চ নামানো হয়েছে");
            }
            finally
            {
                UseWaitCursor = false;
                _connectButton.Enabled = !_client.IsConnected;
            }
        }

        private void DisconnectButton_Click(object sender, EventArgs e)
        {
            _client.Disconnect();
            SetConnectedUi(false);
            _deviceLabel.Text = "";
            _statusLabel.Text = "সংযোগ বিচ্ছিন্ন / Disconnected";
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

        private void DownloadAndStore(DateTime? fromInclusive, DateTime? toExclusive, string successPrefix)
        {
            if (!_client.IsConnected)
            {
                MessageBox.Show(this, "আগে ডিভাইসে সংযোগ করুন।", "Download", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            UseWaitCursor = true;
            try
            {
                string error;
                var downloaded = _client.DownloadLogs(fromInclusive, toExclusive, out error);
                if (!string.IsNullOrEmpty(error))
                {
                    _statusLabel.Text = error;
                    MessageBox.Show(this, error, "Download", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                _punches = _store.MergeAndSave(downloaded);
                BindGrid();
                _statusLabel.Text = successPrefix + "। নতুন/মোট: " + downloaded.Count + " / " + _punches.Count;
            }
            finally
            {
                UseWaitCursor = false;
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
            _statusLabel.Text = "লাইভ পাঞ্চ: User " + punch.UserId + "  " + punch.PunchTime;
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
            _statusLabel.Text = "ডিভাইসের সংযোগ কেটে গেছে / Device disconnected";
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
            if (query.Length > 0)
            {
                rows = _punches.Where(p =>
                    Contains(p.UserId, query) ||
                    Contains(p.UserName, query) ||
                    Contains(p.PunchTime, query) ||
                    Contains(p.VerifyLabel, query) ||
                    Contains(p.InOutLabel, query));
            }

            _grid.Rows.Clear();
            foreach (var punch in rows)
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
        }

        private bool TryReadSettings(out DeviceSettings settings, bool showErrors = true)
        {
            settings = DeviceSettings.CreateDefault();
            settings.DeviceIp = (_ipBox.Text ?? "").Trim();

            int port;
            if (!int.TryParse((_portBox.Text ?? "").Trim(), out port) || port <= 0 || port > 65535)
            {
                if (showErrors)
                    MessageBox.Show(this, "Port 1 থেকে 65535 এর মধ্যে একটি সংখ্যা দিন।", "Port", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            int commKey;
            if (!int.TryParse((_commKeyBox.Text ?? "").Trim(), out commKey) || commKey < 0 || commKey > 999999)
            {
                if (showErrors)
                    MessageBox.Show(this, "Comm Key 0 থেকে 999999 এর মধ্যে একটি সংখ্যা দিন।", "Comm Key", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            if (string.IsNullOrWhiteSpace(settings.DeviceIp))
            {
                if (showErrors)
                    MessageBox.Show(this, "Device IP দিন।", "Device IP", MessageBoxButtons.OK, MessageBoxIcon.Warning);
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

        private static Label MakeLabel(string text, int x, int y)
        {
            return new Label
            {
                AutoSize = true,
                Text = text,
                Location = new Point(x, y)
            };
        }

        private static TextBox MakeTextBox(int x, int y, int width, string text)
        {
            return new TextBox
            {
                Location = new Point(x, y),
                Width = width,
                Text = text
            };
        }

        private static Button MakeButton(string text, int x, int y, int width, Color backColor)
        {
            return new Button
            {
                Text = text,
                Location = new Point(x, y),
                Width = width,
                Height = 32,
                BackColor = backColor,
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat
            };
        }
    }
}