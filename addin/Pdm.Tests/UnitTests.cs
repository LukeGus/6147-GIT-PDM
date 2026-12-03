using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Auth;
using Frc6147.Pdm.Core.Git;
using Frc6147.Pdm.Core.Portal;
using Frc6147.Pdm.Core.Vault;

namespace Frc6147.Pdm.Tests
{
    public static class Repo
    {
        public static string Root
        {
            get
            {
                var d = new DirectoryInfo(AppContext.BaseDirectory);
                while (d != null && !Directory.Exists(Path.Combine(d.FullName, "vault-seed"))) d = d.Parent;
                return d?.FullName ?? throw new InvalidOperationException("Repo root not found");
            }
        }

        // A folder that looks like a vault: settings and schemas from the seed, season filled in.
        public static string FakeVault()
        {
            var dir = Path.Combine(Path.GetTempPath(), "pdm-unit-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            var pdm = Path.Combine(dir, ".pdm", "schema");
            Directory.CreateDirectory(pdm);
            var seed = Path.Combine(Root, "vault-seed", "content", ".pdm");
            var settings = File.ReadAllText(Path.Combine(seed, "settings.json")).Replace("@SEASON@", "2027")
                .Replace("@LIBRARY_SUBSYSTEM@", "LB").Replace("@LIBRARY_FOLDER@", "Library")
                .Replace("@FIELD_KOP_SUBSYSTEM@", "FK").Replace("@FIELD_KOP_FOLDER@", "02 Field and KoP");
            File.WriteAllText(Path.Combine(dir, ".pdm", "settings.json"), settings);
            foreach (var f in Directory.GetFiles(Path.Combine(seed, "schema"))) File.Copy(f, Path.Combine(pdm, Path.GetFileName(f)));
            foreach (var subsystem in JsonNode.Parse(settings)["subsystems"].AsArray())
                Directory.CreateDirectory(Path.Combine(dir, (string)subsystem["folder"]));
            return dir;
        }
    }

    public class StatusMergeTests
    {
        private static StatusInputs Inputs() => new StatusInputs
        {
            Me = "luke",
            LockableExts = new HashSet<string>(new[] { "sldprt", "sldasm" }, StringComparer.OrdinalIgnoreCase),
            Tracked = new List<string> { "a/One.SLDPRT", "a/Two.SLDPRT", "a/Three.SLDPRT", "a/Four.SLDPRT", "a/Five.SLDPRT", "a/README.txt", ".pdm/settings.json" },
        };

        [Fact]
        public void EveryStateComesOut()
        {
            var i = Inputs();
            i.Local.Add(new StatusEntry { Code = "M", Path = "a/One.SLDPRT" });
            i.Local.Add(new StatusEntry { Code = "?", Path = "a/New.SLDPRT" });
            i.Server.Add(new StatusEntry { Code = "M", Path = "a/Two.SLDPRT" });
            i.Server.Add(new StatusEntry { Code = "D", Path = "a/Three.SLDPRT" });
            i.Server.Add(new StatusEntry { Code = "A", Path = "a/Brand.SLDPRT" });
            i.Locks.Add(new LockInfo { Path = "a/One.SLDPRT", Owner = "Luke" });
            i.Locks.Add(new LockInfo { Path = "a/Four.SLDPRT", Owner = "cayden" });
            i.Portal["a/Five.SLDPRT"] = new PortalFileState { State = "Released", Revision = "B" };
            i.Pointers.Add("a/Five.SLDPRT");
            var m = StatusMerge.Merge(i);

            Assert.Equal(StatusKind.CheckedOutByMe, m["a/One.SLDPRT"].Kind);
            Assert.Equal("Checked out by you, changed", m["a/One.SLDPRT"].Words);
            Assert.Equal(StatusKind.OutOfDate, m["a/Two.SLDPRT"].Kind);
            Assert.Equal("Newer version on the server", m["a/Two.SLDPRT"].Words);
            Assert.Equal(StatusKind.DeletedOnServer, m["a/Three.SLDPRT"].Kind);
            Assert.Equal(StatusKind.CheckedOutByOther, m["a/Four.SLDPRT"].Kind);
            Assert.Equal("cayden has this checked out", m["a/Four.SLDPRT"].Words);
            Assert.Equal(StatusKind.Released, m["a/Five.SLDPRT"].Kind);
            Assert.Equal("Released, rev B", m["a/Five.SLDPRT"].Words);
            Assert.Equal(StatusKind.New, m["a/New.SLDPRT"].Kind);
            Assert.Equal(StatusKind.OutOfDate, m["a/Brand.SLDPRT"].Kind);
            Assert.True(m["a/Brand.SLDPRT"].NewOnServer);
            Assert.False(m.ContainsKey("a/README.txt"));
            Assert.False(m.ContainsKey(".pdm/settings.json"));
        }

        [Fact]
        public void PlainFilesAreUpToDateOrNotDownloaded()
        {
            var i = Inputs();
            i.Pointers.Add("a/Two.SLDPRT");
            i.Portal["a/Three.SLDPRT"] = new PortalFileState { State = "Revising" };
            var m = StatusMerge.Merge(i);
            Assert.Equal(StatusKind.UpToDate, m["a/One.SLDPRT"].Kind);
            Assert.Equal("Up to date", m["a/One.SLDPRT"].Words);
            Assert.Equal(StatusKind.NotDownloaded, m["a/Two.SLDPRT"].Kind);
            Assert.Equal(StatusKind.Revising, m["a/Three.SLDPRT"].Kind);
        }

