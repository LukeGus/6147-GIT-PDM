using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Auth;
using Frc6147.Pdm.Core.Vault;

namespace Frc6147.Pdm.Tests
{
    // Values come from addin/Pdm.Tests/run-tests.sh. Without them these tests are skipped.
    public static class TestEnv
    {
        public static string Get(string name) => Environment.GetEnvironmentVariable("PDM_TEST_" + name);
        public static bool Available => !string.IsNullOrEmpty(Get("TOKEN_A")) && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PDM_SETTINGS"));
        public const string SkipReason = "Integration tests need addin/Pdm.Tests/run-tests.sh (the real Gitea in the CT)";
    }

    // One person on this PC: a profile with a stored sign in and their own clone.
    public sealed class Person : IDisposable
    {
        public string Login { get; }
        public string Token { get; }
        public string Profile { get; }
        public PdmSession Session { get; }
        public Vault V { get; }
        private readonly WindowsTokenStore _store;

        public Person(string login, string token, string tag)
        {
            Login = login;
            Token = token;
            Profile = "itest-" + tag + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            var settings = PdmSettings.LoadDefault();
            if (Log.Folder == null) Log.Init(settings.LogDir, 2, "itest");
            _store = new WindowsTokenStore(Profile, settings.GiteaHost);
            _store.Save(new TokenSet { Login = login, FullName = login, AccessToken = token });
            Session = new PdmSession(settings, Profile, "itest");
            V = Session.OpenVault(new NoCadHost(), Path.Combine(TestEnv.Get("WORK"), "vaults", Profile));
        }

        // No list means every folder downloads (an empty list), like pdm setup.
        public Task Setup(IList<string> folders = null) => VaultSetup.CloneAsync(V, folders ?? new List<string>(), null, CancellationToken.None);

        public void Write(string vaultPath, string text)
        {
            var f = V.Full(vaultPath);
            Directory.CreateDirectory(Path.GetDirectoryName(f));
            File.WriteAllText(f, text);
        }

        public string Read(string vaultPath) => File.ReadAllText(V.Full(vaultPath));
        public bool ReadOnly(string vaultPath) => new FileInfo(V.Full(vaultPath)).IsReadOnly;

        public async Task<string> Git(params string[] args)
        {
            var r = await V.Git.RunAsync(V.Root, args);
            Assert.True(r.Ok, "git " + string.Join(" ", args) + ": " + r.Err);
            return r.Out;
        }

        public void Dispose()
        {
            _store.Delete();
            Session.Dispose();
        }
    }

    [Trait("Category", "Integration")]
    public sealed class VaultFlowTests : IDisposable
    {
        private static readonly CancellationToken Ct = CancellationToken.None;
        private readonly List<Person> _people = new List<Person>();
        private const string Folder = "2027/Robot/Drivetrain/";

        private Person A() => Add(new Person(TestEnv.Get("USER_A"), TestEnv.Get("TOKEN_A"), "a"));
        private Person B() => Add(new Person(TestEnv.Get("USER_B"), TestEnv.Get("TOKEN_B"), "b"));
        private Person Add(Person p) { _people.Add(p); return p; }

        public void Dispose()
        {
            foreach (var p in _people) p.Dispose();
        }

        private static string NewName(string what) =>
            Folder + "6147-27-DT-" + new Random().Next(1000, 9999) + " " + what + " " + Guid.NewGuid().ToString("N").Substring(0, 4) + ".SLDPRT";

        // Adds a new part through a check in, the way a student's first save works.
        private static async Task<string> NewPart(Person p, string what)
        {
            var vp = NewName(what);
            p.Write(vp, "first version of " + vp);
            var r = await p.V.CheckInAsync(new CheckInRequest { Files = { vp }, Comment = "Add " + what }, null, Ct);
            Assert.True(r.Ok, string.Join("\n", r.Problems));
            Assert.False(r.Queued);
            return vp;
        }

        private static void Ok(ActionResult r) =>
            Assert.True(r.Ok, string.Join("\n", r.Problems.Concat(r.OutOfDate).Concat(r.Unsaved).Concat(new[] { r.Message ?? "" })));

