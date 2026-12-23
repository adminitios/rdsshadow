using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RdsShadow
{
    internal static class SessionOperations
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CredentialInfo
        {
            public int Size;
            public IntPtr Parent;
            public string Message, Caption;
            public IntPtr Banner;
        }
        [DllImport("credui.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int CredUIPromptForCredentialsW(ref CredentialInfo info, string target, IntPtr context,
            int error, StringBuilder username, int usernameSize, IntPtr password, int passwordSize, ref bool save, int flags);
        [DllImport("wtsapi32.dll", SetLastError = true, ExactSpelling = true)]
        private static extern bool WTSConnectSessionW(int logonId, int targetId, IntPtr password, bool wait);
        [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        private static extern bool WTSSendMessageW(IntPtr server, int session, string title, int titleBytes,
            string message, int messageBytes, int style, int timeout, out int response, bool wait);

        public static async Task Takeover(Form owner, Session selected)
        {
            const int characters = 257;
            IntPtr password = Marshal.AllocHGlobal(characters * 2);
            try
            {
                for (int i = 0; i < characters * 2; i++) Marshal.WriteByte(password, i, 0);
                var info = new CredentialInfo { Size = Marshal.SizeOf(typeof(CredentialInfo)), Parent = owner.Handle,
                    Caption = "RDS Shadow", Message = L.T("Введите пароль пользователя выбранного сеанса: ") + selected.Account };
                var username = new StringBuilder(selected.Account, 513);
                bool save = false;
                // Generic credentials, always show UI, never persist, keep the target username fixed.
                int result = CredUIPromptForCredentialsW(ref info, Environment.MachineName, IntPtr.Zero, 0,
                    username, 513, password, characters, ref save, 0x40000 | 0x80 | 0x2 | 0x100000);
                if (result == 1223) return;
                if (result != 0) throw new Win32Exception(result);
                if (!string.Equals(username.ToString(), selected.Account, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(L.T("Учётная запись не соответствует выбранному сеансу."));
                // The password never becomes a managed string or a command-line argument.
                await Task.Run(() => {
                    var sessions = WindowsData.Sessions();
                    var fresh = sessions.FirstOrDefault(s => s.Id == selected.Id);
                    string problem = SessionActionGuard.Check(selected, fresh, SessionAction.Takeover);
                    if (problem != null) throw new InvalidOperationException(problem);
                    var own = sessions.FirstOrDefault(s => s.IsCurrent);
                    if (own == null || !own.Station.StartsWith("RDP-", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(L.T("Перехват доступен только из вашего RDP-сеанса."));
                    if (!WTSConnectSessionW(fresh.Id, own.Id, password, true))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                });
            }
            finally
            {
                for (int i = 0; i < characters * 2; i++) Marshal.WriteByte(password, i, 0);
                Marshal.FreeHGlobal(password);
            }
        }
        public static int SendMessage(Session selected, string title, string message, int timeout, bool wait)
        {
            var fresh = WindowsData.Sessions().FirstOrDefault(s => s.Id == selected.Id);
            string problem = MessageRules.Check(selected, fresh);
            if (problem != null) throw new InvalidOperationException(problem);
            int response;
            if (!WTSSendMessageW(IntPtr.Zero, fresh.Id, title, checked(title.Length * 2), message,
                checked(message.Length * 2), 0, timeout, out response, wait))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return response;
        }
    }
}
