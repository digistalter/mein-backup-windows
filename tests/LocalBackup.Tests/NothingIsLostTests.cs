using LocalBackup.Core;

namespace LocalBackup.Tests;

/// <summary>Random work on the files. Afterwards the backup must equal the originals and every version of the last 30 days must still exist.</summary>
public abstract class NothingIsLost(int seed) : IDisposable
{
    private readonly World w = new();
    public void Dispose() => w.Dispose();

    [Fact]
    public async Task Nothing_is_ever_lost()
    {
        var rnd = new Random(seed);
        var saved = new List<(string Text, DateTimeOffset At)>();
        await w.Setup(KnownFolder.Documents);
        // Now and then the drive stores something wrong, right away or later.
        w.Damage(() => rnd.Next(25) == 0);
        for (var round = 0; round < 25; round++)
        {
            w.Pass(TimeSpan.FromDays(rnd.NextDouble() * 5));
            for (var i = 0; i < 6; i++)
            {
                var f = w.Doc(rnd.Next(3) == 0 ? $@"d{rnd.Next(3)}\f{rnd.Next(4)}.txt" : $"f{rnd.Next(6)}.txt");
                if (rnd.Next(3) == 0) { if (File.Exists(f)) File.Delete(f); } else w.Write(f, $"{round}-{i}-{rnd.Next()}");
                w.Pass(TimeSpan.FromMinutes(1));
            }
            if (rnd.Next(4) == 0) w.Start();
            var files = Path.Combine(w.Pc.DrivePath("E"), "Backup", "TEST-PC", "Dateien", "Dokumente");
            // A copy can only be repaired while its original is there.
            if (rnd.Next(3) == 0 && Directory.Exists(files) && Directory.GetFiles(files, "*", SearchOption.AllDirectories).Where(f => w.Doc(Path.GetRelativePath(files, f)) is var o && File.Exists(o) && File.ReadAllText(o) == File.ReadAllText(f)).ToList() is { Count: > 0 } old) World.Flip(old[rnd.Next(old.Count)]);
            // Stopped in the middle, by the user or by a crash.
            if (rnd.Next(4) == 0)
            {
                var after = rnd.Next(4);
                void Stop() { if (w.Service.Progress is { Done: var d } && d >= after) w.Service.Cancel(); }
                w.Service.ProgressChanged += Stop; await w.Run(); w.Service.ProgressChanged -= Stop;
                if (rnd.Next(2) == 0) { w.Service.Config.RunActive = true; w.Service.Save(); w.Start(); }
            }
            var log = await w.Run();
            Assert.True(log.Outcome is Outcome.Ok or Outcome.NoChanges, log.Outcome + " " + log.Error);
            var original = Read(w.Pc.KnownPath(KnownFolder.Documents));
            var backup = Read(Path.Combine(w.Set.FilesDir, "Dokumente"));
            Assert.Equal(original.OrderBy(x => x.Key), backup.OrderBy(x => x.Key));
            saved.AddRange(original.Values.Select(v => (v, w.Clock.Current)));
            var all = backup.Values.Concat(w.Set.Deleted().Select(d => File.ReadAllText(d.FullPath))).ToHashSet();
            foreach (var (text, _) in saved.Where(s => w.Clock.Current - s.At < TimeSpan.FromDays(30))) Assert.Contains(text, all);
        }
    }

    private static Dictionary<string, string> Read(string root) => Directory.Exists(root)
        ? Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(p => Path.GetRelativePath(root, p), File.ReadAllText) : [];
}

public sealed class NothingIsLost1() : NothingIsLost(1);
public sealed class NothingIsLost2() : NothingIsLost(2);
public sealed class NothingIsLost3() : NothingIsLost(3);
public sealed class NothingIsLost4() : NothingIsLost(4);