        [Fact]
        public async Task FileOverTheLimitIsRefusedBeforeUpload()
        {
            Assert.SkipUnless(TestEnv.Available, TestEnv.SkipReason);
            var a = A();
            await a.Setup();
            Assert.True(a.V.Settings.MaxFileMb > 0);
            var head = await a.Git("ls-remote", "origin", "refs/heads/" + a.V.Settings.Branch);
            var vp = NewName("Too big");
            var full = Path.Combine(a.V.Root, vp.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            using (var f = File.Create(full)) f.SetLength((a.V.Settings.MaxFileMb + 1) * 1024L * 1024L);
            var r = await a.V.CheckInAsync(new CheckInRequest { Files = { vp }, Comment = "Add a big part" }, null, Ct);
            Assert.False(r.Ok);
            Assert.Contains(r.Problems, p => p.Contains("The server takes files up to " + a.V.Settings.MaxFileMb + " MB"));
            Assert.Equal(head, await a.Git("ls-remote", "origin", "refs/heads/" + a.V.Settings.Branch));
            File.Delete(full);
        }

        [Fact]
        public async Task HistoricalBytesSurviveDeleteAndCanBeRestored()
        {
            Assert.SkipUnless(TestEnv.Available, TestEnv.SkipReason);
            var a = A();
            await a.Setup();
            var path = await NewPart(a, "History plate");
            var original = a.Read(path);
            var sha = (await a.Git("rev-parse", "HEAD")).Trim();
            Ok(await a.V.CheckOutAsync(new[] { path }, null, Ct));
            a.Write(path, "second version");
            Ok(await a.V.CheckInAsync(new CheckInRequest { Files = { path }, Comment = "Change the plate", KeepCheckedOut = true }, null, Ct));
            var b = B();
            await b.Setup(new[] { "Library" });
            var copy = await b.V.SnapshotAsync(sha, path, Ct);
            Assert.True(new FileInfo(copy).IsReadOnly);
            Assert.Equal(original, File.ReadAllText(copy));
            Assert.True(VaultPaths.IsLfsPointer(b.V.Full(path)));
            Ok(await a.V.DeleteAsync(path, "Delete test plate", Ct));
            Assert.False(File.Exists(a.V.Full(path)));
            Assert.False(File.Exists(a.V.Full(VaultPaths.MetaFor(path))));
            File.Copy(copy, a.V.Full(path));
            new FileInfo(a.V.Full(path)).IsReadOnly = false;
            Ok(await a.V.CheckInAsync(new CheckInRequest { Files = { path }, Comment = "Restore plate" }, null, Ct));
            Assert.Equal(original, a.Read(path));
        }

        [Fact]
        public async Task FolderRestorePreservesAllFilesAndCardsAndRefusesACollision()
        {
            Assert.SkipUnless(TestEnv.Available, TestEnv.SkipReason);
            var author = A();
            await author.Setup();
            var suffix = Guid.NewGuid().ToString("n").Substring(0, 8);
            var first = Folder + "Folder test " + suffix + "/6147-27-DT-3811 Side pLate.sLDPRT";
            var second = Folder + "Folder test " + suffix + "/6147-27-DT-3812 End Plate.SLDPRT";
            var files = new[] { first, second };
            author.Write(first, "the side");
            author.Write(second, "the end");
            Ok(await author.V.CheckInAsync(new CheckInRequest { Files = files.ToList(), Comment = "Add a folder" }, null, Ct));
            var parent = (await author.Git("rev-parse", "HEAD")).Trim();
            var meta = files.Select(VaultPaths.MetaFor).ToDictionary(p => p, p => author.Read(p));
            Ok(await author.V.CheckOutAsync(files, null, Ct));
            Ok(await author.V.DeleteAsync(files, "Delete a folder", Ct));
            var reader = B();
            await reader.Setup();
            Assert.All(files, p => Assert.False(File.Exists(reader.V.Full(p))));
            reader.Write(second, "keep me");
            await Assert.ThrowsAsync<PdmException>(() => reader.V.RestoreDeletedAsync(files, parent, "Restore a folder", Ct));
            Assert.False(File.Exists(reader.V.Full(first)));
            Assert.Equal("keep me", reader.Read(second));
            File.Delete(reader.V.Full(second));
            Ok(await reader.V.RestoreDeletedAsync(files, parent, "Restore a folder", Ct));
            Assert.Equal("the side", reader.Read(first));
            Assert.Equal("the end", reader.Read(second));
            Assert.All(meta, pair => Assert.Equal(pair.Value, reader.Read(pair.Key)));
            Assert.All(files, p => Assert.True(reader.ReadOnly(p)));
        }

        [Fact]
        public async Task SetupMakesLockableFilesReadOnlyAndUsesOurHelper()
        {
            Assert.SkipUnless(TestEnv.Available, TestEnv.SkipReason);
            var a = A();
            await a.Setup();
            var vp = await NewPart(a, "Setup Plate");
            Assert.True(File.Exists(a.V.Full(".pdm/meta/" + vp + ".json")), "meta file written");

            var b = B();
            await b.Setup();
            Assert.True(b.ReadOnly(vp), "a fresh clone keeps lockable files read-only");
            Assert.False(VaultPaths.IsLfsPointer(b.V.Full(vp)));
            Assert.Equal("first version of " + vp, b.Read(vp));
            var helper = await b.Git("config", "--get-all", "credential.helper");
            Assert.Contains("pdm.exe' --profile '" + b.Profile + "' credential", helper);
            Assert.Equal("true", (await b.Git("config", "--get", "lfs." + b.V.Settings.RepoUrl + "/info/lfs.locksverify")).Trim());
            var st = await b.V.StatusAsync(true, Ct);
            Assert.True(st.Online);
            Assert.Equal(StatusKind.UpToDate, st.Get(vp).Kind);

            // Running setup again on the same clone only repairs settings.
            await b.Setup();
        }

        [Fact]
        public async Task PickedFoldersLeaveOtherFilesAsPointers()
        {
            Assert.SkipUnless(TestEnv.Available, TestEnv.SkipReason);
            var a = A();
            await a.Setup();
            var vp = await NewPart(a, "Folder Plate");
            var b = B();
            await b.Setup(new[] { "Library" });
            Assert.True(VaultPaths.IsLfsPointer(b.V.Full(vp)));
            Assert.Equal(StatusKind.NotDownloaded, (await b.V.StatusAsync(false, Ct)).Get(vp).Kind);
            Assert.Equal(new[] { "Library" }, await VaultSetup.PickedFoldersAsync(b.V, Ct));
            await VaultSetup.SetFoldersAsync(b.V, new List<string>(), null, Ct);
            Assert.False(VaultPaths.IsLfsPointer(b.V.Full(vp)));
        }

        [Fact]
        public async Task CheckOutIsRefusedWhenSomeoneElseHasIt()
        {
            Assert.SkipUnless(TestEnv.Available, TestEnv.SkipReason);
            var a = A();
            await a.Setup();
            var vp = await NewPart(a, "Locked Plate");
            Assert.True(a.ReadOnly(vp));
            Ok(await a.V.CheckOutAsync(new[] { vp }, null, Ct));
            Assert.False(a.ReadOnly(vp));

            var b = B();
            await b.Setup();
            var r = await b.V.CheckOutAsync(new[] { vp }, null, Ct);
            Assert.Single(r.Problems);
            Assert.Contains(a.Login + " has " + VaultPaths.FileName(vp) + " checked out since", r.Problems[0]);
            Assert.True(b.ReadOnly(vp));
            var st = await b.V.StatusAsync(false, Ct);
            Assert.Equal(StatusKind.CheckedOutByOther, st.Get(vp).Kind);
            Assert.Equal(a.Login + " has this checked out", st.Get(vp).Words);

            Ok(await a.V.UndoCheckOutAsync(new[] { vp }, null, Ct));
            Ok(await b.V.CheckOutAsync(new[] { vp }, null, Ct));
            Ok(await b.V.UndoCheckOutAsync(new[] { vp }, null, Ct));
        }

        [Fact]
        public async Task CheckInThenGetLatestOnAnotherPc()
        {
            Assert.SkipUnless(TestEnv.Available, TestEnv.SkipReason);
            var a = A();
            await a.Setup();
            var vp = await NewPart(a, "Round Trip Plate");
            var b = B();
            await b.Setup();

            Ok(await a.V.CheckOutAsync(new[] { vp }, null, Ct));
            Assert.Equal(StatusKind.CheckedOutByMe, (await a.V.StatusAsync(false, Ct)).Get(vp).Kind);
            a.Write(vp, "second version");
            var ci = await a.V.CheckInAsync(new CheckInRequest { Files = { vp }, Comment = "Make it thicker" }, null, Ct);
            Ok(ci);
            Assert.NotNull(ci.Commit);
            Assert.Equal(PreviewQueue.LfsOid(a.V.Full(vp)), await a.V.LfsOidAtHeadAsync(vp, Ct));
            Assert.True(a.ReadOnly(vp), "read-only again after check in");
            Assert.DoesNotContain(await a.V.LocksAsync(Ct), l => l.Path == vp);
            Assert.Contains("Make it thicker", await a.Git("log", "-1", "--format=%s"));
            Assert.Equal(a.Login + "@" + a.V.Settings.UserEmailDomain, (await a.Git("log", "-1", "--format=%ae")).Trim());

            Assert.Equal(StatusKind.OutOfDate, (await b.V.StatusAsync(true, Ct)).Get(vp).Kind);
            var get = await b.V.GetLatestAsync(null, Ct);
            Ok(get);
            Assert.Contains(vp, get.Done);
            Assert.Equal("second version", b.Read(vp));
            Assert.True(b.ReadOnly(vp));
            Assert.Equal(StatusKind.UpToDate, (await b.V.StatusAsync(true, Ct)).Get(vp).Kind);
            Assert.Equal("You already have the latest files.", (await b.V.GetLatestAsync(null, Ct)).Message);
        }

        [Fact]
        public async Task OutOfDateCheckOutIsRefused()
        {
            Assert.SkipUnless(TestEnv.Available, TestEnv.SkipReason);
            var a = A();
            await a.Setup();
            var vp = await NewPart(a, "Stale Plate");
            var b = B();
            await b.Setup();
            Ok(await a.V.CheckOutAsync(new[] { vp }, null, Ct));
            a.Write(vp, "newer");
            Ok(await a.V.CheckInAsync(new CheckInRequest { Files = { vp }, Comment = "Newer" }, null, Ct));

            var r = await b.V.CheckOutAsync(new[] { vp }, null, Ct);
            Assert.Equal(new[] { vp }, r.OutOfDate);
            Assert.DoesNotContain(await b.V.LocksAsync(Ct), l => l.Path == vp);
            Ok(await b.V.GetLatestAsync(null, Ct));
            Ok(await b.V.CheckOutAsync(new[] { vp }, null, Ct));
            Assert.Equal("newer", b.Read(vp));
            Ok(await b.V.UndoCheckOutAsync(new[] { vp }, null, Ct));
        }

        [Fact]
        public async Task UndoPutsTheFileBackReadOnly()
        {
            Assert.SkipUnless(TestEnv.Available, TestEnv.SkipReason);
            var a = A();
            await a.Setup();
            var vp = await NewPart(a, "Undo Plate");
            Ok(await a.V.CheckOutAsync(new[] { vp }, null, Ct));
            a.Write(vp, "a mistake");
            Assert.Equal(StatusKind.CheckedOutByMe, (await a.V.StatusAsync(false, Ct)).Get(vp).Kind);
            Assert.True((await a.V.StatusAsync(false, Ct)).Get(vp).Modified);
            Ok(await a.V.UndoCheckOutAsync(new[] { vp }, null, Ct));
            Assert.Equal("first version of " + vp, a.Read(vp));
            Assert.True(a.ReadOnly(vp));
            Assert.DoesNotContain(await a.V.LocksAsync(Ct), l => l.Path == vp);
        }

        [Fact]
        public async Task PushOfSomeoneElsesFileIsStoppedWithAPlainMessage()
        {
            Assert.SkipUnless(TestEnv.Available, TestEnv.SkipReason);
            var a = A();
            await a.Setup();
            var vp = await NewPart(a, "Hook Plate");
            Ok(await a.V.CheckOutAsync(new[] { vp }, null, Ct));
            var b = B();
            await b.Setup();
            var before = await b.Git("rev-parse", "HEAD");

            async Task<ActionResult> SneakIn(string text)
            {
                new FileInfo(b.V.Full(vp)).IsReadOnly = false;
                b.Write(vp, text);
                await b.Git("add", "--", vp);
                await b.Git("commit", "-q", "-m", "sneaky");
                return await b.V.SendQueuedAsync(null, Ct);
            }

            // git-lfs on the PC stops it first (locksverify on).
            var r1 = await SneakIn("by B");
            Assert.Contains(r1.Problems, p => p.StartsWith("Your check-in was stopped.") &&
                                               p.Contains(VaultPaths.FileName(vp) + " is checked out by " + a.Login + "."));
            Assert.Equal(before, await b.Git("rev-parse", "HEAD"));
            Assert.Equal("by B", b.Read(vp));

            // Without that, the server hook stops it.
            await b.Git("config", "lfs." + b.V.Settings.RepoUrl + "/info/lfs.locksverify", "false");
            await b.Git("restore", "--", vp);
            var r2 = await SneakIn("by B again");
            Assert.Contains(r2.Problems, p => p.StartsWith("Your check-in was stopped. Nothing was changed on the server.") &&
                                               p.Contains("is checked out by " + a.Login));
            Assert.Equal(before, await b.Git("rev-parse", "HEAD"));
            Assert.Equal(before, await a.Git("ls-remote", "origin", "refs/heads/" + a.V.Settings.Branch).ContinueWith(t => t.Result.Split('\t')[0] + "\n"));

            await b.Git("restore", "--", vp);
            Ok(await a.V.UndoCheckOutAsync(new[] { vp }, null, Ct));
        }

        [Fact]
        public async Task OfflineCheckInWaitsAndGoesLater()
        {
            Assert.SkipUnless(TestEnv.Available, TestEnv.SkipReason);
            var a = A();
            await a.Setup();
            var vp = await NewPart(a, "Offline Plate");
            Ok(await a.V.CheckOutAsync(new[] { vp }, null, Ct));
            var url = (await a.Git("config", "--get", "remote.origin.url")).Trim();
            await a.Git("config", "remote.origin.url", "http://127.0.0.1:9/nowhere/vault.git");

            a.Write(vp, "made offline");
            var ci = await a.V.CheckInAsync(new CheckInRequest { Files = { vp }, Comment = "Offline change" }, null, Ct);
            Assert.True(ci.Queued, ci.Message + string.Join("\n", ci.Problems));
            Assert.False(a.V.Online);
            Assert.True(File.Exists(OfflineQueue.FileIn(a.V.Root)));
            var st = await a.V.StatusAsync(false, Ct);
            Assert.Equal(StatusKind.WaitingToCheckIn, st.Get(vp).Kind);
            Assert.Equal(1, st.QueuedCheckIns);

            await a.Git("config", "remote.origin.url", url);
            Ok(await a.V.SendQueuedAsync(null, Ct));
            Assert.True(a.V.Online);
            Assert.False(File.Exists(OfflineQueue.FileIn(a.V.Root)));
            Assert.DoesNotContain(await a.V.LocksAsync(Ct), l => l.Path == vp);
            Assert.True(a.ReadOnly(vp));

            var b = B();
            await b.Setup();
            Assert.Equal("made offline", b.Read(vp));
        }

        [Fact]
        public async Task QueuedCheckInStopsIfItsCheckoutWasReleased()
        {
            Assert.SkipUnless(TestEnv.Available, TestEnv.SkipReason);
            var a = A();
            await a.Setup();
            var path = await NewPart(a, "Released Checkout");
            Ok(await a.V.CheckOutAsync(new[] { path }, null, Ct));
            var lockId = (await a.V.LocksAsync(Ct)).Single(l => l.Path == path).Id;
            var url = (await a.Git("config", "--get", "remote.origin.url")).Trim();
            await a.Git("config", "remote.origin.url", "http://127.0.0.1:9/nowhere/vault.git");
            a.Write(path, "unsent changes");
            Assert.True((await a.V.CheckInAsync(new CheckInRequest { Files = { path }, Comment = "Offline edit" }, null, Ct)).Queued);
            await a.Git("config", "remote.origin.url", url);
            var peer = A();
            await peer.Setup();
            await peer.Git("lfs", "unlock", "--id", lockId);
            var rejected = await a.V.SendQueuedAsync(null, Ct);
            Assert.Contains(rejected.Problems, problem => problem.Contains("changed before this check in was sent"));
            Assert.Equal("unsent changes", a.Read(path));
            Assert.Single(OfflineQueue.Load(a.V.Root).Entries);
            await peer.V.GetLatestAsync(null, Ct);
            Assert.StartsWith("first version", peer.Read(path));
        }

        [Fact]
        public async Task TwoPeopleCheckInCloseTogether()
        {
            Assert.SkipUnless(TestEnv.Available, TestEnv.SkipReason);
            var a = A();
            await a.Setup();
            var fa = await NewPart(a, "Left Plate");
            var fb = await NewPart(a, "Right Plate");
            var b = B();
            await b.Setup();
            Ok(await a.V.CheckOutAsync(new[] { fa }, null, Ct));
            Ok(await b.V.CheckOutAsync(new[] { fb }, null, Ct));
            a.Write(fa, "left by A");
            b.Write(fb, "right by B");
            Ok(await a.V.CheckInAsync(new CheckInRequest { Files = { fa }, Comment = "Left" }, null, Ct));
            // B is now behind; the check in puts B's change on top of A's.
            Ok(await b.V.CheckInAsync(new CheckInRequest { Files = { fb }, Comment = "Right" }, null, Ct));
            Assert.Equal("Left", (await b.Git("log", "-1", "--format=%s", "HEAD~1")).Trim());
            Ok(await a.V.GetLatestAsync(null, Ct));
            Assert.Equal("right by B", a.Read(fb));
            Assert.Equal("left by A", b.Read(fa));
        }

        [Fact]
        public async Task KeepCheckedOutKeepsTheLock()
        {
            Assert.SkipUnless(TestEnv.Available, TestEnv.SkipReason);
            var a = A();
            await a.Setup();
            var vp = await NewPart(a, "Keep Plate");
            Ok(await a.V.CheckOutAsync(new[] { vp }, null, Ct));
            a.Write(vp, "keep going");
            Ok(await a.V.CheckInAsync(new CheckInRequest { Files = { vp }, Comment = "Halfway", KeepCheckedOut = true }, null, Ct));
            Assert.Contains(await a.V.LocksAsync(Ct), l => l.Path == vp && l.Owner == a.Login);
            Assert.False(a.ReadOnly(vp));
            var r = await a.V.CheckInAsync(new CheckInRequest { Files = { vp }, Comment = "No change" }, null, Ct);
            Ok(r);
            Assert.Contains(r.Notes, n => n.Contains("Nothing changed"));
            Assert.DoesNotContain(await a.V.LocksAsync(Ct), l => l.Path == vp);
        }

        [Fact]
        public async Task CheckInRefusesFilesYouDoNotHold()
        {
            Assert.SkipUnless(TestEnv.Available, TestEnv.SkipReason);
            var a = A();
            await a.Setup();
            var vp = await NewPart(a, "Not Mine Plate");
            var r = await a.V.CheckInAsync(new CheckInRequest { Files = { vp }, Comment = "x" }, null, Ct);
            Assert.Contains(r.Problems, p => p.Contains("is not checked out by you"));
            var empty = await a.V.CheckInAsync(new CheckInRequest { Files = { vp }, Comment = " " }, null, Ct);
            Assert.Contains(empty.Problems, p => p.Contains("Write a short comment"));
        }

        [Fact]
        public async Task CredentialHelperAnswersAndLogsHoldNoTokens()
        {
            Assert.SkipUnless(TestEnv.Available, TestEnv.SkipReason);
            var a = A();
            await a.Setup();
            var host = new Uri(a.V.Settings.GiteaUrl).Authority;
            var psi = new ProcessStartInfo(Environment.GetEnvironmentVariable("PDM_EXE"), "--profile " + a.Profile + " credential get")
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            };
            using (var p = Process.Start(psi))
            {
                p.StandardInput.Write("protocol=" + new Uri(a.V.Settings.GiteaUrl).Scheme + "\nhost=" + host + "\n\n");
                p.StandardInput.Close();
                var outText = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                Assert.Equal(0, p.ExitCode);
                Assert.Contains("username=" + a.Login + "\n", outText);
                Assert.Contains("password=" + a.Token + "\n", outText);
            }
            var logs = Path.Combine(TestEnv.Get("WORK"), "logs");
            Assert.True(Directory.Exists(logs));
            foreach (var f in Directory.GetFiles(logs))
            {
                string text;
                using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sr = new StreamReader(fs)) text = sr.ReadToEnd();
                Assert.DoesNotContain(TestEnv.Get("TOKEN_A"), text);
                Assert.DoesNotContain(TestEnv.Get("TOKEN_B"), text);
            }
        }
    }
}