        [Fact]
        public void MyLockOnAFileNotDownloadedHereIsNotOnThisPc()
        {
            var i = Inputs();
            i.Server.Add(new StatusEntry { Code = "A", Path = "a/Brand.SLDPRT" });
            i.Locks.Add(new LockInfo { Path = "a/Brand.SLDPRT", Owner = "luke" });
            i.Locks.Add(new LockInfo { Path = "a/One.SLDPRT", Owner = "luke" });
            i.Local.Add(new StatusEntry { Code = "D", Path = "a/Two.SLDPRT" });
            var m = StatusMerge.Merge(i);
            Assert.Equal(StatusKind.CheckedOutByMe, m["a/Brand.SLDPRT"].Kind);
            Assert.True(m["a/Brand.SLDPRT"].NotOnThisPc);
            Assert.False(m["a/One.SLDPRT"].NotOnThisPc);
            Assert.False(m["a/Two.SLDPRT"].NotOnThisPc);
        }

        [Fact]
        public void QueuedBeatsMineAndOthersBeatEverything()
        {
            var i = Inputs();
            i.Locks.Add(new LockInfo { Path = "a/One.SLDPRT", Owner = "luke" });
            i.Queued.Add("a/One.SLDPRT");
            i.Locks.Add(new LockInfo { Path = "a/Two.SLDPRT", Owner = "sam" });
            i.Server.Add(new StatusEntry { Code = "M", Path = "a/Two.SLDPRT" });
            var m = StatusMerge.Merge(i);
            Assert.Equal(StatusKind.WaitingToCheckIn, m["a/One.SLDPRT"].Kind);
            Assert.Equal(StatusKind.CheckedOutByOther, m["a/Two.SLDPRT"].Kind);
        }

        [Fact]
        public void ParsesPorcelainV2()
        {
            var z = "1 .M N... 100644 100644 100644 aaa bbb a/One Part.SLDPRT\0" +
                    "1 A. N... 000000 100644 100644 000 bbb a/Added.SLDPRT\0" +
                    "2 R. N... 100644 100644 100644 aaa bbb R100 a/New Name.SLDPRT\0a/Old Name.SLDPRT\0" +
                    "? a/Untracked file.SLDASM\0";
            var e = StatusMerge.ParsePorcelainV2(z);
            Assert.Equal(4, e.Count);
            Assert.Equal("M", e[0].Code);
            Assert.Equal("a/One Part.SLDPRT", e[0].Path);
            Assert.Equal("A", e[1].Code);
            Assert.Equal("R", e[2].Code);
            Assert.Equal("a/New Name.SLDPRT", e[2].Path);
            Assert.Equal("a/Old Name.SLDPRT", e[2].OldPath);
            Assert.Equal("?", e[3].Code);
            Assert.Equal("a/Untracked file.SLDASM", e[3].Path);
        }

        [Fact]
        public void ParsesNameStatus()
        {
            var e = StatusMerge.ParseNameStatus("M\0a/x.SLDPRT\0D\0a/gone.SLDPRT\0R100\0a/old.SLDPRT\0a/new.SLDPRT\0A\0a/add.SLDPRT\0");
            Assert.Equal(new[] { "M", "D", "R", "A" }, e.Select(x => x.Code));
            Assert.Equal("a/new.SLDPRT", e[2].Path);
            Assert.Equal("a/old.SLDPRT", e[2].OldPath);
        }

        [Fact]
        public void ParsesLocksBothShapes()
        {
            var list = StatusMerge.ParseLocks("[{\"id\":\"1\",\"path\":\"a/x.SLDPRT\",\"owner\":{\"name\":\"cayden\"},\"locked_at\":\"2026-11-20T10:00:00Z\"}]");
            Assert.Single(list);
            Assert.Equal("cayden", list[0].Owner);
            Assert.Equal(2026, list[0].LockedAt.Year);
            var v = StatusMerge.ParseLocks("{\"ours\":[{\"id\":\"1\",\"path\":\"a\",\"owner\":{\"name\":\"me\"}}],\"theirs\":[{\"id\":\"2\",\"path\":\"b\",\"owner\":{\"name\":\"you\"}}]}");
            Assert.Equal(new[] { "me", "you" }, v.Select(x => x.Owner));
            Assert.Empty(StatusMerge.ParseLocks(""));
        }
    }

    public class HookMessageTests
    {
        [Fact]
        public void PullsTheServerMessageOutOfPushOutput()
        {
            var err = "Enumerating objects: 5, done.\nremote: \nremote: Your check-in was stopped. Nothing was changed on the server.\n" +
                      "remote:   Bracket.SLDPRT is checked out by cayden. Ask cayden to check it in first.\n" +
                      "remote: Your changes are still on your computer.\nremote: \nTo http://x/y.git\n ! [remote rejected] HEAD -> main (pre-receive hook declined)\n";
            var m = HookMessage.From(err);
            Assert.StartsWith("Your check-in was stopped.", m);
            Assert.Contains("Bracket.SLDPRT is checked out by cayden.", m);
            Assert.Contains("Your changes are still on your computer.", m);
            Assert.DoesNotContain("remote rejected", m);
            Assert.Null(HookMessage.From("everything fine"));
        }

