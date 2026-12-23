using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RdsShadow
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--prepare-storage")
            {
                try { AppPaths.SecureFolder(AppPaths.SharedFolder); }
                catch { Environment.ExitCode = 1; }
                return;
            }
            L.Initialize();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // One window per folder in this desktop session; the shared store serializes writes.
            string key;
            using (var hash = SHA256.Create())
                key = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(AppDomain.CurrentDomain.BaseDirectory.ToUpperInvariant()))).Replace("-", "");
            bool created;
            using (var mutex = new Mutex(true, @"Local\RdsShadow-" + key, out created))
            {
                if (!created) { MessageBox.Show(L.T("Программа из этой папки уже открыта в вашей сессии."), L.T("RDS — пользователи")); return; }
                try
                {
                    string path = AppPaths.SettingsFile();
                    Application.Run(new MainForm(Settings.Load(path), path));
                }
                catch (Exception ex) { MessageBox.Show(ex.Message, L.T("Не удалось запустить RDS — пользователи"), MessageBoxButtons.OK, MessageBoxIcon.Error); }
                finally { mutex.ReleaseMutex(); }
            }
        }
    }

    internal static class Ui
    {
        public static DataGridView Grid()
        {
            return new SmoothGrid {
                Dock = DockStyle.Fill, BackgroundColor = SystemColors.Window, BorderStyle = BorderStyle.None,
                AutoGenerateColumns = false, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false, RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                RowTemplate = { Height = 30 }, ColumnHeadersHeight = 34, ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText
            };
        }
        public static void Column(DataGridView g, string title, string property, int weight, bool readOnly = true)
        {
            g.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = title, DataPropertyName = property,
                Name = property, FillWeight = weight, ReadOnly = readOnly, SortMode = DataGridViewColumnSortMode.Automatic });
        }
        public static void AccountStyle(DataGridViewRow row, bool? disabled, bool inactive = false)
        {
            Color color = disabled == true && !SystemInformation.HighContrast
                ? (SystemColors.Window.GetBrightness() > 0.5f ? Color.FromArgb(145, 86, 93) : Color.FromArgb(205, 151, 158))
                : inactive ? SystemColors.GrayText : SystemColors.WindowText;
            foreach (DataGridViewCell cell in row.Cells)
            {
                // Cell style also overrides the editable Name column's foreground.
                cell.Style.ForeColor = color;
                cell.Style.SelectionForeColor = SystemColors.HighlightText;
                cell.ToolTipText = disabled == true ? L.T("Учётная запись отключена") : disabled == false ? L.T("Учётная запись включена") : L.T("Статус учётной записи не получен");
            }
        }
        public static Color SessionBackground(bool own, bool shadow)
        {
            if (SystemInformation.HighContrast || (!own && !shadow)) return Color.Empty;
            Color background = SystemColors.Window, shade = shadow ? Color.FromArgb(180, 75, 85) : SystemColors.GrayText;
            return Color.FromArgb((background.R * 82 + shade.R * 18) / 100,
                (background.G * 82 + shade.G * 18) / 100, (background.B * 82 + shade.B * 18) / 100);
        }
        public static long DurationMinutes(object value)
        {
            string[] parts = Convert.ToString(value).TrimStart('~').Split(':'); long hours, minutes;
            return parts.Length == 2 && long.TryParse(parts[0], out hours) && long.TryParse(parts[1], out minutes) ? hours * 60 + minutes : -1;
        }
        public static Button Button(string text, EventHandler click)
        {
            var b = new Button { Text = text, UseVisualStyleBackColor = true, AutoSize = true, Height = 32, Padding = new Padding(6, 2, 6, 2), Margin = new Padding(5) };
            b.Click += click; return b;
        }
    }

    internal sealed class SortedRows<T> : BindingList<T>
    {
        private PropertyDescriptor property;
        private ListSortDirection direction;
        public SortedRows(List<T> values) : base(values) { }
        protected override bool SupportsSortingCore => true;
        protected override bool IsSortedCore => property != null;
        protected override PropertyDescriptor SortPropertyCore => property;
        protected override ListSortDirection SortDirectionCore => direction;
        protected override void ApplySortCore(PropertyDescriptor column, ListSortDirection order)
        {
            var values = (List<T>)Items;
            var sorted = order == ListSortDirection.Ascending
                ? values.OrderBy(v => Convert.ToString(column.GetValue(v)), StringComparer.CurrentCultureIgnoreCase).ToList()
                : values.OrderByDescending(v => Convert.ToString(column.GetValue(v)), StringComparer.CurrentCultureIgnoreCase).ToList();
            values.Clear(); values.AddRange(sorted); property = column; direction = order; ResetBindings();
        }
    }

    internal sealed class MainForm : SystemForm
    {
        private Settings settings;
        private readonly string path;
        private readonly DataGridView grid = Ui.Grid();
        private readonly TextBox search = new TextBox { Width = 260, Margin = new Padding(8, 10, 8, 4) };
        private readonly FooterStatus status = new FooterStatus();
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 15000 };
        private ShadowSnapshot shadows = new ShadowSnapshot(L.T("Статус shadow ещё не прочитан"));
        private string pendingAddedSid;
        private readonly StatusTracker tracker = new StatusTracker();
        private List<Session> sessions = new List<Session>();
        private bool refreshing, connecting, valid, checkingUpdates, readingAccounts;
        private DateTime accountCheck = DateTime.MinValue;
        private string accountSet = "";
        private Dictionary<string, bool?> accountStates = new Dictionary<string, bool?>();
        private DateTime lastUpdateCheck = DateTime.MinValue;
        private readonly CancellationTokenSource closing = new CancellationTokenSource();

        public MainForm(Settings value, string file) : this(value, file, true) { }
        public MainForm(Settings value, string file, bool live)
        {
            settings = value; path = file; timer.Interval = settings.PollSeconds * 1000;
            Text = "RDS Shadow · " + Environment.MachineName;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(1080, 620); MinimumSize = new Size(850, 420);
            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6), WrapContents = true };
            toolbar.Controls.Add(new Label { Text = L.T("Поиск:"), AutoSize = true, Margin = new Padding(5, 11, 0, 0) });
            toolbar.Controls.Add(SearchField.Wrap(search));
            toolbar.Controls.Add(Ui.Button(L.T("Подключиться"), async (s, e) => await Connect()));
            toolbar.Controls.Add(Ui.Button(L.T("Обновить"), async (s, e) => { await RefreshSessions(); await RefreshAccountStates(true); }));
            toolbar.Controls.Add(Ui.Button(L.T("Свойства"), async (s, e) => await EditSettings()));
            var announce = new ContextMenuStrip();
            announce.Items.Add(L.T("Всем именованным пользователям"), null, async (s, e) => await ComposeMessage(null, false));
            announce.Items.Add(L.T("Всем пользователям сервера"), null, async (s, e) => await ComposeMessage(null, true));
            var announceButton = Ui.Button(L.T("Оповещение ▾"), (s, e) => { var button = (Control)s; announce.Show(button, new Point(0, button.Height)); });
            toolbar.Controls.Add(announceButton);
            Disposed += (s, e) => announce.Dispose();
            Ui.Column(grid, L.T("Имя сотрудника"), "Name", 180);
            Ui.Column(grid, L.T("Учётная запись"), "Account", 175);
            Ui.Column(grid, L.T("Статус"), "State", 130);
            Ui.Column(grid, L.T("Время чч:мм"), "Duration", 90);
            Ui.Column(grid, L.T("ID сессии"), "Id", 65);
            Ui.Column(grid, L.T("Сеанс"), "Station", 100);
            grid.Columns["Id"].DefaultCellStyle.NullValue = "—";
            grid.SortCompare += (s, e) => {
                if (e.Column.Name == "Id") e.SortResult = Convert.ToInt32(e.CellValue1).CompareTo(Convert.ToInt32(e.CellValue2));
                else if (e.Column.Name == "Duration") e.SortResult = Ui.DurationMinutes(e.CellValue1).CompareTo(Ui.DurationMinutes(e.CellValue2));
                else e.SortResult = StringComparer.CurrentCultureIgnoreCase.Compare(Convert.ToString(e.CellValue1), Convert.ToString(e.CellValue2));
                if (e.SortResult == 0) e.SortResult = StringComparer.Ordinal.Compare(grid.Rows[e.RowIndex1].Cells[0].Tag as string, grid.Rows[e.RowIndex2].Cells[0].Tag as string);
                e.Handled = true;
            };
            grid.ReadOnly = true;
            Controls.Add(grid); Controls.Add(status); Controls.Add(toolbar);
            search.TextChanged += (s, e) => Render();
            grid.CellMouseDoubleClick += async (s, e) => { if (e.RowIndex >= 0 && e.Button == MouseButtons.Left) await Connect(); };
            var menu = new ContextMenuStrip();
            foreach (var action in new[] { SessionAction.Control, SessionAction.View, SessionAction.Disconnect, SessionAction.Logoff, SessionAction.Takeover })
            {
                if (action == SessionAction.Disconnect || action == SessionAction.Takeover) menu.Items.Add(new ToolStripSeparator());
                var item = new ToolStripMenuItem(ActionLabel(action)) { Tag = action };
                item.Click += async (s, e) => await Perform(action);
                menu.Items.Add(item);
            }
            menu.Items.Add(new ToolStripSeparator());
            var messageItem = new ToolStripMenuItem(L.T("Сообщение"));
            messageItem.Click += async (s, e) => await ComposeMessage(grid.CurrentRow?.Tag as Session, false);
            menu.Items.Add(messageItem);
            grid.ContextMenuStrip = menu;
            grid.CellMouseDown += (s, e) => {
                if (e.Button != MouseButtons.Right) return;
                if (e.RowIndex < 0) { grid.ClearSelection(); grid.CurrentCell = null; return; }
                grid.ClearSelection(); grid.CurrentCell = grid.Rows[e.RowIndex].Cells[0]; grid.Rows[e.RowIndex].Selected = true;
            };
            menu.Opening += (s, e) => {
                var selected = grid.CurrentRow?.Tag as Session;
                e.Cancel = selected == null || !valid || connecting || refreshing;
                messageItem.Enabled = selected != null && selected.State == 0;
                if (!e.Cancel) foreach (ToolStripItem item in menu.Items)
                    if (item.Tag is SessionAction) item.Enabled = SessionActionGuard.Check(selected, selected, (SessionAction)item.Tag) == null;
            };
            grid.KeyDown += async (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await Connect(); } };
            timer.Tick += async (s, e) => { await RefreshSessions(); await AutoCheck(); };
            if (live) Shown += async (s, e) => { await RefreshSessions(); if (!IsDisposed) { timer.Start(); } await AutoCheck(); };
            FormClosed += (s, e) => { closing.Cancel(); timer.Stop(); timer.Dispose(); menu.Dispose(); };
            FormClosing += (s, e) => { if (connecting) e.Cancel = true; };
        }
        private async Task RefreshSessions()
        {
            if (refreshing || connecting || IsDisposed || grid.ContextMenuStrip?.Visible == true) return;
            refreshing = true;
            try
            {
                settings = Settings.Load(path);
                timer.Interval = settings.PollSeconds * 1000;
                var fresh = await Task.Run(() => WindowsData.Sessions());
                if (IsDisposed) return;
                shadows = await Task.Run(() => ShadowClients.Read(fresh));
                if (IsDisposed) return;
                sessions = fresh; valid = true; grid.Enabled = true;
                Render();
                _ = RefreshAccountStates();
                status.Updated(DateTime.Now, shadows.Limitation);
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                {
                    valid = false; grid.Enabled = false;
                    status.Error(ex.Message);
                }
            }
            finally { refreshing = false; }
        }
        private async Task RefreshAccountStates(bool force = false)
        {
            if (IsDisposed || readingAccounts) return;
            string currentSet = string.Join("|", settings.People.Select(p => p.Sid).OrderBy(s => s));
            if (!force && currentSet == accountSet && DateTime.UtcNow - accountCheck < TimeSpan.FromMinutes(1)) return;
            readingAccounts = true; accountCheck = DateTime.UtcNow; accountSet = currentSet;
            var snapshot = settings;
            try
            {
                var accounts = await Task.Run(() => WindowsData.Accounts(snapshot, true));
                if (IsDisposed) return;
                accountStates = accounts.Rows.ToDictionary(r => r.Sid, r => r.Disabled);
                if (!connecting && grid.ContextMenuStrip?.Visible != true) Render();
            }
            catch (Exception) { if (!IsDisposed) { accountStates.Clear(); if (!connecting && grid.ContextMenuStrip?.Visible != true) Render(); } }
            finally { readingAccounts = false; }
        }
        private static string Key(Session s, string sid)
        { return s == null ? sid + ":offline" : sid + ":" + s.Id + ":" + s.Logon?.Ticks; }

        private void Render()
        {
            string selectedKey = grid.CurrentRow?.Cells[0].Tag as string;
            int scroll = grid.FirstDisplayedScrollingRowIndex;
            var sortColumn = grid.SortedColumn;
            var sortDirection = grid.SortOrder == SortOrder.Descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
            grid.Rows.Clear();
            var keys = new List<string>();
            string filter = search.Text.Trim();
            foreach (var p in settings.People.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var matches = sessions.Where(s => s.Sid == p.Sid).OrderBy(s => s.Id).ToList();
                if (matches.Count == 0) matches.Add(null);
                foreach (var s in matches)
                {
                    string key = Key(s, p.Sid); keys.Add(key);
                    var state = tracker.Describe(key, s, settings.IdleMinutes, DateTime.UtcNow);
                    string account = s?.Account ?? p.Account;
                    if (filter.Length > 0 && p.Name.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) < 0
                        && account.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
                    string shadowHint = shadows.Describe(s);
                    bool shadow = shadowHint != null;
                    int index = grid.Rows.Add(p.Name, account, state.Text + (s?.IsCurrent == true ? L.T(" · ваша") : "") + (shadow ? " · shadow" : ""),
                        state.Duration, s == null ? (object)null : s.Id, s?.Station ?? "—");
                    var row = grid.Rows[index]; row.Tag = s; row.Cells[0].Tag = key;
                    bool? disabled;
                    accountStates.TryGetValue(p.Sid, out disabled);
                    Ui.AccountStyle(row, disabled, s == null || s.State == 4);
                    row.DefaultCellStyle.BackColor = Ui.SessionBackground(s?.IsCurrent == true, shadow);
                    row.Cells[1].Tag = p.Sid;
                    foreach (DataGridViewCell cell in row.Cells)
                        cell.ToolTipText += "\n" + (shadowHint ?? shadows.Limitation ?? L.T("Shadow-подключений по журналу сервера нет"));
                    row.Cells[3].ToolTipText += " · " + state.Hint;
                }
            }
            tracker.Retain(keys);
            if (sortColumn != null) grid.Sort(sortColumn, sortDirection);
            DataGridViewRow chosen = null;
            foreach (DataGridViewRow row in grid.Rows)
                if (pendingAddedSid != null ? (row.Cells[1].Tag as string) == pendingAddedSid : (row.Cells[0].Tag as string) == selectedKey) { chosen = row; break; }
            if (chosen != null) { grid.CurrentCell = chosen.Cells[0]; chosen.Selected = true; }
            else if (selectedKey != null) { grid.ClearSelection(); grid.CurrentCell = null; }
            if (pendingAddedSid != null && chosen != null) { grid.FirstDisplayedScrollingRowIndex = chosen.Index; pendingAddedSid = null; }
            else if (scroll >= 0 && scroll < grid.Rows.Count) grid.FirstDisplayedScrollingRowIndex = scroll;
        }

        private async Task AutoCheck()
        {
            if (!settings.AutoCheckUpdates || checkingUpdates || IsDisposed || DateTime.UtcNow - lastUpdateCheck < TimeSpan.FromDays(1)) return;
            checkingUpdates = true; lastUpdateCheck = DateTime.UtcNow;
            try
            {
                await UpdateClient.Check(settings.IncludePrereleases, closing.Token);
            }
            catch (Exception) { UpdateClient.LastCheckStatus = L.T("Автоматическая проверка не выполнена. Можно повторить её вручную."); }
            finally { checkingUpdates = false; }
        }
        private static string ActionLabel(SessionAction action)
        {
            switch (action)
            {
                case SessionAction.Control: return L.T("Управление");
                case SessionAction.View: return L.T("Просмотр");
                case SessionAction.Disconnect: return L.T("Отключить сеанс");
                case SessionAction.Logoff: return L.T("Выйти из системы");
                default: return L.T("Перехватить сеанс");
            }
        }
        private Task Connect() => Perform(SessionAction.Control);
        private async Task Perform(SessionAction action)
        {
            if (connecting || refreshing || !valid) return;
            var selected = grid.CurrentRow?.Tag as Session;
            if (selected == null) { MessageBox.Show(this, L.T("У выбранного пользователя нет сеанса."), Text); return; }
            connecting = true;
            try
            {
                string problem = SessionActionGuard.Check(selected, selected, action);
                if (problem != null) throw new InvalidOperationException(problem);
                if (action == SessionAction.Disconnect || action == SessionAction.Logoff || action == SessionAction.Takeover)
                {
                    string consequence = action == SessionAction.Disconnect ? L.T("Клиент пользователя будет отключён. Приложения останутся открытыми.")
                        : action == SessionAction.Logoff ? L.T("Все приложения пользователя будут закрыты. Несохранённые данные могут быть потеряны.")
                        : L.T("Ваше RDP-подключение будет переключено на этот сеанс, клиент пользователя отключится. Откроется окно учётных данных Windows для ввода пароля пользователя. Консольные подключения не поддерживаются.");
                    if (MessageBox.Show(this, ActionLabel(action) + "?\n\n" + selected.Account + " · ID " + selected.Id + "\n\n" + consequence,
                        L.T("Подтверждение действия"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                }
                var fresh = await Task.Run(() => WindowsData.Sessions());
                if (IsDisposed) return;
                var current = fresh.FirstOrDefault(s => s.Id == selected.Id);
                problem = SessionActionGuard.Check(selected, current, action);
                sessions = fresh; Render();
                if (problem != null) throw new InvalidOperationException(problem);
                if (action == SessionAction.Control || action == SessionAction.View)
                {
                    using (Process.Start(new ProcessStartInfo {
                        FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "mstsc.exe"),
                        Arguments = ShadowMode.Arguments(current.Id, WindowsPolicy.Read(), action == SessionAction.Control), UseShellExecute = false
                    })) { }
                }
                else if (action == SessionAction.Takeover)
                {
                    var own = fresh.FirstOrDefault(s => s.IsCurrent);
                    if (own == null || !own.Station.StartsWith("RDP-", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(L.T("Перехват доступен из административного RDP-сеанса. Подключитесь к серверу по RDP."));
                    await SessionOperations.Takeover(this, current);
                }
                else await Task.Run(() => WindowsData.EndConnection(selected, action));
            }
            catch (Exception ex)
            {
                if (!IsDisposed) MessageBox.Show(this, ex.Message, L.T("Действие не выполнено"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { connecting = false; if (!IsDisposed) await RefreshSessions(); }
        }
        private async Task ComposeMessage(Session selected, bool all)
        {
            if (connecting || refreshing) return;
            connecting = true;
            try
            {
                var saved = Settings.Load(path);
                var fresh = await Task.Run(() => WindowsData.Sessions());
                if (IsDisposed) return;
                List<Session> targets;
                string scope;
                if (selected != null)
                {
                    var current = fresh.FirstOrDefault(s => s.Id == selected.Id);
                    string problem = MessageRules.Check(selected, current);
                    if (problem != null) throw new InvalidOperationException(problem);
                    targets = new List<Session> { current }; scope = selected.Account;
                }
                else
                {
                    targets = MessageRules.Recipients(fresh, saved.People, all);
                    scope = all ? L.T("Всем пользователям сервера") : L.T("Всем именованным пользователям");
                }
                if (targets.Count == 0) { MessageBox.Show(this, L.T("Нет подключённых получателей."), L.T("Сообщение")); return; }
                using (var dialog = new MessageForm(targets, scope)) dialog.ShowDialog(this);
            }
            catch (Exception ex) { if (!IsDisposed) MessageBox.Show(this, ex.Message, L.T("Сообщение"), MessageBoxButtons.OK, MessageBoxIcon.Error); }
            finally { connecting = false; if (!IsDisposed) await RefreshSessions(); }
        }
        private void ApplySavedSettings(Settings value, string addedSid)
        {
            settings = value; pendingAddedSid = addedSid;
            if (addedSid != null) search.Clear();
            Render();
        }
        private async Task EditSettings()
        {
            if (connecting || refreshing) return;
            timer.Stop();
            try
            {
                using (var dialog = new SettingsForm(Settings.Load(path), path))
                    if (dialog.ShowDialog(this) == DialogResult.OK) ApplySavedSettings(dialog.Result, dialog.AddedSid);
                await RefreshSessions();
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
            finally { if (!IsDisposed) timer.Start(); }
        }
    }

    internal sealed class SettingsForm : SystemForm
    {
        private readonly Settings original;
        private readonly string path;
        private readonly DataGridView grid = Ui.Grid();
        private readonly TextBox search = new TextBox { Width = 240, Margin = new Padding(6, 10, 6, 4) };
        private readonly ComboBox poll = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 65, Margin = new Padding(6, 10, 6, 4) };
        private readonly Label policyStatus = new Label { AutoSize = true, Margin = new Padding(10) };
        private bool applyingPolicy;
        private readonly CheckBox autoUpdates = new CheckBox { Text = L.T("Автоматически проверять обновления при запуске и раз в сутки"), AutoSize = true };
        private readonly CheckBox previews = new CheckBox { Text = L.T("Включать предварительные выпуски (Pre-release)"), AutoSize = true };
        private readonly NumericUpDown idle = new NumericUpDown { Minimum = 1, Maximum = 240, Width = 65, Margin = new Padding(6, 10, 6, 4) };
        private readonly Label note = new Label { Dock = DockStyle.Top, Height = 70, Padding = new Padding(10), AutoEllipsis = true };
        private List<AccountRow> rows = new List<AccountRow>();
        private bool loading;
        private readonly Button save;
        public Settings Result { get; private set; }
        public string AddedSid { get; private set; }
        private readonly AddedPeopleTracker addedPeople;
        private readonly ComboBox language = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210 };

        public SettingsForm(Settings settings, string file) : this(settings, file, true) { }
        public SettingsForm(Settings settings, string file, bool live)
        {
            original = settings; path = file; addedPeople = new AddedPeopleTracker(settings.People);
            language.Items.AddRange(L.Names); language.SelectedIndex = Array.IndexOf(L.Codes, L.Current);
            Text = L.T("Настройки RDS Shadow");
            Size = new Size(1180, 760); MinimumSize = new Size(1060, 620); StartPosition = FormStartPosition.CenterParent;
            idle.Value = settings.IdleMinutes;
            foreach (int seconds in Settings.PollChoices) poll.Items.Add(seconds);
            poll.SelectedItem = settings.PollSeconds;
            autoUpdates.Checked = settings.AutoCheckUpdates; previews.Checked = settings.IncludePrereleases;
            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
            toolbar.Controls.Add(new Label { Text = L.T("Поиск:"), AutoSize = true, Margin = new Padding(10, 13, 0, 0) });
            toolbar.Controls.Add(SearchField.Wrap(search));
            toolbar.Controls.Add(Ui.Button(L.T("Обновить пользователей"), async (s, e) => await LoadAccounts()));
            Ui.Column(grid, L.T("Учётная запись"), "Account", 180);
            Ui.Column(grid, L.T("Имя в Active Directory / Windows"), "DirectoryName", 180);
            Ui.Column(grid, L.T("Ваше имя сотрудника"), "Name", 200, false);
            Ui.Column(grid, L.T("Источник"), "Source", 130);
            grid.Columns["Name"].DefaultCellStyle.BackColor = SystemColors.Info;
            grid.Columns["Name"].DefaultCellStyle.ForeColor = SystemColors.InfoText;
            grid.EditMode = DataGridViewEditMode.EditOnEnter;
            grid.CellValueChanged += (s, e) => {
                if (e.RowIndex < 0 || e.ColumnIndex != grid.Columns["Name"].Index) return;
                var account = grid.Rows[e.RowIndex].DataBoundItem as AccountRow;
                if (account != null) addedPeople.Record(account.Sid, Convert.ToString(grid.Rows[e.RowIndex].Cells["Name"].Value));
            };
            grid.DataBindingComplete += (s, e) => {
                foreach (DataGridViewRow row in grid.Rows) Ui.AccountStyle(row, (row.DataBoundItem as AccountRow)?.Disabled);
            };
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 52, FlowDirection = FlowDirection.RightToLeft };
            save = Ui.Button(L.T("Сохранить"), (s, e) => Save());
            var cancel = Ui.Button(L.T("Отмена"), (s, e) => { DialogResult = DialogResult.Cancel; Close(); });
            bottom.Controls.Add(cancel); bottom.Controls.Add(save);
            toolbar.Controls.Add(Ui.Button(L.T("Взять имя из каталога"), (s, e) => {
                grid.EndEdit();
                var r = grid.CurrentRow?.DataBoundItem as AccountRow;
                if (r != null) { r.Name = r.DirectoryName; addedPeople.Record(r.Sid, r.Name); grid.Refresh(); }
            }));
            var tabs = new TabControl { Dock = DockStyle.Fill };
            var users = new TabPage(L.T("Пользователи")); var general = new TabPage(L.T("Общие"));
            var server = new TabPage(L.T("Сервер")); var updatePage = new TabPage(L.T("Обновления"));
            tabs.TabPages.AddRange(new[] { users, general, server, updatePage, AboutPage.Create() });
            tabs.SelectedIndex = 0;
            users.Controls.Add(grid); users.Controls.Add(note); users.Controls.Add(toolbar);
            var generalGroup = new GroupBox { Text = L.T("Обновление списка и статусы"), Dock = DockStyle.Top, Height = 205, Padding = new Padding(12) };
            var generalFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            var pollingRow = new FlowLayoutPanel { Width = 950, Height = 46 };
            pollingRow.Controls.Add(new Label { Text = L.T("Обновлять список каждые (сек.):"), AutoSize = true, Margin = new Padding(5, 14, 5, 0) }); pollingRow.Controls.Add(poll);
            var idleRow = new FlowLayoutPanel { Width = 950, Height = 46 };
            idleRow.Controls.Add(new Label { Text = L.T("Считать простоем отсутствие ввода от (мин.):"), AutoSize = true, Margin = new Padding(5, 14, 5, 0) }); idleRow.Controls.Add(idle);
            var languageRow = new FlowLayoutPanel { Width = 950, Height = 50 };
            languageRow.Controls.Add(new Label { Text = L.T("Язык интерфейса (после перезапуска):"), AutoSize = true, Margin = new Padding(5, 6, 8, 0) }); languageRow.Controls.Add(language);
            generalFlow.Controls.Add(pollingRow); generalFlow.Controls.Add(idleRow); generalFlow.Controls.Add(languageRow); generalGroup.Controls.Add(generalFlow); general.Controls.Add(generalGroup);
            var policyGroup = new GroupBox { Text = L.T("Теневой доступ — параметры всего сервера"), Dock = DockStyle.Top, Height = 280, Padding = new Padding(14) };
            var policyPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            policyPanel.Controls.Add(new Label { Text = L.T("Меняйте этот раздел только при настройке сервера. Для обычного подключения используйте основное окно.\nИзменения применяются сразу и действуют для всех администраторов; GPO может их переопределить."), AutoSize = true, MaximumSize = new Size(920, 0), Margin = new Padding(5, 8, 5, 14) });
            policyStatus.Text = L.T("Текущий режим: ") + ShadowMode.Describe(WindowsPolicy.Read()); policyPanel.Controls.Add(policyStatus);
            var policyButtons = new FlowLayoutPanel { Width = 950, AutoSize = true, WrapContents = true };
            policyButtons.Controls.Add(Ui.Button(L.T("Включить без подтверждения"), async (s, e) => await SetPolicy(2)));
            policyButtons.Controls.Add(Ui.Button(L.T("Включить с подтверждением"), async (s, e) => await SetPolicy(1)));
            policyButtons.Controls.Add(Ui.Button(L.T("Выключить"), async (s, e) => await SetPolicy(0)));
            policyPanel.Controls.Add(policyButtons); policyGroup.Controls.Add(policyPanel); server.Controls.Add(policyGroup);
            var updateGroup = new GroupBox { Text = L.T("Обновления с GitHub"), Dock = DockStyle.Top, Height = 270, Padding = new Padding(14) };
            var updateFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            updateFlow.Controls.Add(new Label { Text = L.T("Версия ") + UpdateClient.Current.ToString(3) + L.T(". Проверка не требует GitHub-аккаунта.\nСкачивание и установка — только после подтверждения администратора."), AutoSize = true, Margin = new Padding(5, 8, 5, 14) });
            var checkStatus = new Label { Text = UpdateClient.LastCheckStatus, AutoSize = true, Margin = new Padding(5, 2, 5, 10) };
            updateFlow.Controls.Add(checkStatus);
            updatePage.Enter += (s, e) => checkStatus.Text = UpdateClient.LastCheckStatus;
            updateFlow.Controls.Add(autoUpdates); updateFlow.Controls.Add(previews);
            updateFlow.Controls.Add(Ui.Button(L.T("Проверить обновления"), (s, e) => { using (var dialog = new UpdateForm(previews.Checked)) dialog.ShowDialog(this); checkStatus.Text = UpdateClient.LastCheckStatus; }));
            updateGroup.Controls.Add(updateFlow); updatePage.Controls.Add(updateGroup);
            Controls.Add(tabs); Controls.Add(bottom);
            FormClosing += (s, e) => { if (applyingPolicy) e.Cancel = true; };
            CancelButton = cancel;
            search.TextChanged += (s, e) => Bind();
            if (live) Shown += async (s, e) => await LoadAccounts();
        }
        private async Task SetPolicy(int mode)
        {
            if (applyingPolicy) return;
            using (var confirmation = new ConfirmPolicyForm(ShadowMode.Describe(mode)))
                if (confirmation.ShowDialog(this) != DialogResult.OK) return;
            applyingPolicy = true; Enabled = false;
            try
            {
                await WindowsPolicy.Apply(mode);
                policyStatus.Text = L.T("Теневой доступ: ") + ShadowMode.Describe(WindowsPolicy.Read());
                MessageBox.Show(this, L.T("Параметры применены. Доменная GPO может изменить их при обновлении политик.\nСлужбы и текущие сеансы не перезапускались."), Text);
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, L.T("Не удалось изменить режим"), MessageBoxButtons.OK, MessageBoxIcon.Error); }
            finally { applyingPolicy = false; if (!IsDisposed) Enabled = true; }
        }
        private Settings Draft()
        {
            grid.EndEdit();
            if (grid.DataSource != null) BindingContext[grid.DataSource].EndCurrentEdit();
            return new Settings { AutoCheckUpdates = autoUpdates.Checked, IncludePrereleases = previews.Checked, Revision = original.Revision, PollSeconds = (int)poll.SelectedItem, IdleMinutes = (int)idle.Value, People = rows.Where(r => !string.IsNullOrWhiteSpace(r.Name))
                .Select(r => new Person { Sid = r.Sid, Account = r.Account, Name = r.Name.Trim() }).ToList() };
        }
        private async Task LoadAccounts()
        {
            if (loading) return;
            loading = true; save.Enabled = false; grid.Enabled = false; search.Enabled = false;
            var seed = rows.Count == 0 ? original : Draft();
            note.Text = L.T("Чтение пользователей домена и этого сервера…");
            try
            {
                var accounts = await Task.Run(() => WindowsData.Accounts(seed));
                if (IsDisposed) return;
                rows = accounts.Rows; Bind();
                note.Text = L.T("Заполните столбец «Ваше имя сотрудника»: только пользователи с назначенным именем попадут в основное окно. Очистите имя, чтобы скрыть пользователя.\n")
                    + (accounts.Warning.Length > 0 ? L.T("Список может быть неполным: ") + accounts.Warning : L.T("Найдено: ") + rows.Count + L.T(". Сопоставления сохраняются по SID; доступы пользователей не изменяются."));
                note.ForeColor = accounts.Warning.Length > 0 ? Color.Firebrick : SystemColors.ControlText;
            }
            catch (Exception ex) { if (!IsDisposed) note.Text = L.T("Ошибка чтения: ") + ex.Message; }
            finally
            {
                loading = false;
                if (!IsDisposed) { save.Enabled = true; grid.Enabled = true; search.Enabled = true; }
            }
        }
        private void Bind()
        {
            grid.EndEdit();
            string selectedSid = (grid.CurrentRow?.DataBoundItem as AccountRow)?.Sid;
            var sortColumn = grid.SortedColumn;
            var direction = grid.SortOrder == SortOrder.Descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
            string term = search.Text.Trim();
            grid.DataSource = new SortedRows<AccountRow>(rows.Where(r => term.Length == 0 || (r.Account + " " + r.Name + " " + r.DirectoryName)
                .IndexOf(term, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList());
            if (sortColumn != null) grid.Sort(sortColumn, direction);
            foreach (DataGridViewRow row in grid.Rows)
                if ((row.DataBoundItem as AccountRow)?.Sid == selectedSid) { grid.CurrentCell = row.Cells[0]; break; }
        }
        private void Save()
        {
            if (loading) return;
            try
            {
                var draft = Draft(); draft.Save(path);
                if (L.Codes[language.SelectedIndex] != L.Current)
                    try { L.SavePreference(L.Codes[language.SelectedIndex]); }
                    catch (Exception ex) { MessageBox.Show(this, L.T("Настройки сохранены, но язык сохранить не удалось: ") + ex.Message, Text); }
                Result = draft; AddedSid = addedPeople.Last(draft.People);
                DialogResult = DialogResult.OK; Close();
            }
            catch (Exception ex)
            { MessageBox.Show(this, L.T("Настройки не сохранены.\n\n") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }
    }
}
