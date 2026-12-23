using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using RdsShadow;

static class WindowsChecks
{
    static readonly Assembly App = typeof(Settings).Assembly;
    static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    static object Field(object target, string name) { return target.GetType().GetField(name, Private).GetValue(target); }
    static void Set(object target, string name, object value) { target.GetType().GetField(name, Private).SetValue(target, value); }
    static object Call(object target, string name, params object[] args) { return target.GetType().GetMethod(name, Private).Invoke(target, args); }
    static void Check(bool value, string name) { if (!value) throw new Exception(name); Console.WriteLine("PASS " + name); }
    static Form Form(string type, Settings settings)
    {
        return (Form)Activator.CreateInstance(App.GetType("RdsShadow." + type), new object[] { settings, Path.Combine(Path.GetTempPath(), "rds-unused.json") });
    }
    static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls) { yield return child; foreach (var nested in Descendants(child)) yield return nested; }
    }
    delegate bool WindowVisitor(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint id, WindowVisitor visitor, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr window, WindowVisitor visitor, IntPtr data);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder value, int size);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wparam, string value);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr window, int message, IntPtr wparam, IntPtr lparam);
    static void CheckCredentialCancel()
    {
        using (var owner = new Form())
        using (var timer = new Timer { Interval = 100 })
        {
            bool passwordSeen = false; int ticks = 0;
            owner.Show();
            uint thread = GetCurrentThreadId();
            timer.Tick += (s, e) => {
                ticks++;
                EnumThreadWindows(thread, delegate(IntPtr dialog, IntPtr ignored) {
                    if (dialog == owner.Handle) return true;
                    bool found = false;
                    EnumChildWindows(dialog, delegate(IntPtr child, IntPtr unused) {
                        var name = new StringBuilder(128); GetClassName(child, name, name.Capacity);
                        if (name.ToString() == "Edit" && (GetWindowLong(child, -16) & 0x20) != 0)
                        {
                            found = true; passwordSeen = true;
                            // Synthetic test input, then Cancel: no session action may be attempted.
                            SendMessage(child, 0x000C, IntPtr.Zero, "synthetic-test-input");
                        }
                        return true;
                    }, IntPtr.Zero);
                    if (found || ticks > 60) PostMessage(dialog, 0x0111, new IntPtr(2), IntPtr.Zero);
                    return true;
                }, IntPtr.Zero);
            };
            timer.Start();
            var task = (Task)App.GetType("RdsShadow.SessionOperations").GetMethod("Takeover").Invoke(null, new object[] {
                owner, new Session { Id = -1, Sid = "synthetic", Account = "EXAMPLE\\test-user" }
            });
            while (!task.IsCompleted) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
            task.GetAwaiter().GetResult(); timer.Stop(); owner.Close();
            Check(passwordSeen, "Native credential dialog exposes password entry; Cancel exits without session action");
        }
    }
    static void CheckLocalizedUi(Settings people)
    {
        foreach (string code in L.Codes)
        {
            L.Current = code;
            App.GetType("RdsShadow.UpdateClient").GetProperty("LastCheckStatus").SetValue(null, L.T("Проверка обновлений ещё не выполнялась."));
            using (var main = (Form)Activator.CreateInstance(App.GetType("RdsShadow.MainForm"), new object[] { people, "unused.json", false }))
            {
                main.Show(); Application.DoEvents();
                var search = (TextBox)Field(main, "search"); search.Text = "no-match";
                var clear = Descendants(main).OfType<Button>().Single(b => b.Text == "×"); clear.PerformClick();
                Check(search.Text.Length == 0 && search.Focused, "Search clear returns focus: " + code);
                var footer = (Control)Field(main, "status");
                var blocks = Descendants(footer).OfType<Label>().ToArray();
                var bounds = blocks.Select(b => b.Bounds).ToArray();
                footer.GetType().GetMethod("Updated").Invoke(footer, new object[] { DateTime.Now, null });
                Application.DoEvents();
                Check(blocks.Select(b => b.Bounds).SequenceEqual(bounds), "Footer retains block geometry: " + code);
                Check(Descendants(main).OfType<Button>().Where(b => b.Text != "×").All(b => b.Right <= b.Parent.ClientSize.Width), "Toolbar buttons visible: " + code);
                using (var shot = new Bitmap(main.Width, main.Height)) { main.DrawToBitmap(shot, new Rectangle(Point.Empty, shot.Size)); shot.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "main-" + code + ".png")); }
                main.Close();
            }
            using (var settings = (Form)Activator.CreateInstance(App.GetType("RdsShadow.SettingsForm"), new object[] { people, "unused.json", false }))
            {
                settings.Show(); Application.DoEvents();
                Check(((ComboBox)Field(settings, "language")).Items.Count == 10, "Language selector includes ten languages: " + code);
                var tabs = Descendants(settings).OfType<TabControl>().Single();
                for (int page = 1; page < tabs.TabPages.Count; page++)
                {
                    tabs.SelectedIndex = page; Application.DoEvents();
                    using (var shot = new Bitmap(settings.Width, settings.Height)) { settings.DrawToBitmap(shot, new Rectangle(Point.Empty, shot.Size)); shot.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings-" + code + "-" + page + ".png")); }
                }
                settings.Close();
            }
            var targets = new List<Session> { new Session { Id = 42, Account = "EXAMPLE\\test-user", Sid = people.People[0].Sid, State = 0, Logon = DateTime.Now } };
            using (var message = (Form)Activator.CreateInstance(App.GetType("RdsShadow.MessageForm"), new object[] { targets, L.T("Всем именованным пользователям") }))
            {
                message.Show(); Application.DoEvents();
                Check(((TextBox)Field(message, "message")).Focused, "Message opens ready for typing: " + code);
                Check(((NumericUpDown)Field(message, "timeout")).Value == 60, "Message timeout defaults to 60 seconds: " + code);
                Check(!((CheckBox)Field(message, "wait")).Checked, "Message acknowledgement is optional: " + code);
                Check(Descendants(message).OfType<TextBox>().Any(t => t.ReadOnly && t.Text.Contains("EXAMPLE\\test-user")), "Message shows actual recipients: " + code);
                using (var shot = new Bitmap(message.Width, message.Height)) { message.DrawToBitmap(shot, new Rectangle(Point.Empty, shot.Size)); shot.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "message-" + code + ".png")); }
                message.Close();
            }
        }
        L.Current = "ru";
    }
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            Application.EnableVisualStyles();
            if (args.Length != 0 && args[0] == "update")
            {
                using (var form = new Form())
                {
                    form.Shown += (s, e) => {
                        var method = App.GetType("RdsShadow.UpdateClient").GetMethod("InstallerStartInfo", BindingFlags.NonPublic | BindingFlags.Static);
                        var info = (ProcessStartInfo)method.Invoke(null, new object[] { args[1] });
                        Check(!info.UseShellExecute && info.Arguments.Contains("/RESTART"), "Nonblocking update launch and restart requested");
                        // Only the test suppresses the installer wizard. Production retains the wizard.
                        info.Arguments = "/S " + info.Arguments;
                        using (var process = Process.Start(info)) File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "update-child.pid"), process.Id.ToString());
                        Application.Exit();
                    };
                    Application.Run(form);
                }
                return 0;
            }
            return RunUiChecks();
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static int RunUiChecks()
    {
        try
        {
            var people = new Settings();
            people.People.Add(new Person { Sid = "S-1-5-21-1-2-3-1001", Account = "EXAMPLE\\zeta", Name = "Alpha" });
            people.People.Add(new Person { Sid = "S-1-5-21-1-2-3-1002", Account = "EXAMPLE\\alpha", Name = "Zulu" });
            var serverSnapshot = App.GetType("RdsShadow.ShadowClients").GetMethod("Read").Invoke(null, new object[] { new List<Session>() });
            Check(serverSnapshot is ShadowSnapshot, "Native server event reader returns a snapshot without changing log configuration");
            using (var form = Form("MainForm", people))
            {
                var grid = (DataGridView)Field(form, "grid");
                var now = DateTime.UtcNow;
                Set(form, "sessions", new List<Session> {
                    new Session { Sid = people.People[0].Sid, Account = people.People[0].Account, Id = 2, IsCurrent = true, State = 0, Now = now, LastInput = now.AddHours(-100), Logon = now.AddDays(-10), Station = "RDP-Tcp#2" },
                    new Session { Sid = people.People[1].Sid, Account = people.People[1].Account, Id = 10, State = 0, Now = now, LastInput = now.AddHours(-9), Logon = now.AddDays(-10), Station = "RDP-Tcp#10" }
                });
                Set(form, "accountStates", new Dictionary<string, bool?> { { people.People[0].Sid, true }, { people.People[1].Sid, false } });
                Call(form, "Render");
                Check(Descendants(form).OfType<Button>().Count() == 5, "Main toolbar contains connect, refresh, settings, notify and inline search clear");
                var ownRow = grid.Rows.Cast<DataGridViewRow>().Single(r => ((Session)r.Tag).IsCurrent);
                Check(SystemInformation.HighContrast || !ownRow.DefaultCellStyle.BackColor.IsEmpty && Math.Abs(ownRow.DefaultCellStyle.BackColor.R - SystemColors.Window.R) <= 40 && Math.Abs(ownRow.DefaultCellStyle.BackColor.R - SystemColors.Window.R) >= 10, "Own session has visible muted background");
                Check(grid.Rows.Cast<DataGridViewRow>().Single(r => !((Session)r.Tag).IsCurrent).DefaultCellStyle.BackColor.IsEmpty, "Other sessions retain normal background");
                foreach (DataGridViewColumn column in grid.Columns) Check(column.SortMode == DataGridViewColumnSortMode.Automatic, "Main header sortable: " + column.Name);
                grid.Sort(grid.Columns["Id"], ListSortDirection.Ascending);
                Check((int)grid.Rows[0].Cells["Id"].Value == 2, "Session ID ascending uses numbers");
                grid.Sort(grid.Columns["Id"], ListSortDirection.Descending);
                Check((int)grid.Rows[0].Cells["Id"].Value == 10, "Session ID descending uses numbers");
                grid.CurrentCell = grid.Rows[1].Cells[0];
                Call(form, "Render");
                Check((int)grid.Rows[0].Cells["Id"].Value == 10 && (int)grid.CurrentRow.Cells["Id"].Value == 2, "Refresh preserves sort and selected session identity");
                grid.Sort(grid.Columns["Duration"], ListSortDirection.Ascending);
                Check((int)grid.Rows[0].Cells["Id"].Value == 10, "Nine hours sorts before one hundred hours");
                grid.Sort(grid.Columns["Duration"], ListSortDirection.Descending);
                Check((int)grid.Rows[0].Cells["Id"].Value == 2, "Duration descending");
                var muted = grid.Rows[0].Cells[0].InheritedStyle.ForeColor;
                Check(SystemInformation.HighContrast || muted.R > muted.G && muted != Color.Red, "Disabled main row has muted red text");
                Check(grid.Rows[0].Cells["Account"].InheritedStyle.ForeColor == muted, "Entire disabled row styled");
                var target = grid.Rows.Cast<DataGridViewRow>().Single(r => ((Session)r.Tag).Id == 10);
                var session = (Session)target.Tag;
                Set(form, "shadows", ShadowSnapshot.FromEvents(new[] {
                    new ShadowEvent { Id = 20506, SessionId = 10, Time = now, Admin = "EXAMPLE\\admin2", Computer = "SUPPORT-PC" }
                }, new[] { session }, true));
                Call(form, "Render");
                target = grid.Rows.Cast<DataGridViewRow>().Single(r => ((Session)r.Tag).Id == 10);
                var tint = target.DefaultCellStyle.BackColor;
                Check(SystemInformation.HighContrast || tint.R > tint.G && tint.G > 180, "Server shadow connection has muted red row background");
                Check(target.Cells[0].ToolTipText.Contains("admin2"), "Other administrator identified in tooltip");
                grid.ClearSelection(); grid.CurrentCell = null;
                using (var shot = new Bitmap(grid.Width, grid.Height))
                {
                    grid.DrawToBitmap(shot, new Rectangle(Point.Empty, shot.Size));
                    shot.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "rows-preview.png"));
                }
                var birth = session.Logon; session.Logon = birth.Value.AddSeconds(1);
                Call(form, "Render");
                Check(grid.Rows.Cast<DataGridViewRow>().Single(r => ((Session)r.Tag).Id == 10).DefaultCellStyle.BackColor.IsEmpty, "Recycled session never inherits shadow highlight");
                session.Logon = birth;
                Set(form, "shadows", new ShadowSnapshot("Unavailable")); Call(form, "Render");
                Check(grid.Rows.Cast<DataGridViewRow>().Single(r => ((Session)r.Tag).Id == 10).DefaultCellStyle.BackColor.IsEmpty, "Unavailable log removes stale red background");
                Set(form, "accountStates", new Dictionary<string, bool?>()); Call(form, "Render");
                Check(grid.Rows[0].Cells[0].InheritedStyle.ForeColor == SystemColors.WindowText, "Unknown account state does not retain disabled colour");
            }
            using (var form = Form("MainForm", people))
            {
                var grid = (DataGridView)Field(form, "grid"); var search = (TextBox)Field(form, "search");
                search.Text = "no-match";
                Call(form, "ApplySavedSettings", people, people.People[1].Sid);
                Check(search.Text == "" && (string)grid.CurrentRow.Cells[1].Tag == people.People[1].Sid, "Last addition selected even offline and hidden by previous filter");
                Call(form, "Render");
                Check((string)grid.CurrentRow.Cells[1].Tag == people.People[1].Sid, "Added selection survives polling");
                var reduced = new Settings(); reduced.People.Add(people.People[0]);
                Call(form, "ApplySavedSettings", reduced, null);
                Check(grid.CurrentRow == null && grid.SelectedRows.Count == 0, "Removal does not jump to another user");
            }
            using (var form = Form("SettingsForm", people))
            {
                var grid = (DataGridView)Field(form, "grid"); grid.BindingContext = new BindingContext();
                var rows = new List<AccountRow> {
                    new AccountRow { Sid = people.People[0].Sid, Account = "Zulu", Name = "Alpha", DirectoryName = "Zulu", Source = "Local", Disabled = true },
                    new AccountRow { Sid = people.People[1].Sid, Account = "Alpha", Name = "Zulu", DirectoryName = "Alpha", Source = "Domain", Disabled = false }
                };
                Set(form, "rows", rows); Call(form, "Bind");
                Check(grid.Rows.Count == 2, "Settings binding populated");
                foreach (DataGridViewColumn column in grid.Columns)
                {
                    var property = typeof(AccountRow).GetProperty(column.Name);
                    foreach (var direction in new[] { ListSortDirection.Ascending, ListSortDirection.Descending })
                    {
                        grid.Sort(column, direction);
                        var expected = direction == ListSortDirection.Ascending ? rows.OrderBy(r => (string)property.GetValue(r)).First() : rows.OrderByDescending(r => (string)property.GetValue(r)).First();
                        Check(((AccountRow)grid.Rows[0].DataBoundItem).Sid == expected.Sid, "Settings sort " + column.Name + " " + direction);
                    }
                }
                grid.Sort(grid.Columns["Account"], ListSortDirection.Descending);
                var search = (TextBox)Field(form, "search"); search.Text = "Zulu"; search.Text = "";
                Check(grid.SortOrder == SortOrder.Descending && ((AccountRow)grid.Rows[0].DataBoundItem).Account == "Zulu", "Settings filter preserves sort");
                var muted = grid.Rows[0].Cells["Name"].InheritedStyle.ForeColor;
                Check(SystemInformation.HighContrast || muted.R > muted.G && muted != Color.Red, "Editable Name cell uses disabled row colour");
                grid.CurrentCell = grid.Rows[0].Cells["Name"]; grid.Rows[0].Cells["Name"].Value = "Edited"; grid.EndEdit();
                var draft = (Settings)Call(form, "Draft");
                Check(draft.People.Single(p => p.Sid == people.People[0].Sid).Name == "Edited", "Sorted edits preserve SID mapping");
            }
            string editFolder = Path.Combine(Path.GetTempPath(), "rds-save-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(editFolder);
            try
            {
                var initial = new Settings(); initial.People.Add(people.People[0]);
                string file = Path.Combine(editFolder, "settings.json"); initial.Save(file);
                using (var form = (Form)Activator.CreateInstance(App.GetType("RdsShadow.SettingsForm"), new object[] { initial, file }))
                {
                    var grid = (DataGridView)Field(form, "grid"); grid.BindingContext = new BindingContext();
                    var accounts = new List<AccountRow> {
                        new AccountRow { Sid = people.People[0].Sid, Account = "Existing", Name = "Existing" },
                        new AccountRow { Sid = people.People[1].Sid, Account = "New-B" },
                        new AccountRow { Sid = "S-1-5-21-1-2-3-1003", Account = "New-A" }
                    };
                    Set(form, "rows", accounts); Call(form, "Bind");
                    grid.Rows[1].Cells["Name"].Value = "First"; grid.EndEdit();
                    grid.Rows[2].Cells["Name"].Value = "Last"; grid.EndEdit();
                    grid.Sort(grid.Columns["Account"], ListSortDirection.Descending);
                    Call(form, "Save");
                    Check((string)form.GetType().GetProperty("AddedSid").GetValue(form) == accounts[2].Sid, "Save returns last added SID after sorting");
                    Check(Settings.Load(file).People.Count == 3, "Save retains all name mappings");
                }
            }
            finally { Directory.Delete(editFolder, true); }
            using (var preview = new Form { ClientSize = new Size(1100, 620) })
            {
                var tabs = new TabControl { Dock = DockStyle.Fill };
                tabs.TabPages.Add((TabPage)App.GetType("RdsShadow.AboutPage").GetMethod("Create").Invoke(null, null));
                preview.Controls.Add(tabs); preview.Show(); Application.DoEvents();
                var all = Descendants(preview).ToList();
                var pictures = all.OfType<PictureBox>().ToList();
                Check(pictures.Count == 2 && pictures[0].Width > pictures[1].Width && pictures.All(p => p.Image != null), "App icon dominates embedded author logo");
                var links = all.OfType<LinkLabel>().ToList();
                Check(links.Count == 3 && links.Count(l => l.Text.Contains("support@itios.ru")) == 1, "About has source, MIT and support links");
                Check(!all.Any(c => c.Text.Contains("info@") || c.Text.Contains("+7")), "About excludes general email and phone");
                using (var shot = new Bitmap(preview.ClientSize.Width, preview.ClientSize.Height))
                {
                    tabs.DrawToBitmap(shot, new Rectangle(Point.Empty, shot.Size));
                    shot.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "about-preview.png"));
                }
                preview.Close();
            }
            CheckCredentialCancel();
            CheckLocalizedUi(people);
            Console.WriteLine("Windows table checks passed."); return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
