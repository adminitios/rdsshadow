using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.DirectoryServices;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace RdsShadow
{
    public sealed class AccountRow
    {
        public string Sid { get; set; } = "";
        public string Account { get; set; } = "";
        public string DirectoryName { get; set; } = "";
        public string Name { get; set; } = "";
        public string Source { get; set; } = "";
        public bool? Disabled { get; set; }
    }
    public sealed class AccountResult
    {
        public List<AccountRow> Rows = new List<AccountRow>();
        public string Warning = "";
    }

    internal static class WindowsData
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct SessionEntry { public int Id; public IntPtr Station; public int State; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WtsInfo
        {
            public int State, Id;
            public uint IncomingBytes, OutgoingBytes, IncomingFrames, OutgoingFrames, IncomingCompressedBytes, OutgoingCompressedBytes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Station;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 17)] public string Domain;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 21)] public string User;
            public long Connect, Disconnect, LastInput, Logon, Current;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct User20
        {
            [MarshalAs(UnmanagedType.LPWStr)] public string Name;
            [MarshalAs(UnmanagedType.LPWStr)] public string FullName;
            [MarshalAs(UnmanagedType.LPWStr)] public string Comment;
            public uint Flags, UserId;
        }
        [DllImport("wtsapi32.dll", EntryPoint = "WTSEnumerateSessionsW", SetLastError = true)]
        private static extern bool Enumerate(IntPtr server, int reserved, int version, out IntPtr entries, out int count);
        [DllImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", SetLastError = true)]
        private static extern bool Query(IntPtr server, int session, int infoClass, out IntPtr buffer, out int bytes);
        [DllImport("wtsapi32.dll")] private static extern void WTSFreeMemory(IntPtr memory);
        [DllImport("Netapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int NetUserEnum(string server, int level, int filter, out IntPtr buffer, int preferred,
            out int read, out int total, ref IntPtr resume);
        [DllImport("Netapi32.dll")] private static extern int NetApiBufferFree(IntPtr buffer);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSDisconnectSession(IntPtr server, int sessionId, bool wait);
        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSLogoffSession(IntPtr server, int sessionId, bool wait);

        public static void EndConnection(Session selected, SessionAction action)
        {
            if (action != SessionAction.Disconnect && action != SessionAction.Logoff) throw new ArgumentOutOfRangeException(nameof(action));
            // Validate again on the worker immediately before the native action.
            var fresh = Sessions().FirstOrDefault(s => s.Id == selected.Id);
            string problem = SessionActionGuard.Check(selected, fresh, action);
            if (problem != null) throw new InvalidOperationException(problem);
            bool ok = action == SessionAction.Disconnect ? WTSDisconnectSession(IntPtr.Zero, fresh.Id, true)
                : WTSLogoffSession(IntPtr.Zero, fresh.Id, true);
            if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        private static string QueryText(int id, int kind)
        {
            IntPtr buffer;
            int bytes;
            if (!Query(IntPtr.Zero, id, kind, out buffer, out bytes)) throw new Win32Exception(Marshal.GetLastWin32Error());
            try { return Marshal.PtrToStringUni(buffer) ?? ""; }
            finally { WTSFreeMemory(buffer); }
        }
        private static DateTime? Time(long value)
        {
            if (value <= 0) return null;
            try { return DateTime.FromFileTimeUtc(value); }
            catch (ArgumentOutOfRangeException) { return null; }
        }
        private static string Sid(string domain, string user)
        {
            try { return new NTAccount(domain, user).Translate(typeof(SecurityIdentifier)).Value; }
            catch (IdentityNotMappedException) { return ""; }
        }
        public static List<Session> Sessions()
        {
            if (IntPtr.Size != 8 || Marshal.SizeOf(typeof(WtsInfo)) != 216
                || Marshal.OffsetOf(typeof(WtsInfo), "LastInput").ToInt32() != 192)
                throw new InvalidOperationException(L.T("Неожиданный формат WTS: требуется 64-разрядная Windows."));
            IntPtr entries;
            int count;
            if (!Enumerate(IntPtr.Zero, 0, 1, out entries, out count)) throw new Win32Exception(Marshal.GetLastWin32Error());
            var result = new List<Session>();
            int own;
            using (var process = Process.GetCurrentProcess()) own = process.SessionId;
            try
            {
                for (int i = 0; i < count; i++)
                {
                    var e = (SessionEntry)Marshal.PtrToStructure(IntPtr.Add(entries, i * Marshal.SizeOf(typeof(SessionEntry))), typeof(SessionEntry));
                    if (e.Id == 0 || e.State == 6) continue; // services/listener
                    try
                    {
                        string user = QueryText(e.Id, 5), domain = QueryText(e.Id, 7);
                        if (string.IsNullOrWhiteSpace(user)) continue;
                        IntPtr buffer;
                        int bytes;
                        if (!Query(IntPtr.Zero, e.Id, 24, out buffer, out bytes)) throw new Win32Exception(Marshal.GetLastWin32Error());
                        WtsInfo info;
                        try
                        {
                            if (bytes < Marshal.SizeOf(typeof(WtsInfo))) throw new InvalidOperationException(L.T("Неполные данные WTS для сессии ") + e.Id);
                            info = (WtsInfo)Marshal.PtrToStructure(buffer, typeof(WtsInfo));
                        }
                        finally { WTSFreeMemory(buffer); }
                        // Session can disappear/recycle between queries. Never combine different identities.
                        if (!string.Equals(info.User, user, StringComparison.OrdinalIgnoreCase)
                            || !string.Equals(info.Domain, domain, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException(L.T("Список сессий изменился во время чтения. Повторите обновление."));
                        string sid = Sid(domain, user);
                        if (string.IsNullOrEmpty(sid))
                            throw new InvalidOperationException(L.T("Не удалось определить SID для ") + domain + "\\" + user + L.T(". Проверьте доступ к домену."));
                        result.Add(new Session {
                            Id = e.Id, Account = domain + "\\" + user, Sid = sid, State = info.State,
                            Station = Marshal.PtrToStringUni(e.Station) ?? "", IsCurrent = own == e.Id,
                            LastInput = Time(info.LastInput), Connected = Time(info.Connect), Disconnected = Time(info.Disconnect),
                            Logon = Time(info.Logon), Now = Time(info.Current) ?? DateTime.UtcNow
                        });
                    }
                    catch (Win32Exception ex) when (ex.NativeErrorCode == 7022 || ex.NativeErrorCode == 7007 || ex.NativeErrorCode == 1168)
                    { /* session disappeared while enumerating; next refresh will pick up new sessions */ }
                }
            }
            finally { WTSFreeMemory(entries); }
            return result;
        }

        public static AccountResult Accounts(Settings saved, bool savedOnly = false)
        {
            var result = new AccountResult();
            var rows = new Dictionary<string, AccountRow>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in saved.People)
                rows[p.Sid] = new AccountRow { Sid = p.Sid, Account = p.Account, Name = p.Name, Source = L.T("Сохранённое сопоставление") };
            Action<AccountRow> add = r => {
                if (string.IsNullOrEmpty(r.Sid)) return;
                AccountRow old;
                if (rows.TryGetValue(r.Sid, out old)) r.Name = old.Name;
                rows[r.Sid] = r;
            };
            try
            {
                using (var root = new DirectoryEntry("LDAP://RootDSE"))
                {
                    var dn = Convert.ToString(root.Properties["defaultNamingContext"].Value);
                    if (string.IsNullOrEmpty(dn)) throw new InvalidOperationException(L.T("Домен Active Directory не определён."));
                    using (var directory = new DirectoryEntry("LDAP://" + dn))
                    using (var search = new DirectorySearcher(directory))
                    {
                        search.Filter = "(&(objectCategory=person)(objectClass=user))";
                        if (savedOnly)
                        {
                            if (saved.People.Count == 0) return result;
                            // Restrict status polling to mapped accounts; binary SID filters cannot inject LDAP syntax.
                            search.Filter = "(&(objectCategory=person)(objectClass=user)(|" + string.Concat(saved.People.Select(p => {
                                var id = new SecurityIdentifier(p.Sid); var bytes = new byte[id.BinaryLength]; id.GetBinaryForm(bytes, 0);
                                return "(objectSid=" + string.Concat(bytes.Select(b => "\\" + b.ToString("x2"))) + ")";
                            })) + "))";
                        }
                        search.PageSize = 500;
                        search.ClientTimeout = TimeSpan.FromSeconds(30);
                        search.ServerTimeLimit = TimeSpan.FromSeconds(30);
                        search.PropertiesToLoad.AddRange(new[] { "sAMAccountName", "displayName", "objectSid", "userAccountControl" });
                        using (var found = search.FindAll())
                        foreach (SearchResult entry in found)
                        {
                            if (entry.Properties["objectSid"].Count == 0) continue;
                            var sid = new SecurityIdentifier((byte[])entry.Properties["objectSid"][0], 0);
                            string account;
                            try { account = savedOnly && rows.ContainsKey(sid.Value) ? rows[sid.Value].Account : sid.Translate(typeof(NTAccount)).Value; }
                            catch (IdentityNotMappedException) { account = Convert.ToString(entry.Properties["sAMAccountName"][0]); }
                            bool? disabled = entry.Properties["userAccountControl"].Count > 0 ? (bool?)((Convert.ToInt32(entry.Properties["userAccountControl"][0]) & 2) != 0) : null;
                            add(new AccountRow { Sid = sid.Value, Account = account,
                                DirectoryName = entry.Properties["displayName"].Count > 0 ? Convert.ToString(entry.Properties["displayName"][0]) : "",
                                Disabled = disabled, Source = disabled == true ? L.T("Домен · отключена") : L.T("Домен") });
                        }
                    }
                }
            }
            catch (Exception ex) { result.Warning += "Active Directory: " + ex.Message + " "; }
            try
            {
                IntPtr resume = IntPtr.Zero;
                int status;
                do
                {
                    IntPtr buffer;
                    int read, total;
                    status = NetUserEnum(null, 20, 2, out buffer, 65536, out read, out total, ref resume);
                    try
                    {
                        if (status != 0 && status != 234) throw new Win32Exception(status);
                        for (int i = 0; i < read; i++)
                        {
                            var u = (User20)Marshal.PtrToStructure(IntPtr.Add(buffer, i * Marshal.SizeOf(typeof(User20))), typeof(User20));
                            add(new AccountRow { Sid = Sid(Environment.MachineName, u.Name), Account = Environment.MachineName + "\\" + u.Name,
                                DirectoryName = u.FullName ?? "", Disabled = (u.Flags & 2) != 0, Source = (u.Flags & 2) != 0 ? L.T("Локальная · отключена") : L.T("Локальная") });
                        }
                    }
                    finally { if (buffer != IntPtr.Zero) NetApiBufferFree(buffer); }
                } while (status == 234);
            }
            catch (Exception ex) { result.Warning += L.T("Локальные пользователи: ") + ex.Message + " "; }
            try
            {
                foreach (var s in savedOnly ? new List<Session>() : Sessions())
                    if (!rows.ContainsKey(s.Sid)) add(new AccountRow { Sid = s.Sid, Account = s.Account, Source = L.T("Текущая сессия") });
            }
            catch (Exception ex) { result.Warning += L.T("Сессии: ") + ex.Message; }
            result.Rows = rows.Values.OrderBy(r => r.Account, StringComparer.CurrentCultureIgnoreCase).ToList();
            return result;
        }
    }
}