        [Fact]
        public void ReadsGitLfsLockRefusal()
        {
            var err = "Unable to push locked files:\n* 2027/Robot/Drivetrain/Plate.SLDPRT - cayden\nERROR: Cannot update locked files.\nerror: failed to push some refs";
            var m = HookMessage.FromLfs(err);
            Assert.Contains("Plate.SLDPRT is checked out by cayden. Ask cayden to check it in first.", m);
        }

        [Fact]
        public void KnowsWhenSomeonePushedFirst()
        {
            Assert.True(HookMessage.IsBehind(" ! [rejected]        HEAD -> main (fetch first)\n"));
            Assert.False(HookMessage.IsBehind("remote: Your check-in was stopped.\n ! [remote rejected] HEAD -> main"));
        }
    }

    public class PathTests
    {
        [Fact]
        public void LockableExtensionsFromGitattributes()
        {
            var text = File.ReadAllText(Path.Combine(Repo.Root, "vault-seed", "content", ".gitattributes"));
            var e = VaultPaths.LockableExtensions(text);
            foreach (var x in new[] { "sldprt", "sldasm", "slddrw", "step", "x_t", "3mf", "glb", "zip" }) Assert.Contains(x, e);
            Assert.DoesNotContain("json", e);
            Assert.True(VaultPaths.IsLockable(e, "a/b/Part.sldPRT"));
            Assert.False(VaultPaths.IsLockable(e, "a/README.txt"));
        }

        [Fact]
        public void VaultPathsAndKinds()
        {
            Assert.Equal("2027/Robot/x y.SLDPRT", VaultPaths.ToVault(@"C:\6147 Vault", @"c:\6147 vault\2027\Robot\x y.SLDPRT"));
            Assert.Null(VaultPaths.ToVault(@"C:\6147 Vault", @"C:\6147 Vault2\x.SLDPRT"));
            Assert.Null(VaultPaths.ToVault(@"C:\6147 Vault", @"D:\x.SLDPRT"));
            Assert.Equal(@"C:\6147 Vault\2027\x.SLDPRT", VaultPaths.ToFull(@"C:\6147 Vault", "2027/x.SLDPRT"));
            Assert.Equal("assembly", VaultPaths.Kind("x.SldAsm"));
            Assert.Equal("other", VaultPaths.Kind("x.step"));
            Assert.Equal(".pdm/meta/2027/x.SLDPRT.json", VaultPaths.MetaFor("2027/x.SLDPRT"));
            Assert.True(VaultPaths.IsHidden("Library/README.txt"));
            Assert.True(VaultPaths.IsHidden("a/~$Part.SLDPRT"));
            Assert.False(VaultPaths.IsHidden("a/Part.SLDPRT"));
        }

