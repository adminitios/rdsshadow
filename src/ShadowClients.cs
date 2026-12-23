using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Linq;

namespace RdsShadow
{
    internal static class ShadowClients
    {
        internal const string Log = "Microsoft-Windows-TerminalServices-RemoteConnectionManager/Operational";
        // Read the target server's log, including connections made from other computers.
        // Permission-granted events are NOT connection-start or consent-pending events.
        public static ShadowSnapshot Read(List<Session> sessions)
        {
            try
            {
                using (var configuration = new EventLogConfiguration(Log))
                    if (!configuration.IsEnabled) return new ShadowSnapshot(L.T("Журнал shadow отключён"));
                var active = sessions.Where(s => s.Logon.HasValue && s.State == 0).ToList();
                if (active.Count == 0) return new ShadowSnapshot(null);
                DateTime since = active.Count == 0 ? DateTime.UtcNow : active.Min(s => s.Logon.Value).ToUniversalTime();
                string time = since.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture);
                var query = new EventLogQuery(Log, PathType.LogName,
                    "*[System[(EventID=20503 or EventID=20504 or EventID=20506 or EventID=20507 or EventID=256) and TimeCreated[@SystemTime >= '" + time + "']]]") { ReverseDirection = true };
                var events = new List<ShadowEvent>();
                var clock = Stopwatch.StartNew();
                using (var reader = new EventLogReader(query))
                {
                    while (true)
                    {
                        if (events.Count >= 8192 || clock.Elapsed > TimeSpan.FromSeconds(3))
                            return new ShadowSnapshot(L.T("История shadow слишком велика для полного чтения"));
                        using (var record = reader.ReadEvent(TimeSpan.FromSeconds(1)))
                        {
                            if (record == null) break;
                            if (record.Id == 256) break; // RDS restart invalidates earlier connections.
                            if (!record.TimeCreated.HasValue || record.Properties.Count != 4)
                                return new ShadowSnapshot(L.T("Неизвестный формат событий shadow"));
                            events.Add(new ShadowEvent {
                                Id = record.Id, Time = record.TimeCreated.Value.ToUniversalTime(),
                                Admin = Convert.ToString(record.Properties[0].Value, CultureInfo.InvariantCulture),
                                Computer = Convert.ToString(record.Properties[1].Value, CultureInfo.InvariantCulture),
                                SessionId = Convert.ToInt32(record.Properties[3].Value, CultureInfo.InvariantCulture)
                            });
                        }
                    }
                }
                // An overwritten or cleared history cannot establish absence of earlier connections.
                bool complete;
                using (var reader = new EventLogReader(new EventLogQuery(Log, PathType.LogName)))
                using (var first = reader.ReadEvent(TimeSpan.FromSeconds(1)))
                    complete = first != null && first.TimeCreated.HasValue && first.TimeCreated.Value.ToUniversalTime() <= since;
                return ShadowSnapshot.FromEvents(events, active, complete);
            }
            catch (Exception ex) when (ex is EventLogException || ex is UnauthorizedAccessException
                || ex is System.Security.SecurityException || ex is FormatException || ex is OverflowException)
            { return new ShadowSnapshot(L.T("Журнал shadow недоступен или имеет неизвестный формат")); }
        }
    }
}
