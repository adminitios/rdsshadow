using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace RdsShadow
{
    internal static class AppPaths
    {
        public static string SharedFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "RdsShadow");
        public static void SecureFolder(string folder)
        {
            for (var d = new DirectoryInfo(Path.GetFullPath(folder)); d != null; d = d.Parent)
                if (d.Exists && (d.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException(L.T("Каталог не должен быть ссылкой: ") + d.FullName);
            var acl = new DirectorySecurity();
            acl.SetAccessRuleProtection(true, false);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            acl.SetOwner(admins);
            foreach (var sid in new[] { admins, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
                acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            if (!Directory.Exists(folder)) Directory.CreateDirectory(folder, acl);
            else Directory.SetAccessControl(folder, acl);
        }
        public static bool IsPortable()
        {
            string root = AppDomain.CurrentDomain.BaseDirectory;
            return File.Exists(Path.Combine(root, "portable.mode"))
                || (!File.Exists(Path.Combine(root, "installed.mode")) && File.Exists(Path.Combine(root, "RdsShadow.settings.json")));
        }
        public static string SettingsFile()
        {
            if (IsPortable()) return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RdsShadow.settings.json");
            SecureFolder(SharedFolder);
            return Path.Combine(SharedFolder, "RdsShadow.settings.json");
        }
    }

    internal class SystemForm : Form
    {
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // DEFAULT leaves rounding to the OS, including its RDP/maximized-window rules.
            int preference = 0;
            try { DwmSetWindowAttribute(Handle, 33, ref preference, sizeof(int)); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
        private static readonly System.Drawing.Icon appIcon = System.Drawing.Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location);
        public SystemForm() { Icon = appIcon; Font = System.Drawing.SystemFonts.MessageBoxFont; AutoScaleMode = AutoScaleMode.Dpi; }
    }

    internal sealed class ConfirmPolicyForm : SystemForm
    {
        private readonly Timer timer = new Timer { Interval = 100 };
        private readonly Stopwatch clock = new Stopwatch();
        private readonly Button ok = new Button { Enabled = false, AutoSize = true };
        public ConfirmPolicyForm(string description)
        {
            Text = L.T("Изменение параметров сервера");
            ClientSize = new System.Drawing.Size(740, 330); FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterParent;
            var text = new Label { Dock = DockStyle.Fill, Padding = new Padding(18), Text =
                L.T("Вы уверены, что хотите установить режим: ") + description + "?\n\n"
                + L.T("Изменение действует на весь сервер и всех администраторов. При включении будет разрешено штатное правило брандмауэра для Shadow.\n\n")
                + L.T("Без подтверждения пользователь не получает запрос согласия. Доменная политика может переопределить локальный режим. Предыдущие параметры сохраняются для восстановления.") };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.RightToLeft };
            var cancel = new Button { Text = L.T("Отмена"), AutoSize = true, DialogResult = DialogResult.Cancel };
            ok.Text = L.T("ОК (5)");
            ok.Click += (s, e) => { if (clock.Elapsed.TotalSeconds >= 5) { DialogResult = DialogResult.OK; Close(); } };
            buttons.Controls.Add(cancel); buttons.Controls.Add(ok); Controls.Add(text); Controls.Add(buttons);
            CancelButton = cancel;
            // No default accept button: Enter cannot accidentally confirm when the countdown ends.
            timer.Tick += (s, e) => {
                int left = Math.Max(0, 5 - (int)clock.Elapsed.TotalSeconds);
                ok.Text = left == 0 ? L.T("ОК") : L.T("ОК (") + left + ")";
                ok.Enabled = left == 0;
                if (left == 0) timer.Stop();
            };
            Shown += (s, e) => { clock.Start(); timer.Start(); cancel.Focus(); };
            FormClosed += (s, e) => timer.Dispose();
        }
    }

    internal static class WindowsPolicy
    {
        private const string Key = @"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services";
        public static int? Read()
        {
            using (var key = Registry.LocalMachine.OpenSubKey(Key))
            {
                object value = key?.GetValue("Shadow");
                if (value == null) return null;
                if (!(value is int)) throw new InvalidOperationException(L.T("Параметр Shadow имеет неизвестный формат."));
                return (int)value;
            }
        }
        public static async Task Apply(int mode)
        {
            if (mode < 0 || mode > 2) throw new ArgumentOutOfRangeException(nameof(mode));
            AppPaths.SecureFolder(AppPaths.SharedFolder);
            // Serialize server-wide writes across administrator sessions. Do not remove the lock file.
            using (var gate = new FileStream(Path.Combine(AppPaths.SharedFolder, "policy.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                string script = @"
$ErrorActionPreference = 'Stop'
$path = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services'
$mode = MODE_VALUE
$key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services')
$oldValue = $null
if ($key) { try { $oldValue = $key.GetValue('Shadow') } finally { $key.Dispose() } }
$had = $null -ne $oldValue
if ($had -and $oldValue -isnot [int]) { throw 'Unknown Shadow registry type.' }
$rule = $null
$oldEnabled = $null
if ($mode -ne 0) {
    $active = @(Get-NetFirewallRule -PolicyStore ActiveStore -Name 'RemoteDesktop-Shadow-In-TCP')
    if ($active.Count -ne 1 -or $active[0].PolicyStoreSourceType -eq 'GroupPolicy') { throw 'Shadow firewall rule is managed or ambiguous. Configure it through Group Policy.' }
    $rule = Get-NetFirewallRule -PolicyStore PersistentStore -Name 'RemoteDesktop-Shadow-In-TCP'
    $oldEnabled = [string]$rule.Enabled
    if ($rule.Direction -ne 'Inbound' -or $rule.Action -ne 'Allow') { throw 'Unexpected Shadow firewall rule.' }
}
$backup = Join-Path $env:ProgramData ('RdsShadow\policy-' + [guid]::NewGuid().ToString('N') + '.json')
@{ HadShadow=$had; Shadow=if($had){$oldValue}else{$null}; FirewallEnabled=if($rule){$oldEnabled}else{$null}; Requested=$mode; TimeUtc=[DateTime]::UtcNow.ToString('o') } | ConvertTo-Json | Set-Content -LiteralPath $backup -Encoding UTF8
try {
    if ($rule) { Set-NetFirewallRule -PolicyStore PersistentStore -Name 'RemoteDesktop-Shadow-In-TCP' -Enabled True }
    New-Item -Path $path -Force | Out-Null
    New-ItemProperty -LiteralPath $path -Name Shadow -Value $mode -PropertyType DWord -Force | Out-Null
    if ((Get-ItemProperty -LiteralPath $path -Name Shadow).Shadow -ne $mode) { throw 'Shadow policy readback failed.' }
    if ($rule) {
        $check = Get-NetFirewallRule -PolicyStore ActiveStore -Name 'RemoteDesktop-Shadow-In-TCP'
        if ($check.Enabled -ne 'True') { throw 'Effective firewall rule is not enabled. Check domain policy.' }
    }
} catch {
    $failure = $_
    try {
        if ($had) { New-ItemProperty -LiteralPath $path -Name Shadow -Value $oldValue -PropertyType DWord -Force | Out-Null }
        else { Remove-ItemProperty -LiteralPath $path -Name Shadow -ErrorAction SilentlyContinue }
        if ($rule) { Set-NetFirewallRule -PolicyStore PersistentStore -Name 'RemoteDesktop-Shadow-In-TCP' -Enabled $oldEnabled }
    } catch { throw ('Rollback failed. Backup: ' + $backup + '. ' + $_.Exception.Message) }
    throw $failure
}
".Replace("MODE_VALUE", mode.ToString(System.Globalization.CultureInfo.InvariantCulture));
                script = "[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)\ntry {\n" + script
                    + "\n} catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }\n";
                var start = new ProcessStartInfo {
                    FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe"),
                    Arguments = "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)),
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
                    StandardErrorEncoding = Encoding.UTF8, StandardOutputEncoding = Encoding.UTF8
                };
                using (var process = Process.Start(start))
                {
                    Task<string> errors = process.StandardError.ReadToEndAsync();
                    Task<string> output = process.StandardOutput.ReadToEndAsync();
                    await Task.Run(() => process.WaitForExit());
                    string error = await errors; await output;
                    if (process.ExitCode != 0) throw new InvalidOperationException(L.T("Параметры не применены. ") + error);
                }
                if (Read() != mode) throw new InvalidOperationException(L.T("Режим изменён внешней политикой. Проверьте GPO."));
            }
        }
    }
}