        [Fact]
        public void FetchIncludeRoundTrip()
        {
            var v = VaultPaths.FetchInclude(new[] { "Library", @"2027\Robot\Drivetrain\", "Library" });
            Assert.Equal("Library,Library/**,2027/Robot/Drivetrain,2027/Robot/Drivetrain/**", v);
            Assert.Equal(new[] { "Library", "2027/Robot/Drivetrain" }, VaultPaths.FoldersFromFetchInclude(v));
            Assert.Equal("", VaultPaths.FetchInclude(new string[0]));
            Assert.Throws<PdmException>(() => VaultPaths.FetchInclude(new[] { "a,b" }));
        }

        [Fact]
        public void PointerFilesAreSpotted()
        {
            var f = Path.GetTempFileName();
            File.WriteAllText(f, "version https://git-lfs.github.com/spec/v1\noid sha256:abc\nsize 12\n");
            Assert.True(VaultPaths.IsLfsPointer(f));
            File.WriteAllBytes(f, new byte[] { 1, 2, 3 });
            Assert.False(VaultPaths.IsLfsPointer(f));
            File.Delete(f);
        }

        [Fact]
        public void FallbackWhenMainPathIsNotWritable()
        {
            var s = new PdmSettings { VaultPath = @"Z:\no\such\drive\6147 Vault", VaultFallback = @"%TEMP%\6147 Vault" };
            var (path, note) = VaultSetup.ChoosePath(s);
            // From %TEMP% itself, which can be a short 8.3 path (GitHub runners).
            Assert.Equal(Path.Combine(System.Environment.ExpandEnvironmentVariables("%TEMP%").TrimEnd('\\'), "6147 Vault"), path.TrimEnd('\\'));
            Assert.Contains("does not let you", note);
        }

        [Fact]
        public void HelperCommandQuotesPathsWithSpaces()
        {
            Assert.Equal("!'C:/Users/A B/AppData/Local/6147 PDM/pdm.exe' --profile 'default' credential",
                VaultSetup.HelperCommand("default", @"C:\Users\A B\AppData\Local\6147 PDM\pdm.exe"));
        }
    }

    public class DataCardTests
    {
        [Fact]
        public void DrawingUsesModelNumberAndSubsystemFolder()
        {
            Assert.Equal("Robot/DT/6147-27-DT-0104 Plate.SLDDRW", DesignRules.NamedFile("Robot/DT", "6147-27-DT-0104", " Plate ", "drawing"));
            Assert.Throws<PdmException>(() => DesignRules.NamedFile("Robot/DT", "6147-27-DT-0104", "../Bad", "part"));
        }

        [Fact]
        public void HistoryResolvesTheOtherVaultRootWithoutMixingPartsWithTheSameName()
        {
            var paths = new[] { "Library/Plate.SLDPRT", "Robot/Plate.SLDPRT" };
            Assert.Equal(paths[1], Vault.HistoricalReference(@"D:\Student\6147 Vault\Robot\Plate.SLDPRT", @"C:\6147 Vault", paths));
            Assert.Throws<PdmException>(() => Vault.HistoricalReference(@"D:\Lost\Plate.SLDPRT", @"C:\6147 Vault", paths));
        }

        [Fact]
        public void MoveNamesTheParentLockOwner()
        {
            var status = new FileStatus { Path = "Frame.SLDASM", Lock = new LockInfo { Owner = "Sam" } };
            Assert.Contains("Sam has Frame.SLDASM", Assert.Throws<PdmException>(() => DesignRules.CheckMove(status)).Message);
            status.LockMine = true;
            DesignRules.CheckMove(status);
        }

        [Fact]
        public void CopyIncludesIntermediateParentsAndKeepsOtherPartsShared()
        {
            var graph = new Dictionary<string,List<string>>
            {
                ["Frame"] = new List<string> { "Left", "Right" },
                ["Left"] = new List<string> { "Plate", "Bolt" },
                ["Right"] = new List<string> { "Bolt" }
            };
            Assert.Equal(new[] { "Frame", "Left", "Plate" }, DesignRules.CopySet("Frame", new[] { "Plate" }, graph));
        }
        [Fact]
        public void SubsystemAssemblyNoticeStartsAtThreeDays()
        {
            var now = DateTimeOffset.UtcNow;
            var folder = _rules.Subsystems.First().Folder;
            var picked = new List<string> { folder };
            var file = new FileStatus { Path = folder + "/Frame.SLDASM", Lock = new LockInfo { Owner = "Sam", LockedAt = now.AddDays(-3) } };
            Assert.Null(file.Notice(false, _rules, picked, now.AddSeconds(-1)));
            Assert.Contains("Sam", file.Notice(false, _rules, picked, now));
            Assert.Null(file.Notice(false, _rules, new List<string> { "Library" }, now));
            file.LockMine = true;
            Assert.Null(file.Notice(false, _rules, picked, now));
            file.OutOfDate = true;
            Assert.Contains("newer version", file.Notice(true, _rules, picked, now));
        }
        private readonly VaultRules _rules = VaultRules.Load(Repo.FakeVault());

        [Fact]
        public void ReleaseUsesVaultLettersAndChecksEveryConfiguration()
        {
            Assert.Equal("A", _rules.Revisions.Next(null));
            Assert.Equal("J", _rules.Revisions.Next("H"));
            Assert.Equal("AA", _rules.Revisions.Next("Y"));
            Assert.Contains("Machined", _rules.Lists["Process"]);
            var path = _rules.Subsystems[1].Folder + "/6147-27-DT-0104 Plate.SLDPRT";
            var file = DataCard.Fill(_rules, path, new Dictionary<string,string>(), "Sam");
            file["Revision"] = "A";
            var configs = new List<KeyValuePair<string, IDictionary<string,string>>>
            {
                new KeyValuePair<string, IDictionary<string,string>>("Thin", new Dictionary<string,string> { ["Material"] = "HDPE", ["Process"] = "Machined" }),
                new KeyValuePair<string, IDictionary<string,string>>("Thick", new Dictionary<string,string> { ["Material"] = "HDPE" })
            };
            Assert.Empty(DataCard.Check(_rules, path, file, configs));
            Assert.Contains("Thick", Assert.Single(DataCard.Check(_rules, path, file, configs, true)));
            configs[1].Value["Process"] = "3D print";
            Assert.Empty(DataCard.Check(_rules, path, file, configs, true));
        }

        [Fact]
        public void FillsNumberNameDesignerSubsystem()
        {
            var p = "2027/Robot/Drivetrain/6147-27-DT-0104 Bracket.SLDPRT";
            var f = DataCard.Fill(_rules, p, new Dictionary<string, string>(), "Luke G");
            Assert.Equal("6147-27-DT-0104", f["Number"]);
            Assert.Equal("Bracket", f["Name"]);
            Assert.Equal("Luke G", f["Designer"]);
            Assert.Equal("DT", f["Subsystem"]);
            var none = DataCard.Fill(_rules, p, new Dictionary<string, string>(f), "Luke G");
            Assert.Empty(none);
        }

        [Fact]
        public void ChecksRequiredFieldsAndNumber()
        {
            var p = "2027/Robot/Drivetrain/6147-27-DT-0104 Bracket.SLDPRT";
            var ok = new Dictionary<string, string> { ["Number"] = "6147-27-DT-0104", ["Name"] = "Bracket", ["Designer"] = "L", ["Subsystem"] = "DT" };
            Assert.Empty(DataCard.Check(_rules, p, ok, null));
            var wrong = new Dictionary<string, string>(ok) { ["Number"] = "6147-27-DT-0105" };
            Assert.Contains(DataCard.Check(_rules, p, wrong, null), x => x.Contains("must start with its number 6147-27-DT-0105"));
            var bad = new Dictionary<string, string>(ok) { ["Number"] = "12-34" };
            Assert.Contains(DataCard.Check(_rules, p, bad, null), x => x.Contains("does not look like 6147-27-DT-0104"));
            var empty = new Dictionary<string, string>(ok) { ["Name"] = " " };
            Assert.Contains(DataCard.Check(_rules, p, empty, null), x => x.EndsWith("fill in Name."));
            var noNumber = DataCard.Check(_rules, "2027/Robot/Bracket.SLDPRT", new Dictionary<string, string>(), null);
            Assert.Contains(noNumber, x => x.Contains("must start with a part number"));
        }
    }

    public class MetaTests
    {
        [Fact]
        public void BuiltMetaMatchesTheSchemaAndTheGoodExample()
        {
            var v = Repo.FakeVault();
            var p = "2027/Robot/Drivetrain/6147-27-DT-0104 Bracket.SLDPRT";
            var info = new CadInfo
            {
                SwVersion = 2026,
                Properties = new Dictionary<string, string> { ["Number"] = "6147-27-DT-0104", ["Name"] = "Bracket", ["Designer"] = "Cayden" },
                Configurations = { new CadConfiguration { Name = "Default", Properties = { ["Material"] = "6061-T6", ["Process"] = "CNC router" }, Mass = 0.084, Material = "6061-T6" } },
                Mass = 0.084,
                Material = "6061-T6",
            };
            var meta = MetaFile.Build(p, "6147-27-DT-0104", 2026, info, v);
            Assert.Null(MetaFile.Write(v, p, meta));
            var written = File.ReadAllText(Path.Combine(v, ".pdm", "meta", "2027", "Robot", "Drivetrain", "6147-27-DT-0104 Bracket.SLDPRT.json"));
            Assert.DoesNotContain("\r", written);
            var good = JsonNode.Parse(File.ReadAllText(Path.Combine(Repo.Root, "vault-seed", "tests", "meta-good", "part.json")));
            Assert.True(JsonNode.DeepEquals(good, JsonNode.Parse(written)), written);
        }

        [Fact]
        public void AssemblyReferencesUseVaultPathsAndQuantity()
        {
            var v = Repo.FakeVault();
            var p = "2027/Robot/Drivetrain/6147-27-DT-0100 Gearbox.SLDASM";
            var info = new CadInfo { SwVersion = 2026 };
            info.References.Add(new CadReference { FullPath = Path.Combine(v, "2027", "Robot", "Drivetrain", "6147-27-DT-0101 Plate.SLDPRT"), Configuration = "Default", Quantity = 2 });
            info.References.Add(new CadReference { FullPath = @"D:\Outside\x.SLDPRT", Quantity = 1 });
            var meta = MetaFile.Build(p, "6147-27-DT-0100", 2026, info, v);
            Assert.Null(MetaFile.Check(v, p, meta));
            var refs = meta["references"].AsArray();
            Assert.Single(refs);
            Assert.Equal("2027/Robot/Drivetrain/6147-27-DT-0101 Plate.SLDPRT", (string)refs[0]["path"]);
            Assert.Equal(2, (int)refs[0]["quantity"]);
        }

        [Fact]
        public void DrawingsHaveNoConfigurationsOrQuantity()
        {
            var v = Repo.FakeVault();
            var p = "2027/Robot/Drivetrain/6147-27-DT-0104 Bracket.SLDDRW";
            var info = new CadInfo { SwVersion = 2026, Configurations = { new CadConfiguration { Name = "Sheet1" } } };
            info.References.Add(new CadReference { FullPath = Path.Combine(v, "2027", "Robot", "Drivetrain", "6147-27-DT-0104 Bracket.SLDPRT"), Quantity = 1 });
            var meta = MetaFile.Build(p, "6147-27-DT-0104", 2026, info, v);
            Assert.Null(MetaFile.Check(v, p, meta));
            Assert.Empty(meta["configurations"].AsArray());
            Assert.Null(meta["references"][0]["quantity"]);
        }

        [Fact]
        public void BadMetaIsRefused()
        {
            var v = Repo.FakeVault();
            var meta = MetaFile.Build("a/x.SLDPRT", null, 1900, null, v);
            Assert.NotNull(MetaFile.Check(v, "a/x.SLDPRT", meta));
        }
    }

    public class AuthTests
    {
        [Fact]
        public void PkceChallengeIsS256OfVerifier()
        {
            // Example from RFC 7636 appendix B.
            Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", Pkce.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
            var v = Pkce.Verifier();
            Assert.InRange(v.Length, 43, 128);
            Assert.DoesNotContain("=", v);
        }

        [Fact]
        public void RedirectGetsThePort()
        {
            Assert.Equal("http://127.0.0.1:53682/callback", Pkce.RedirectWithPort("http://127.0.0.1/callback", 53682));
        }

        [Fact]
        public async Task LoopbackServerReadsTheCallback()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            var wait = LoopbackServer.WaitForCallbackAsync(l, CancellationToken.None);
            using (var http = new System.Net.Http.HttpClient())
            {
                var page = await http.GetStringAsync("http://127.0.0.1:" + port + "/callback?code=abc%20d&state=s1");
                Assert.Contains("You are signed in", page);
            }
            var q = await wait;
            l.Stop();
            Assert.Equal("abc d", q["code"]);
            Assert.Equal("s1", q["state"]);
        }

        [Fact]
        public void CredentialHelperOnlyAnswersForOurServer()
        {
            var s = new PdmSettings { GiteaUrl = "https://git.example.org/", PortalUrl = "https://pdm.example.org/", Repo = "vault" };
            var store = new MemoryTokenStore(new TokenSet { Login = "cayden", AccessToken = "tok123" });
            var auth = new AuthService(s, store, new System.Net.Http.HttpClient());
            var ours = CredentialHelper.Parse(new StringReader("protocol=https\nhost=git.example.org\n\n"));
            var answer = CredentialHelper.Answer("get", ours, s, auth);
            Assert.Contains("username=cayden\n", answer);
            Assert.Contains("password=tok123\n", answer);
            Assert.Contains("protocol=https\n", answer);
            var plain = CredentialHelper.Parse(new StringReader("protocol=http\nhost=git.example.org\n\n"));
            Assert.Equal("", CredentialHelper.Answer("get", plain, s, auth));
            var other = CredentialHelper.Parse(new StringReader("protocol=https\nhost=github.com\n"));
            Assert.Equal("", CredentialHelper.Answer("get", other, s, auth));
            Assert.Equal("", CredentialHelper.Answer("store", ours, s, auth));
        }

        [Fact]
        public void MovedServerIsTheSameVaultOnANewAddress()
        {
            const string now = "https://git.example.org/frc6147/vault.git";
            Assert.True(Core.Vault.VaultSetup.IsMovedServer("http://10.10.10.11:3000/frc6147/vault.git", now));
            Assert.True(Core.Vault.VaultSetup.IsMovedServer("http://10.10.10.11:3000/frc6147/vault", now));
            Assert.False(Core.Vault.VaultSetup.IsMovedServer(now, now));
            Assert.False(Core.Vault.VaultSetup.IsMovedServer("http://10.10.10.11:3000/frc6147/other.git", now));
            Assert.False(Core.Vault.VaultSetup.IsMovedServer("", now));
        }

        [Fact]
        public void ExpiredTokenWithoutRefreshNeedsSignIn()
        {
            var s = new PdmSettings { GiteaUrl = "http://127.0.0.1:9/", PortalUrl = "http://127.0.0.1:9/", Repo = "vault" };
            var store = new MemoryTokenStore(new TokenSet { Login = "a", AccessToken = "x", ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-5) });
            var auth = new AuthService(s, store, new System.Net.Http.HttpClient());
            Assert.Throws<SignInNeededException>(() => auth.GetValidAsync(CancellationToken.None).GetAwaiter().GetResult());
        }

