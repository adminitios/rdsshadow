using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using RdsShadow;

static class WindowsChecks
{
    static readonly Assembly App = typeof(Settings).Assembly;
    static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    static object Field(object target, string name) { return target.GetType().GetField(name, Private).GetValue(target); }
    static void Set(object target, string name, object value) { target.GetType().GetField(name, Private).SetValue(target, value); }
    static object Call(object target, string name) { return target.GetType().GetMethod(name, Private).Invoke(target, null); }
    static void Check(bool value, string name) { if (!value) throw new Exception(name); Console.WriteLine("PASS " + name); }
    static Form Form(string type, Settings settings)
    {
        return (Form)Activator.CreateInstance(App.GetType("RdsShadow." + type), new object[] { settings, Path.Combine(Path.GetTempPath(), "rds-unused.json") });
    }
    static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls) { yield return child; foreach (var nested in Descendants(child)) yield return nested; }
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
            var people = new Settings();
            people.People.Add(new Person { Sid = "S-1-5-21-1-2-3-1001", Account = "EXAMPLE\\zeta", Name = "Alpha" });
            people.People.Add(new Person { Sid = "S-1-5-21-1-2-3-1002", Account = "EXAMPLE\\alpha", Name = "Zulu" });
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
                Check(Descendants(form).OfType<Button>().Count() == 3, "Main toolbar contains only connect, refresh and settings");
                var ownRow = grid.Rows.Cast<DataGridViewRow>().Single(r => ((Session)r.Tag).IsCurrent);
                Check(SystemInformation.HighContrast || !ownRow.DefaultCellStyle.BackColor.IsEmpty && Math.Abs(ownRow.DefaultCellStyle.BackColor.R - SystemColors.Window.R) <= 20, "Own session has subtle background");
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
                Set(form, "accountStates", new Dictionary<string, bool?>()); Call(form, "Render");
                Check(grid.Rows[0].Cells[0].InheritedStyle.ForeColor == SystemColors.WindowText, "Unknown account state does not retain disabled colour");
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
            Console.WriteLine("Windows table checks passed."); return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
