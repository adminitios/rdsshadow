using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace RdsShadow
{
    [DataContract]
    public sealed class Person
    {
        [DataMember] public string Sid { get; set; } = "";
        [DataMember] public string Account { get; set; } = "";
        [DataMember] public string Name { get; set; } = "";
    }

    [DataContract]
    public sealed class Settings
    {
        [DataMember] public int Version { get; set; } = 1;
        [DataMember] public int PollSeconds { get; set; } = 15;
        [DataMember] public bool AutoCheckUpdates { get; set; }
        [DataMember] public bool IncludePrereleases { get; set; } = true;
        [DataMember] public long Revision { get; set; }
        [OnDeserializing] private void Defaults(StreamingContext context) { PollSeconds = 15; IncludePrereleases = true; }
        public static readonly int[] PollChoices = { 5, 10, 15, 30, 60 };
        [DataMember] public int IdleMinutes { get; set; } = 1;
        [DataMember] public List<Person> People { get; set; } = new List<Person>();

        public void Validate()
        {
            if (Version != 1 || IdleMinutes < 1 || IdleMinutes > 240 || People == null || !PollChoices.Contains(PollSeconds) || Revision < 0)
                throw new InvalidDataException(L.T("Неверный формат настроек или порог простоя."));
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in People)
                if (p == null || string.IsNullOrWhiteSpace(p.Sid) || !p.Sid.StartsWith("S-1-", StringComparison.Ordinal)
                    || string.IsNullOrWhiteSpace(p.Account) || string.IsNullOrWhiteSpace(p.Name) || !ids.Add(p.Sid))
                    throw new InvalidDataException(L.T("Неверное или повторяющееся сопоставление пользователя."));
        }

        public static Settings Load(string path)
        {
            if (!File.Exists(path)) return new Settings();
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var s = (Settings)new DataContractJsonSerializer(typeof(Settings)).ReadObject(f);
                if (s == null) throw new InvalidDataException(L.T("Пустые настройки."));
                s.Validate();
                return s;
            }
        }

        public void Save(string path)
        {
            Validate();
            using (AcquireLock(path + ".lock"))
            {
            var current = Load(path);
            if (current.Revision != Revision)
                throw new InvalidOperationException(L.T("Настройки изменены другим администратором. Закройте настройки, обновите список и откройте их заново."));
            long previous = Revision;
            Revision = checked(Revision + 1);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    new DataContractJsonSerializer(typeof(Settings)).WriteObject(f, this);
                    f.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
                else File.Move(temp, path);
            }
            catch { Revision = previous; throw; }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            }
        }
        private static FileStream AcquireLock(string path)
        {
            var clock = Stopwatch.StartNew();
            while (true)
            {
                try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException) { if (clock.ElapsedMilliseconds >= 5000) throw; Thread.Sleep(50); }
            }
        }
    }

    public static class ShadowMode
    {
        public static string Arguments(int sessionId, int? mode, bool? control = null)
        {
            if (sessionId <= 0) throw new ArgumentOutOfRangeException(nameof(sessionId));
            if (mode == 0) throw new InvalidOperationException(L.T("Теневой доступ выключен на сервере."));
            if (mode.HasValue && (mode < 0 || mode > 4)) throw new InvalidOperationException(L.T("Неизвестный режим теневого доступа."));
            if (control == true && (mode == 3 || mode == 4))
                throw new InvalidOperationException(L.T("Политика сервера разрешает только просмотр."));
            bool takeControl = control ?? (mode != 3 && mode != 4);
            return "/shadow:" + sessionId + (takeControl ? " /control" : "")
                + (mode == 2 || mode == 4 ? " /noConsentPrompt" : "");
        }
        public static string Describe(int? mode)
        {
            switch (mode)
            {
                case 0: return L.T("Выключен");
                case 1: return L.T("Управление с подтверждением");
                case 2: return L.T("Управление без подтверждения");
                case 3: return L.T("Просмотр с подтверждением");
                case 4: return L.T("Просмотр без подтверждения");
                case null: return L.T("По настройкам Windows (запрос согласия)");
                default: return L.T("Неизвестный режим");
            }
        }
    }

    public sealed class Session
    {
        public int Id;
        public string Sid = "", Account = "", Station = "";
        public int State;
        public DateTime? LastInput, Connected, Disconnected, Logon;
        public DateTime Now;
        public bool IsCurrent;
    }

    public sealed class StatusValue
    {
        public string Text = "", Duration = "", Hint = "";
    }

    public sealed class StatusTracker
    {
        private readonly Dictionary<string, Tuple<string, DateTime>> observed = new Dictionary<string, Tuple<string, DateTime>>();
        public static string Hours(TimeSpan span)
        {
            if (span < TimeSpan.Zero) span = TimeSpan.Zero;
            return ((long)span.TotalHours).ToString("00") + ":" + span.Minutes.ToString("00");
        }
        public static string State(Session s, int idleMinutes)
        {
            if (s == null) return L.T("Нет сессии");
            if (s.State == 4) return L.T("Отключился");
            if (s.State != 0) return L.T("Состояние ") + s.State;
            if (!s.LastInput.HasValue) return L.T("Подключён (простой неизвестен)");
            return s.Now - s.LastInput.Value >= TimeSpan.FromMinutes(idleMinutes) ? L.T("Простой") : L.T("Активен");
        }
        public StatusValue Describe(string key, Session s, int idleMinutes, DateTime now)
        {
            string state = State(s, idleMinutes);
            Tuple<string, DateTime> old;
            if (!observed.TryGetValue(key, out old) || old.Item1 != state)
                observed[key] = old = Tuple.Create(state, now);
            DateTime? since = null;
            string hint = L.T("Время с момента обнаружения статуса этой программой; ~ означает наблюдаемую длительность.");
            if (s != null && state == L.T("Простой"))
            { since = s.LastInput; hint = L.T("Время с последнего ввода пользователя."); }
            else if (s != null && state == L.T("Отключился"))
            { since = s.Disconnected; hint = L.T("Время с отключения RDP-клиента. Сессия остаётся на сервере."); }
            if (!since.HasValue || since > now)
                return new StatusValue { Text = state, Duration = "~" + Hours(now - old.Item2), Hint = L.T("Наблюдаемая длительность: ") + hint };
            return new StatusValue { Text = state, Duration = Hours(now - since.Value), Hint = hint };
        }
        public void Retain(IEnumerable<string> keys)
        {
            var keep = new HashSet<string>(keys);
            foreach (var k in observed.Keys.Where(k => !keep.Contains(k)).ToArray()) observed.Remove(k);
        }
    }

    public static class ShadowGuard
    {
        public static string Check(Session selected, Session fresh) => SessionActionGuard.Check(selected, fresh, SessionAction.Control);
    }

    public enum SessionAction { Control, View, Disconnect, Logoff, Takeover }

    public static class SessionActionGuard
    {
        public static string Check(Session selected, Session fresh, SessionAction action)
        {
            if (!Enum.IsDefined(typeof(SessionAction), action)) return L.T("Неизвестное действие.");
            if (selected == null || fresh == null) return L.T("Сессия уже завершена. Обновите список.");
            if (string.IsNullOrEmpty(selected.Sid) || selected.Sid != fresh.Sid || selected.Id != fresh.Id
                || !selected.Logon.HasValue || selected.Logon != fresh.Logon)
                return L.T("Сессия изменилась. Выберите её заново после обновления.");
            if (fresh.IsCurrent) return L.T("Это ваша собственная сессия.");
            if (fresh.Id <= 0) return L.T("Системный сеанс недоступен.");
            if (action == SessionAction.Takeover && string.Equals(fresh.Station, "console", StringComparison.OrdinalIgnoreCase))
                return L.T("Перехват консольного сеанса не поддерживается Windows.");
            bool allowDisconnected = action == SessionAction.Logoff || action == SessionAction.Takeover;
            if (fresh.State != 0 && !(allowDisconnected && fresh.State == 4)) return L.T("Действие недоступно для текущего состояния сеанса.");
            return null;
        }
    }
    public sealed class AddedPeopleTracker
    {
        private readonly HashSet<string> original;
        private readonly List<string> additions = new List<string>();
        public AddedPeopleTracker(IEnumerable<Person> people) { original = new HashSet<string>(people.Select(p => p.Sid), StringComparer.OrdinalIgnoreCase); }
        public void Record(string sid, string name)
        {
            if (string.IsNullOrEmpty(sid) || original.Contains(sid)) return;
            if (string.IsNullOrWhiteSpace(name)) additions.Remove(sid);
            else if (!additions.Contains(sid)) additions.Add(sid);
        }
        public string Last(IEnumerable<Person> saved)
        {
            var present = new HashSet<string>(saved.Select(p => p.Sid), StringComparer.OrdinalIgnoreCase);
            return additions.LastOrDefault(sid => present.Contains(sid));
        }
    }

}