        [Fact]
        public void WindowsCredentialStoreRoundTrip()
        {
            var store = new WindowsTokenStore("unit-" + Guid.NewGuid().ToString("N").Substring(0, 8), "example.invalid");
            try
            {
                store.Save(new TokenSet { Login = "cayden", FullName = "Cayden Wiederanders", AccessToken = new string('a', 900), RefreshToken = new string('r', 900), ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) });
                var t = store.Load();
                Assert.Equal("cayden", t.Login);
                Assert.Equal(900, t.AccessToken.Length);
                Assert.Equal(900, t.RefreshToken.Length);
            }
            finally { store.Delete(); }
            Assert.Null(store.Load());
        }
    }

    public class LogAndWordsTests
    {
        [Fact]
        public void ScrubRemovesSecrets()
        {
            var s = Log.Scrub("Authorization: Bearer abc.def password=hunter2 https://cayden:tok@git.example.org/x access_token\":\"eyJabc.eyJdef.sig\"");
            Assert.DoesNotContain("abc.def", s);
            Assert.DoesNotContain("hunter2", s);
            Assert.DoesNotContain("cayden:tok", s);
            Assert.DoesNotContain("eyJabc", s);
            Assert.Contains("git.example.org/x", s);
        }

        [Fact]
        public void ProgressWords()
        {
            Assert.Equal("Getting the file list, 45%", Core.Vault.ProgressWords.FromGit("Receiving objects:  45% (123/273)"));
            var p = Core.Vault.ProgressWords.FromLfs("download 12/40 1048576/4194304 a/b.SLDPRT", "Downloading");
            Assert.Equal("Downloading 0 of 40 files", p.Text);
            Assert.Equal(0, p.Done);
            Assert.Equal("Downloading 1 of 1 file", Core.Vault.ProgressWords.FromLfs("download 1/1 1/1 x", "Downloading").Text);
        }

