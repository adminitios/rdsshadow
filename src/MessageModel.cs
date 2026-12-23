using System;
using System.Collections.Generic;
using System.Linq;

namespace RdsShadow
{
    public static class MessageRules
    {
        public static List<Session> Recipients(IEnumerable<Session> sessions, IEnumerable<Person> named, bool all)
        {
            var ids = new HashSet<string>(named.Select(p => p.Sid), StringComparer.OrdinalIgnoreCase);
            return sessions.Where(s => s.Id > 0 && !string.IsNullOrEmpty(s.Sid) && s.Logon.HasValue
                && s.State == 0 && (all || ids.Contains(s.Sid))).GroupBy(s => s.Id).Select(g => g.First()).ToList();
        }
        public static string Check(Session selected, Session fresh)
        {
            if (selected == null || fresh == null) return L.T("Сеанс уже завершён.");
            if (selected.Id <= 0 || string.IsNullOrEmpty(selected.Sid) || selected.Id != fresh.Id
                || selected.Sid != fresh.Sid || !selected.Logon.HasValue || selected.Logon != fresh.Logon)
                return L.T("Сеанс изменился. Обновите список получателей.");
            return fresh.State == 0 ? null : L.T("Пользователь не подключён.");
        }
    }
}
