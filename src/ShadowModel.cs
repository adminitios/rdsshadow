using System;
using System.Collections.Generic;
using System.Linq;

namespace RdsShadow
{
    public sealed class ShadowEvent
    {
        public int Id, SessionId;
        public DateTime Time;
        public string Admin, Computer;
    }

    public sealed class ShadowSnapshot
    {
        private readonly Dictionary<string, string> connected = new Dictionary<string, string>();
        public string Limitation { get; private set; }
        public ShadowSnapshot(string limitation) { Limitation = limitation; }
        private static string Key(Session s) => s.Sid + ":" + s.Id + ":" + s.Logon?.Ticks;
        public string Describe(Session session)
        {
            string value;
            return session != null && session.State == 0 && connected.TryGetValue(Key(session), out value) ? value : null;
        }
        public static ShadowSnapshot FromEvents(IEnumerable<ShadowEvent> events, IEnumerable<Session> sessions, bool complete)
        {
            var result = new ShadowSnapshot(complete ? null : L.T("История shadow неполна: отсутствие подключения не подтверждено"));
            // Log reader supplies reverse record order; timestamps alone can tie or move backwards.
            var latest = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var descriptions = new Dictionary<string, List<string>>();
            var current = sessions.Where(s => s.Logon.HasValue && s.State == 0).ToDictionary(s => s.Id);
            foreach (var e in events)
            {
                bool control = e.Id == 20506 || e.Id == 20507;
                if (!control && e.Id != 20503 && e.Id != 20504) continue;
                Session session;
                if (!current.TryGetValue(e.SessionId, out session) || e.Time < session.Logon.Value.ToUniversalTime()) continue;
                string pair = e.SessionId + "\n" + e.Admin + "\n" + e.Computer + "\n" + control;
                if (!latest.Add(pair) || e.Id == 20504 || e.Id == 20507) continue;
                string key = Key(session);
                List<string> list;
                if (!descriptions.TryGetValue(key, out list)) descriptions[key] = list = new List<string>();
                list.Add((control ? L.T("Управление: ") : L.T("Просмотр: ")) + e.Admin + " · " + e.Computer);
            }
            foreach (var pair in descriptions) result.connected[pair.Key] = L.T("Shadow по журналу сервера:\n") + string.Join("\n", pair.Value);
            return result;
        }
    }
}