        [Fact]
        public void LfsTallyCountsFinishedFilesOnly()
        {
            // Parallel transfers and retries make the index in each line jump around, even past the total.
            var t = new Core.Vault.LfsTally();
            t.Add("download 10/60 100/100 a b.SLDPRT");
            t.Add("download 7/60 50/200 c.SLDPRT");
            t.Add("download 8/60 10/10 d.SLDPRT");
            t.Add("download 1/60 0/300 e.SLDASM");
            Assert.Equal("Downloading 2 of 60 files", t.Progress("Downloading").Text);
            t.Add("download 70/60 0/200 c.SLDPRT");
            t.Add("download 68/60 200/200 c.SLDPRT");
            t.Add("download 3/60 20/300 e.SLDASM");
            var p = t.Progress("Downloading");
            Assert.Equal(3, p.Done);
            Assert.Equal(60, p.Total);
            t.Add("checkout 1/2 100/100 a b.SLDPRT");
            Assert.Equal("Downloading 3 of 60 files", t.Progress("Downloading").Text);
        }

        [Fact]
        public void SinceWords()
        {
            var now = new DateTimeOffset(2026, 11, 26, 15, 0, 0, TimeSpan.Zero).ToLocalTime();
            Assert.Equal("since yesterday", TimeWords.Since(now.AddDays(-1), now));
            Assert.StartsWith("since ", TimeWords.Since(now.AddDays(-3), now));
            Assert.Equal("since " + now.AddDays(-3).DayOfWeek, TimeWords.Since(now.AddDays(-3), now));
        }

