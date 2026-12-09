using System;
using System.Collections.Generic;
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
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // Same folder has one writer across all RDS sessions, not only this desktop.
            string key;
            using (var hash = SHA256.Create())
                key = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(AppDomain.CurrentDomain.BaseDirectory.ToUpperInvariant()))).Replace("-", "");
            bool created;
            using (var mutex = new Mutex(true, @"Global\RdsShadow-" + key, out created))
            {
                if (!created) { MessageBox.Show("Программа из этой папки уже открыта, возможно в другой административной сессии. Для независимых настроек используйте отдельную папку.", "RDS — пользователи"); return; }
                try
                {
                    string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RdsShadow.settings.json");
                    Application.Run(new MainForm(Settings.Load(path), path));
                }
                catch (Exception ex) { MessageBox.Show(ex.Message, "Не удалось запустить RDS — пользователи", MessageBoxButtons.OK, MessageBoxIcon.Error); }
                finally { mutex.ReleaseMutex(); }
            }
        }
    }

    internal static class Ui
    {
        public static DataGridView Grid()
        {
            return new DataGridView {
                Dock = DockStyle.Fill, BackgroundColor = Color.White, BorderStyle = BorderStyle.None,
                AutoGenerateColumns = false, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false, RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                RowTemplate = { Height = 30 }, ColumnHeadersHeight = 34, ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText
            };
        }
        public static void Column(DataGridView g, string title, string property, int weight, bool readOnly = true)
        {
            g.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = title, DataPropertyName = property,
                Name = property, FillWeight = weight, ReadOnly = readOnly, SortMode = DataGridViewColumnSortMode.NotSortable });
        }
        public static Button Button(string text, EventHandler click)
        {
            var b = new Button { Text = text, AutoSize = true, Height = 32, Padding = new Padding(6, 2, 6, 2), Margin = new Padding(5) };
            b.Click += click; return b;
        }
    }

    internal sealed class MainForm : Form
    {
        private Settings settings;
        private readonly string path;
        private readonly DataGridView grid = Ui.Grid();
        private readonly TextBox search = new TextBox { Width = 260, Margin = new Padding(8, 10, 8, 4) };
        private readonly Label status = new Label { Dock = DockStyle.Bottom, Height = 50, Padding = new Padding(10, 6, 10, 6), AutoEllipsis = true };
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 15000 };
        private readonly StatusTracker tracker = new StatusTracker();
        private List<Session> sessions = new List<Session>();
        private bool refreshing, connecting, valid;

        public MainForm(Settings value, string file)
        {
            settings = value; path = file;
            Text = "RDS — пользователи · " + Environment.MachineName;
            Font = new Font("Segoe UI", 10); StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(1080, 620); MinimumSize = new Size(850, 420);
            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 52, Padding = new Padding(6), WrapContents = false };
            toolbar.Controls.Add(new Label { Text = "Поиск:", AutoSize = true, Margin = new Padding(5, 11, 0, 0) });
            toolbar.Controls.Add(search);
            toolbar.Controls.Add(Ui.Button("Подключиться", async (s, e) => await Connect()));
            toolbar.Controls.Add(Ui.Button("Обновить", async (s, e) => await RefreshSessions()));
            toolbar.Controls.Add(Ui.Button("Свойства", async (s, e) => await EditSettings()));
            Ui.Column(grid, "Имя сотрудника", "Name", 180);
            Ui.Column(grid, "Учётная запись", "Account", 175);
            Ui.Column(grid, "Статус", "State", 130);
            Ui.Column(grid, "Время чч:мм", "Duration", 90);
            Ui.Column(grid, "ID сессии", "Id", 65);
            Ui.Column(grid, "Сеанс", "Station", 100);
            grid.ReadOnly = true;
            Controls.Add(grid); Controls.Add(status); Controls.Add(toolbar);
            search.TextChanged += (s, e) => Render();
            grid.CellDoubleClick += async (s, e) => { if (e.RowIndex >= 0) await Connect(); };
            grid.KeyDown += async (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await Connect(); } };
            timer.Tick += async (s, e) => await RefreshSessions();
            Shown += async (s, e) => { await RefreshSessions(); if (!IsDisposed) timer.Start(); };
            FormClosed += (s, e) => { timer.Stop(); timer.Dispose(); };
        }
        private async Task RefreshSessions()
        {
            if (refreshing || connecting || IsDisposed) return;
            refreshing = true;
            try
            {
                var fresh = await Task.Run(() => WindowsData.Sessions());
                if (IsDisposed) return;
                sessions = fresh; valid = true; grid.Enabled = true;
                Render();
                int unresolved = fresh.Count(s => string.IsNullOrEmpty(s.Sid));
                status.ForeColor = SystemColors.ControlText;
                status.Text = "Обновлено " + DateTime.Now.ToString("HH:mm:ss") + " · каждые 15 секунд · двойной щелчок — управление сессией.\n"
                    + (settings.People.Count == 0 ? "Откройте «Свойства» и назначьте имена сотрудникам." : "~ — длительность наблюдения программой. Простой — без ввода от " + settings.IdleMinutes + " мин.")
                    + (unresolved > 0 ? " Не удалось определить SID у сессий: " + unresolved + ". Проверьте доступ к домену." : "");
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                {
                    valid = false; grid.Enabled = false; status.ForeColor = Color.Firebrick;
                    status.Text = "Данные не обновлены, подключение заблокировано: " + ex.Message;
                }
            }
            finally { refreshing = false; }
        }
        private static string Key(Session s, string sid)
        { return s == null ? sid + ":offline" : sid + ":" + s.Id + ":" + s.Logon?.Ticks; }

        private void Render()
        {
            string selectedKey = grid.CurrentRow?.Cells[0].Tag as string;
            int scroll = grid.FirstDisplayedScrollingRowIndex;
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
                    int index = grid.Rows.Add(p.Name, account, state.Text + (s?.IsCurrent == true ? " · ваша" : ""),
                        state.Duration, s == null ? "—" : s.Id.ToString(), s?.Station ?? "—");
                    var row = grid.Rows[index]; row.Tag = s; row.Cells[0].Tag = key;
                    row.Cells[3].ToolTipText = state.Hint;
                    if (s == null || s.State == 4) row.DefaultCellStyle.ForeColor = Color.DimGray;
                    else if (state.Text == "Простой") row.DefaultCellStyle.ForeColor = Color.SaddleBrown;
                    if (key == selectedKey) grid.CurrentCell = row.Cells[0];
                }
            }
            tracker.Retain(keys);
            if (scroll >= 0 && scroll < grid.Rows.Count) grid.FirstDisplayedScrollingRowIndex = scroll;
        }

        private async Task Connect()
        {
            if (connecting || refreshing || !valid) return;
            var selected = grid.CurrentRow?.Tag as Session;
            if (selected == null) { MessageBox.Show(this, "У выбранного пользователя нет сессии для подключения.", Text); return; }
            connecting = true;
            try
            {
                var fresh = await Task.Run(() => WindowsData.Sessions());
                if (IsDisposed) return;
                var current = fresh.FirstOrDefault(s => s.Id == selected.Id);
                string problem = ShadowGuard.Check(selected, current);
                sessions = fresh; Render();
                if (problem != null) { MessageBox.Show(this, problem, "Подключение отменено", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                using (Process.Start(new ProcessStartInfo {
                    FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "mstsc.exe"),
                    Arguments = "/shadow:" + current.Id + " /control /noConsentPrompt", UseShellExecute = false
                })) { }
            }
            catch (Exception ex)
            {
                if (!IsDisposed) MessageBox.Show(this, ex.Message, "Ошибка подключения", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { connecting = false; }
        }
        private async Task EditSettings()
        {
            if (connecting || refreshing) return;
            timer.Stop();
            try
            {
                using (var dialog = new SettingsForm(settings, path))
                    if (dialog.ShowDialog(this) == DialogResult.OK) settings = dialog.Result;
                await RefreshSessions();
            }
            finally { if (!IsDisposed) timer.Start(); }
        }
    }

    internal sealed class SettingsForm : Form
    {
        private readonly Settings original;
        private readonly string path;
        private readonly DataGridView grid = Ui.Grid();
        private readonly TextBox search = new TextBox { Width = 240, Margin = new Padding(6, 10, 6, 4) };
        private readonly NumericUpDown idle = new NumericUpDown { Minimum = 1, Maximum = 240, Width = 65, Margin = new Padding(6, 10, 6, 4) };
        private readonly Label note = new Label { Dock = DockStyle.Top, Height = 70, Padding = new Padding(10), AutoEllipsis = true };
        private List<AccountRow> rows = new List<AccountRow>();
        private bool loading;
        private readonly Button save;
        public Settings Result { get; private set; }

        public SettingsForm(Settings settings, string file)
        {
            original = settings; path = file;
            Text = "Свойства — имена сотрудников"; Font = new Font("Segoe UI", 10);
            Size = new Size(1120, 700); MinimumSize = new Size(900, 480); StartPosition = FormStartPosition.CenterParent;
            idle.Value = settings.IdleMinutes;
            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 50, WrapContents = false };
            toolbar.Controls.Add(new Label { Text = "Поиск:", AutoSize = true, Margin = new Padding(10, 13, 0, 0) });
            toolbar.Controls.Add(search);
            toolbar.Controls.Add(new Label { Text = "Простой от (мин.):", AutoSize = true, Margin = new Padding(8, 13, 0, 0) });
            toolbar.Controls.Add(idle);
            toolbar.Controls.Add(Ui.Button("Обновить пользователей", async (s, e) => await LoadAccounts()));
            Ui.Column(grid, "Учётная запись", "Account", 180);
            Ui.Column(grid, "Имя в Active Directory / Windows", "DirectoryName", 180);
            Ui.Column(grid, "Ваше имя сотрудника", "Name", 200, false);
            Ui.Column(grid, "Источник", "Source", 130);
            grid.Columns["Name"].DefaultCellStyle.BackColor = Color.FromArgb(239, 248, 255);
            grid.EditMode = DataGridViewEditMode.EditOnEnter;
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 52, FlowDirection = FlowDirection.RightToLeft };
            save = Ui.Button("Сохранить", (s, e) => Save());
            var cancel = Ui.Button("Отмена", (s, e) => { DialogResult = DialogResult.Cancel; Close(); });
            bottom.Controls.Add(cancel); bottom.Controls.Add(save);
            bottom.Controls.Add(Ui.Button("Взять имя из каталога", (s, e) => {
                grid.EndEdit();
                var r = grid.CurrentRow?.DataBoundItem as AccountRow;
                if (r != null) { r.Name = r.DirectoryName; grid.Refresh(); }
            }));
            Controls.Add(grid); Controls.Add(note); Controls.Add(toolbar); Controls.Add(bottom);
            CancelButton = cancel;
            search.TextChanged += (s, e) => Bind();
            Shown += async (s, e) => await LoadAccounts();
        }
        private Settings Draft()
        {
            grid.EndEdit();
            if (grid.DataSource != null) BindingContext[grid.DataSource].EndCurrentEdit();
            return new Settings { IdleMinutes = (int)idle.Value, People = rows.Where(r => !string.IsNullOrWhiteSpace(r.Name))
                .Select(r => new Person { Sid = r.Sid, Account = r.Account, Name = r.Name.Trim() }).ToList() };
        }
        private async Task LoadAccounts()
        {
            if (loading) return;
            loading = true; save.Enabled = false; grid.Enabled = false; search.Enabled = false;
            var seed = rows.Count == 0 ? original : Draft();
            note.Text = "Чтение пользователей домена и этого сервера…";
            try
            {
                var accounts = await Task.Run(() => WindowsData.Accounts(seed));
                if (IsDisposed) return;
                rows = accounts.Rows; Bind();
                note.Text = "Заполните голубой столбец: только пользователи с назначенным именем попадут в основное окно. Очистите имя, чтобы скрыть пользователя.\n"
                    + (accounts.Warning.Length > 0 ? "Список может быть неполным: " + accounts.Warning : "Найдено: " + rows.Count + ". Сопоставления сохраняются по SID; доступы пользователей не изменяются.");
                note.ForeColor = accounts.Warning.Length > 0 ? Color.Firebrick : SystemColors.ControlText;
            }
            catch (Exception ex) { if (!IsDisposed) note.Text = "Ошибка чтения: " + ex.Message; }
            finally
            {
                loading = false;
                if (!IsDisposed) { save.Enabled = true; grid.Enabled = true; search.Enabled = true; }
            }
        }
        private void Bind()
        {
            grid.EndEdit();
            string term = search.Text.Trim();
            grid.DataSource = rows.Where(r => term.Length == 0 || (r.Account + " " + r.Name + " " + r.DirectoryName)
                .IndexOf(term, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
        }
        private void Save()
        {
            if (loading) return;
            try
            {
                var draft = Draft(); draft.Save(path); Result = draft;
                DialogResult = DialogResult.OK; Close();
            }
            catch (Exception ex)
            { MessageBox.Show(this, "Настройки не сохранены. Разместите программу в доступной администратору для записи папке.\n\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }
    }
}
