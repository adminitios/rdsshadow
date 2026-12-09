using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RdsShadow;

static class Tests
{
    static int checks;
    static void Check(bool ok, string description)
    { if (!ok) throw new Exception(description); checks++; Console.WriteLine("PASS " + description); }
    static void Throws(Action action, string description)
    {
        bool thrown = false;
        try { action(); } catch (Exception) { thrown = true; }
        Check(thrown, description);
    }
    static int Main()
    {
        var now = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
        var s = new Session { Id = 7, Sid = "S-1-5-21-1-2-3-1001", Account = "EXAMPLE\\user01",
            State = 0, Now = now, LastInput = now.AddSeconds(-59), Logon = now.AddHours(-2) };
        Check(StatusTracker.State(s, 1) == "Активен", "Active before idle threshold");
        s.LastInput = now.AddMinutes(-1);
        Check(StatusTracker.State(s, 1) == "Простой", "Idle at exact threshold");
        Check(StatusTracker.State(s, 5) == "Активен", "Custom threshold");
        var tracker = new StatusTracker();
        s.LastInput = now.AddHours(-27).AddMinutes(-4);
        Check(tracker.Describe("7", s, 1, now).Duration == "27:04", "Hours do not wrap at midnight");
        s.State = 4; s.Disconnected = now.AddMinutes(-37);
        Check(tracker.Describe("7", s, 1, now).Duration == "00:37", "Disconnected since server timestamp");
        Check(StatusTracker.State(s, 1) == "Отключился", "Disconnected overrides idle");
        s.Disconnected = null;
        Check(tracker.Describe("7", s, 1, now).Duration.StartsWith("~"), "Unknown timestamp is approximate");
        Check(tracker.Describe("offline", null, 1, now).Duration == "~00:00", "Offline observation starts now");
        Check(tracker.Describe("offline", null, 1, now.AddMinutes(22)).Duration == "~00:22", "Offline observation persists");
        s.State = 0; s.LastInput = now;
        Check(tracker.Describe("7", s, 1, now).Duration == "~00:00", "State transition resets observed duration");
        s.LastInput = null;
        Check(StatusTracker.State(s, 1).Contains("неизвестен"), "Missing input time not reported as idle");
        Check(StatusTracker.Hours(TimeSpan.FromMinutes(-5)) == "00:00", "Negative durations clamped");
        tracker.Retain(new string[0]);
        Check(tracker.Describe("offline", null, 1, now.AddHours(1)).Duration == "~00:00", "Expired observations removed");
        var fresh = new Session { Id = s.Id, Sid = s.Sid, State = 0, Logon = s.Logon };
        Check(ShadowGuard.Check(s, fresh) == null, "Valid same-session shadow");
        fresh.Account = "EXAMPLE\\renamed";
        Check(ShadowGuard.Check(s, fresh) == null, "Rename preserves SID identity");
        fresh.Sid = "S-1-5-21-1-2-3-1002";
        Check(ShadowGuard.Check(s, fresh) != null, "Recycled session for different user blocked");
        fresh.Sid = s.Sid; fresh.Logon = now;
        Check(ShadowGuard.Check(s, fresh) != null, "Recycled session for same user blocked");
        fresh.Logon = s.Logon; fresh.State = 4;
        Check(ShadowGuard.Check(s, fresh) != null, "Disconnected session blocked");
        fresh.State = 0; fresh.IsCurrent = true;
        Check(ShadowGuard.Check(s, fresh) != null, "Own session blocked");
        Check(ShadowGuard.Check(s, null) != null, "Ended session blocked");
        fresh.IsCurrent = false; fresh.Id++;
        Check(ShadowGuard.Check(s, fresh) != null, "Wrong ID blocked");
        fresh.Id = s.Id; fresh.Logon = null;
        Check(ShadowGuard.Check(s, fresh) != null, "Unknown session birth blocked");

        Check(ShadowMode.Arguments(7, 1) == "/shadow:7 /control", "Consent mode never bypasses prompt");
        Check(ShadowMode.Arguments(7, 2) == "/shadow:7 /control /noConsentPrompt", "Explicit no-consent mode");
        Check(ShadowMode.Arguments(7, null) == "/shadow:7 /control", "Unconfigured policy requests consent");
        Check(ShadowMode.Arguments(7, 3) == "/shadow:7", "View mode cannot take control");
        Check(ShadowMode.Arguments(7, 4) == "/shadow:7 /noConsentPrompt", "View without consent stays view-only");
        Throws(() => ShadowMode.Arguments(7, 0), "Disabled policy blocks launching");
        Throws(() => ShadowMode.Arguments(7, 99), "Unknown policy fails closed");
        Throws(() => ShadowMode.Arguments(-1, 2), "Invalid session ID rejected");
        string folder = Path.Combine(Path.GetTempPath(), "rds-shadow-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "settings.json");
            File.WriteAllText(path, "{\"Version\":1,\"IdleMinutes\":1,\"People\":[]}");
            Check(Settings.Load(path).PollSeconds == 15, "Version 1 settings gain default poll interval");
            File.Delete(path);
            foreach (int seconds in Settings.PollChoices)
            {
                var interval = new Settings { PollSeconds = seconds }; interval.Validate();
                Check(interval.PollSeconds == seconds, "Supported polling interval " + seconds);
            }
            Throws(() => new Settings { PollSeconds = 12 }.Validate(), "Unsupported polling interval rejected");
            var settings = Settings.Load(path);
            Check(settings.People.Count == 0 && settings.IdleMinutes == 1, "Clean first launch");
            settings.People.Add(new Person { Sid = s.Sid, Account = "EXAMPLE\\user01", Name = "Тестовый пользователь" });
            settings.Save(path);
            var read = Settings.Load(path);
            Check(read.People[0].Name == "Тестовый пользователь" && read.People[0].Sid == s.Sid, "Unicode and SID round-trip");
            read.People[0].Name = "Тестовое имя"; read.Save(path);
            Check(Settings.Load(path).People[0].Name == "Тестовое имя", "Atomic replacement updates main file");
            Check(Settings.Load(path + ".bak").People[0].Name == "Тестовый пользователь", "Previous valid settings backed up");
            read.People.Clear(); read.Save(path);
            Check(Settings.Load(path).People.Count == 0, "Removing all mappings persisted");
            var editorOne = Settings.Load(path);
            var editorTwo = Settings.Load(path);
            editorOne.PollSeconds = 30; editorOne.Save(path);
            Throws(() => editorTwo.Save(path), "Stale editor cannot overwrite another administrator");
            Check(Settings.Load(path).PollSeconds == 30, "Winning edit retained after conflict");
            var afterConflict = Settings.Load(path);
            afterConflict.PollSeconds = 60; afterConflict.Save(path);
            Check(Settings.Load(path).PollSeconds == 60, "Lock released after conflict");
            Check(afterConflict.Revision == Settings.Load(path).Revision, "Writer revision advances with persisted state");
            var simultaneousOne = Settings.Load(path);
            var simultaneousTwo = Settings.Load(path);
            int accepted = 0, rejected = 0;
            using (var barrier = new Barrier(2))
            {
                Action<Settings> write = edit => {
                    barrier.SignalAndWait();
                    try { edit.Save(path); Interlocked.Increment(ref accepted); }
                    catch (InvalidOperationException) { Interlocked.Increment(ref rejected); }
                };
                Task.WaitAll(Task.Run(() => write(simultaneousOne)), Task.Run(() => write(simultaneousTwo)));
            }
            Check(accepted == 1 && rejected == 1, "Concurrent writers serialize and reject stale edit");
            File.WriteAllText(path, "broken");
            Throws(() => Settings.Load(path), "Corrupt settings rejected instead of silently overwritten");
            read.IdleMinutes = 0;
            Throws(() => read.Save(path), "Invalid idle threshold rejected");
            Check(File.ReadAllText(path) == "broken", "Failed validation leaves original intact");
            read.IdleMinutes = 1; read.Version = 99;
            Throws(() => read.Validate(), "Future config version rejected");
            read.Version = 1;
            read.People.Add(new Person { Sid = s.Sid, Account = "EXAMPLE\\a", Name = "A" });
            read.People.Add(new Person { Sid = s.Sid, Account = "EXAMPLE\\b", Name = "B" });
            Throws(() => read.Validate(), "Duplicate SID rejected");
        }
        finally { Directory.Delete(folder, true); }
        Console.WriteLine(checks + " checks passed.");
        return 0;
    }
}