        [Fact]
        public void GitQuoting()
        {
            Assert.Equal("plain", GitRunner.Quote("plain"));
            Assert.Equal("\"a b\"", GitRunner.Quote("a b"));
            Assert.Equal("\"\"", GitRunner.Quote(""));
            Assert.Equal("\"a \\\"q\\\" b\"", GitRunner.Quote("a \"q\" b"));
            Assert.Equal("\"c:\\x y\\\\\"", GitRunner.Quote("c:\\x y\\"));
        }
    }

    public class QueueTests
    {
        [Fact]
        public void OfflineQueueSurvivesARestart()
        {
            var root = Path.Combine(Path.GetTempPath(), "pdm-q-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(Path.Combine(root, ".git"));
            var q = new OfflineQueue();
            q.Entries.Add(new OfflineQueue.Entry { Comment = "c", Files = { "a/x.SLDPRT" }, Keep = true, Commit = "abc" });
            q.Save(root);
            var back = OfflineQueue.Load(root);
            Assert.Single(back.Entries);
            Assert.True(back.Entries[0].Keep);
            back.Entries.Clear();
            back.Save(root);
            Assert.False(File.Exists(OfflineQueue.FileIn(root)));
        }

        [Fact]
        public void LfsOidIsSha256OfContent()
        {
            var f = Path.GetTempFileName();
            File.WriteAllText(f, "abc");
            Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", PreviewQueue.LfsOid(f));
            File.Delete(f);
        }
    }
}

namespace Frc6147.Pdm.Tests
{
    public class WebCardSyncTests
    {
        private readonly VaultRules _rules = VaultRules.Load(Repo.FakeVault());

        [Fact]
        public void Copies_user_fields_and_release_values_but_not_add_in_fields()
        {
            var meta = JsonNode.Parse("{\"properties\":{\"Name\":\"Wide Plate\",\"Revision\":\"B\",\"State\":\"Released\",\"Designer\":\"Web\"}}").AsObject();
            var file = new Dictionary<string, string> { ["Name"] = "Plate", ["Designer"] = "Sam" };
            var diff = WebCardSync.Diff(_rules, "2027/Robot/Intake/6147-27-IN-0101 Plate.SLDPRT", meta, file);
            Assert.Equal("Wide Plate", diff["Name"]);
            Assert.Equal("B", diff["Revision"]);
            Assert.Equal("Released", diff["State"]);
            Assert.False(diff.ContainsKey("Designer"));
        }

        [Fact]
        public void A_field_cleared_on_the_web_is_removed()
        {
            var meta = JsonNode.Parse("{\"properties\":{}}").AsObject();
            var diff = WebCardSync.Diff(_rules, "2027/Robot/Intake/6147-27-IN-0101 Plate.SLDPRT", meta,
                new Dictionary<string, string> { ["Name"] = "Old" });
            Assert.True(diff.ContainsKey("Name"));
            Assert.Null(diff["Name"]);
        }

        [Fact]
        public void Material_picked_on_the_web_is_set_in_solidworks()
        {
            var meta = JsonNode.Parse("{\"configurations\":[{\"name\":\"Thin\",\"properties\":{\"Material\":\"PLA\"}},{\"name\":\"Thick\",\"properties\":{\"Material\":\"PETG\"}}]}").AsObject();
            var info = new CadInfo();
            info.Configurations.Add(new CadConfiguration { Name = "Thin", Material = "PLA" });
            info.Configurations.Add(new CadConfiguration { Name = "Thick", Material = "6061-T6" });
            var diff = WebCardSync.MaterialDiff("2027/Robot/Intake/6147-27-IN-0101 Plate.SLDPRT", meta, info);
            Assert.Equal("PETG", Assert.Single(diff).Value);
            Assert.Empty(WebCardSync.MaterialDiff("2027/Robot/Intake/6147-27-IN-0100 Intake.SLDASM", meta, info));
        }

        [Fact]
        public void Weight_typed_on_the_web_is_set_in_solidworks()
        {
            var meta = JsonNode.Parse("{\"configurations\":[" +
                "{\"name\":\"Typed\",\"mass\":0.2,\"properties\":{\"Mass source\":\"Measured\"}}," +
                "{\"name\":\"Same\",\"mass\":0.3,\"properties\":{\"Mass source\":\"Measured\"}}," +
                "{\"name\":\"Cleared\",\"mass\":0.1,\"properties\":{\"Mass source\":\"Material\"}}," +
                "{\"name\":\"Plain\",\"mass\":0.1,\"properties\":{\"Mass source\":\"SOLIDWORKS\"}}]}").AsObject();
            var info = new CadInfo();
            info.Configurations.Add(new CadConfiguration { Name = "Typed", Mass = 0.1 });
            info.Configurations.Add(new CadConfiguration { Name = "Same", Mass = 0.3, MeasuredMass = true });
            info.Configurations.Add(new CadConfiguration { Name = "Cleared", Mass = 0.5, MeasuredMass = true });
            info.Configurations.Add(new CadConfiguration { Name = "Plain", Mass = 0.1 });
            var diff = WebCardSync.MassDiff("2027/Robot/Intake/6147-27-IN-0101 Plate.SLDPRT", meta, info);
            Assert.Equal(2, diff.Count);
            Assert.Equal(0.2, diff["Typed"]);
            Assert.Null(diff["Cleared"]);
        }

