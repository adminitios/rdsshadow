using System.Linq;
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
        Check(ShadowMode.Arguments(7, 2, false) == "/shadow:7 /noConsentPrompt", "Explicit view never requests control");
        Check(ShadowMode.Arguments(7, 1, false) == "/shadow:7", "View respects consent");
        Throws(() => ShadowMode.Arguments(7, 3, true), "Explicit control rejects view-only policy");
        fresh.Logon = s.Logon; fresh.State = 4;
        Check(SessionActionGuard.Check(s, fresh, SessionAction.Logoff) == null, "Logoff allowed for disconnected session");
        Check(SessionActionGuard.Check(s, fresh, SessionAction.Takeover) == null, "Takeover allowed for disconnected session");
        Check(SessionActionGuard.Check(s, fresh, SessionAction.Disconnect) != null, "Disconnect requires connected session");
        fresh.Station = "console";
        Check(SessionActionGuard.Check(s, fresh, SessionAction.Takeover) != null, "Console takeover rejected");
        fresh.Station = "RDP-Tcp#1"; fresh.State = 0;
        foreach (SessionAction action in Enum.GetValues(typeof(SessionAction)))
        {
            Check(SessionActionGuard.Check(s, fresh, action) == null, "Valid session for " + action);
            fresh.IsCurrent = true;
            Check(SessionActionGuard.Check(s, fresh, action) != null, "Own session rejected for " + action);
            fresh.IsCurrent = false; fresh.Logon = now;
            Check(SessionActionGuard.Check(s, fresh, action) != null, "Recycled session rejected for " + action);
            fresh.Logon = s.Logon;
        }
        Check(UpdateRules.ParseTag("v1.2.3") == new Version(1,2,3), "Release version parsed");
        foreach (string tag in new[] { null, "1.2.3", "v1.2", "v1.2.3.4", "v1.2.3-beta", "v1.2.3\n" })
            Check(UpdateRules.ParseTag(tag) == null, "Malformed version rejected");
        var release = new PublicRelease { Tag = "v1.3.0", Assets = new System.Collections.Generic.List<ReleaseAsset> {
            new ReleaseAsset { Name = "RdsShadow-1.3.0-setup.exe", Size = 100, Url = UpdateRules.Repository + "/releases/download/v1.3.0/RdsShadow-1.3.0-setup.exe" },
            new ReleaseAsset { Name = "SHA256SUMS.txt", Size = 100, Url = UpdateRules.Repository + "/releases/download/v1.3.0/SHA256SUMS.txt" }
        }};
        Check(UpdateRules.Select(new[] { release }, new Version(1,2,0,0), false).Version == new Version(1,3,0), "Newer release selected");
        Check(UpdateRules.Select(new[] { release }, new Version(1,3,0,0), false) == null, "Same version not reinstalled");
        Check(UpdateRules.Select(new[] { release }, new Version(2,0,0), false) == null, "No downgrade");
        release.Prerelease = true;
        Check(UpdateRules.Select(new[] { release }, new Version(1,2,0), false) == null, "Preview excluded from stable channel");
        Check(UpdateRules.Select(new[] { release }, new Version(1,2,0), true) != null, "Preview channel opt-in");
        release.Draft = true;
        Check(UpdateRules.Select(new[] { release }, new Version(1,2,0), true) == null, "Draft never installed");
        release.Draft = false;
        string url = release.Assets[0].Url; release.Assets[0].Url = "https://example.com/setup.exe";
        Throws(() => UpdateRules.Select(new[] { release }, new Version(1,2,0), true), "Foreign installer source blocked");
        release.Assets[0].Url = url; release.Assets.Add(release.Assets[0]);
        Throws(() => UpdateRules.Select(new[] { release }, new Version(1,2,0), true), "Duplicate installer blocked");
        release.Assets.RemoveAt(2); release.Assets[0].Size = 100000000;
        Throws(() => UpdateRules.Select(new[] { release }, new Version(1,2,0), true), "Oversize installer blocked");
        string digest = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
        Check(UpdateRules.Checksum(digest + "  app.exe\r\n", "app.exe") == digest, "Checksum exact filename parsed");
        Throws(() => UpdateRules.Checksum(digest + "  other.exe", "app.exe"), "Wrong checksum filename rejected");
        Throws(() => UpdateRules.Checksum(digest + "  app.exe\n" + digest + "  app.exe", "app.exe"), "Ambiguous checksum rejected");
        using (var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("abc"))) Check(UpdateRules.HashMatches(stream, digest), "Known SHA256 vector");
        using (var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("changed"))) Check(!UpdateRules.HashMatches(stream, digest), "Tampered download rejected");
        foreach (string address in new[] { "http://github.com/x", "https://github.com.evil.example/x", "https://user@github.com/x", "https://github.com:444/x", "https://example.com/x" })
            Check(!UpdateRules.AllowedDownloadRedirect(new Uri(address)), "Unsafe redirect blocked");
        Check(UpdateRules.AllowedDownloadRedirect(new Uri("https://release-assets.githubusercontent.com/file")), "GitHub release CDN allowed");
        var existingPerson = new Person { Sid = "S-1-5-21-1-2-3-2001", Name = "Existing" };
        var addedA = new Person { Sid = "S-1-5-21-1-2-3-2002", Name = "First" };
        var addedB = new Person { Sid = "S-1-5-21-1-2-3-2003", Name = "Second" };
        var additions = new AddedPeopleTracker(new[] { existingPerson });
        additions.Record(existingPerson.Sid, "Renamed");
        Check(additions.Last(new[] { existingPerson }) == null, "Rename does not select a new person");
        additions.Record(addedA.Sid, addedA.Name); additions.Record(addedB.Sid, addedB.Name);
        Check(additions.Last(new[] { addedB, existingPerson, addedA }) == addedB.Sid, "Last addition follows edit order, not sorting");
        additions.Record(addedA.Sid, "Edited again");
        Check(additions.Last(new[] { addedA, addedB }) == addedB.Sid, "Renaming an addition does not reorder additions");
        additions.Record(addedB.Sid, " ");
        Check(additions.Last(new[] { addedA }) == addedA.Sid, "Removed addition falls back to remaining new person");
        additions.Record(addedA.Sid, "");
        Check(additions.Last(new Person[0]) == null, "Deletion-only result has no added selection");
        additions.Record(addedB.Sid, "Again");
        Check(additions.Last(new[] { addedB }) == addedB.Sid, "Re-added person is selected");
        Check(additions.Last(new Person[0]) == null, "Unsaved addition never selected");
        string folder = Path.Combine(Path.GetTempPath(), "rds-shadow-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "settings.json");
            File.WriteAllText(path, "{\"Version\":1,\"IdleMinutes\":1,\"People\":[]}");
            Check(Settings.Load(path).PollSeconds == 15, "Version 1 settings gain default poll interval");
            Check(!Settings.Load(path).AutoCheckUpdates && Settings.Load(path).IncludePrereleases, "Old settings have explicit update defaults");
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
            settings.AutoCheckUpdates = true; settings.IncludePrereleases = false;
            settings.Save(path);
            var read = Settings.Load(path);
            Check(read.AutoCheckUpdates && !read.IncludePrereleases, "Update preferences persist");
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
        var shadowNow = DateTime.UtcNow;
        var shadowSession = new Session { Id = 42, Sid = "S-1-5-21-1-2-3-42", State = 0, Logon = shadowNow.AddHours(-1) };
        var shadowA = new ShadowEvent { Id = 20506, SessionId = 42, Time = shadowNow, Admin = "admin-a", Computer = "PC-A" };
        var shadowB = new ShadowEvent { Id = 20503, SessionId = 42, Time = shadowNow, Admin = "admin-b", Computer = "PC-B" };
        var stopA = new ShadowEvent { Id = 20507, SessionId = 42, Time = shadowNow, Admin = "admin-a", Computer = "PC-A" };
        var shadow = ShadowSnapshot.FromEvents(new[] { shadowB, shadowA }, new[] { shadowSession }, true);
        Check(shadow.Describe(shadowSession).Contains("admin-a") && shadow.Describe(shadowSession).Contains("admin-b"), "Multiple administrators from different computers detected");
        shadow = ShadowSnapshot.FromEvents(new[] { stopA, shadowB, shadowA }, new[] { shadowSession }, true);
        Check(!shadow.Describe(shadowSession).Contains("admin-a") && shadow.Describe(shadowSession).Contains("admin-b"), "Stopping one administrator preserves another connection");
        shadow = ShadowSnapshot.FromEvents(new[] { stopA, shadowA }, new[] { shadowSession }, true);
        Check(shadow.Describe(shadowSession) == null, "Stopped connection not highlighted");
        shadow = ShadowSnapshot.FromEvents(new[] { shadowA, stopA }, new[] { shadowSession }, true);
        Check(shadow.Describe(shadowSession) != null, "Reconnect with identical timestamp respects record order");
        shadowSession.Logon = shadowNow.AddSeconds(1);
        Check(shadow.Describe(shadowSession) == null && ShadowSnapshot.FromEvents(new[] { shadowA }, new[] { shadowSession }, true).Describe(shadowSession) == null, "Reused ID does not inherit historic shadow");
        shadowSession.Logon = shadowNow.AddHours(-1);
        shadowA.Id = 20510;
        Check(ShadowSnapshot.FromEvents(new[] { shadowA }, new[] { shadowSession }, true).Describe(shadowSession) == null, "Permission granted is not an established connection or pending consent");
        Check(ShadowSnapshot.FromEvents(new ShadowEvent[0], new[] { shadowSession }, false).Limitation != null, "Incomplete history explicitly unknown");
        shadowSession.State = 4;
        Check(shadow.Describe(shadowSession) == null, "Disconnected session loses shadow highlight");
        var recipientNow = DateTime.UtcNow;
        var mapped = new[] { new Person { Sid = "S-1-5-21-1-2-3-7", Name = "Mapped", Account = "EXAMPLE\\a" } };
        var targets = new[] {
            new Session { Id = 7, Sid = mapped[0].Sid, State = 0, Logon = recipientNow, IsCurrent = true },
            new Session { Id = 8, Sid = mapped[0].Sid, State = 0, Logon = recipientNow },
            new Session { Id = 9, Sid = "S-1-5-21-1-2-3-9", State = 0, Logon = recipientNow },
            new Session { Id = 10, Sid = mapped[0].Sid, State = 4, Logon = recipientNow },
            new Session { Id = 0, Sid = "S-1-5-18", State = 0, Logon = recipientNow }
        };
        Check(MessageRules.Recipients(targets, mapped, false).Select(t => t.Id).SequenceEqual(new[] { 7, 8 }), "Named broadcast includes every active mapped session, including own, without service or disconnected sessions");
        Check(MessageRules.Recipients(targets, mapped, true).Select(t => t.Id).SequenceEqual(new[] { 7, 8, 9 }), "Server broadcast includes active unnamed users");
        Check(MessageRules.Check(targets[0], targets[0]) == null, "Sending to own session is allowed");
        Check(MessageRules.Check(targets[0], null) != null, "Ended message recipient rejected");
        var recycled = new Session { Id = 7, Sid = targets[0].Sid, State = 0, Logon = recipientNow.AddMinutes(1) };
        Check(MessageRules.Check(targets[0], recycled) != null, "Reused message recipient ID rejected even for same SID");
        Check(L.Count == 201 && L.Codes.Length == 10, "Complete ten-language resource set");
        Check(L.Resolve("de-DE") == "de" && L.Resolve("pt-PT") == "pt-BR" && L.Resolve("zh-CN") == "zh-Hans" && L.Resolve("ar-SA") == "en", "System language matching and English fallback");
        foreach (var code in L.Codes)
        {
            L.Current = code;
            Check(L.Keys.All(k => !string.IsNullOrWhiteSpace(L.T(k))), "All resources present for " + code);
            Check(L.T("Отключить сеанс") != L.T("Выйти из системы") && L.T("Перехватить сеанс") != L.T("Управление"), "Distinct session action labels for " + code);
            Check(L.T("Техническая поддержка: support@itios.ru").Contains("support@itios.ru"), "Support address unchanged for " + code);
        }
        L.Current = "ru";
        Console.WriteLine(checks + " checks passed.");
        return 0;
    }
}