        [Fact]
        public void Old_description_becomes_the_name()
        {
            var f = DataCard.Fill(_rules, "2027/Robot/Drivetrain/6147-27-DT-0104 Bracket.SLDPRT",
                new Dictionary<string, string> { ["Description"] = "Motor Bracket" }, "L");
            Assert.Equal("Motor Bracket", f["Name"]);
        }
    }
}

namespace Frc6147.Pdm.Tests
{
    public class LibraryImportTests
    {
        private static LibraryImportRequest Good() => new LibraryImportRequest
        {
            Vendor = "CTRE", VendorPn = "WCP-0940", Name = "Kraken X60", Category = "Electronics/Motors",
            File = @"C:\Downloads\kraken.step", SourcePage = "https://store.ctr-electronics.com/products/kraken-x60",
        };

        [Fact]
        public void GoodRequestHasNoProblems() => Assert.Empty(LibraryImport.Problems(Good()));

        [Theory]
        [InlineData("vendor", "")]
        [InlineData("pn", "WCP 0940")]
        [InlineData("name", "Kraken/X60")]
        [InlineData("category", "Motors")]
        [InlineData("page", "http://store.example/p")]
        [InlineData("file", @"C:\Downloads\kraken.sldprt")]
        [InlineData("url", "http://store.example/k.step")]
        [InlineData("both", "https://store.example/k.step")]
        public void BadFieldsAreExplained(string field, string value)
        {
            var r = Good();
            switch (field)
            {
                case "vendor": r.Vendor = value; break;
                case "pn": r.VendorPn = value; break;
                case "name": r.Name = value; break;
                case "category": r.Category = value; break;
                case "page": r.SourcePage = value; break;
                case "file": r.File = value; break;
                case "url": r.File = ""; r.Url = value; break;
                case "both": r.Url = value; break;
            }
            Assert.Single(LibraryImport.Problems(r));
        }

        [Fact]
        public void CardNamesAndNotesMatchTheLibraryRules()
        {
            var r = Good();
            Assert.Equal("6147-27-LB-0101 CTRE WCP-0940 Kraken X60.SLDPRT", LibraryImport.FileName("6147-27-LB-0101", r));
            Assert.Equal("Library/Electronics/Motors", LibraryImport.TargetFolder("Library/", r.Category));
            var card = LibraryImport.Card("6147-27-LB-0101", r, "AB12");
            Assert.Equal("COTS", card["Process"]);
            Assert.Equal("Mixed", card["Material"]);
            Assert.Equal("WCP-0940", card["Vendor PN"]);
            Assert.Equal(r.SourcePage, card["Source"]);
            Assert.StartsWith("Source: " + r.SourcePage + ". ", card["Notes"]);
            Assert.Contains("STEP SHA256: AB12.", card["Notes"]);
            Assert.DoesNotContain("\u2014", card["Notes"]);
        }

        [Fact]
        public void ZipStepFilesAreListedAndExtracted()
        {
            var work = Path.Combine(Path.GetTempPath(), "pdm-lib-" + Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(work);
            try
            {
                var zip = Path.Combine(work, "cad.zip");
                using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
                {
                    foreach (var name in new[] { "b/Motor.STEP", "a/Mount.stp", "readme.txt" })
                        using (var w = new StreamWriter(archive.CreateEntry(name).Open())) w.Write("ISO-10303-21;\nHEADER;\n");
                }
                Assert.True(LibraryImport.IsZip(zip));
                Assert.Equal(new[] { "a/Mount.stp", "b/Motor.STEP" }, LibraryImport.StepEntries(zip));
                var step = Path.Combine(work, "out.step");
                LibraryImport.ExtractEntry(zip, "b/Motor.STEP", step, 1024);
                Assert.True(LibraryImport.IsStepFile(step));
                Assert.False(LibraryImport.IsZip(step));
                Assert.Throws<PdmException>(() => LibraryImport.ExtractEntry(zip, "b/Motor.STEP", step, 4));
                Assert.Throws<PdmException>(() => LibraryImport.ExtractEntry(zip, "missing.step", step, 1024));
                Assert.Equal(64, LibraryImport.Sha256(step).Length);
            }
            finally { Directory.Delete(work, true); }
        }

        [Fact]
        public void RecentLibraryKeepsNewestFirstWithoutRepeats()
        {
            var state = new ProfileState();
            foreach (var p in new[] { "a", "b", "c", "A" }) state.AddRecentLibrary(p, 3);
            Assert.Equal(new[] { "A", "c", "b" }, state.RecentLibrary);
        }

        [Fact]
        public void OpenFoldersSurviveASaveAndStayNullUntilSet()
        {
            var dir = Path.Combine(Path.GetTempPath(), "pdm-open-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                Assert.Null(ProfileState.Load(dir).OpenFolders);
                var state = new ProfileState { OpenFolders = new List<string> { "2027", "2027/Robot/Intake" }, OpenFoldersSeason = 2027 };
                state.Save(dir);
                var back = ProfileState.Load(dir);
                Assert.Equal(new[] { "2027", "2027/Robot/Intake" }, back.OpenFolders);
                Assert.Equal(2027, back.OpenFoldersSeason);
                back.OpenFolders.Clear();
                back.Save(dir);
                Assert.Empty(ProfileState.Load(dir).OpenFolders);
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
