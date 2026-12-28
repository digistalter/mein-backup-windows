using LocalBackup.Core;

namespace LocalBackup.Tests;

public sealed class RestAndProgramsTests : IDisposable
{
    private readonly World w = new();
    private BackupService S => w.Service;
    private string Home(string rel) => Path.Combine(w.Pc.UserProfile, rel);
    public void Dispose() => w.Dispose();

    [Fact]
    public async Task Rest_takes_everything_but_program_data_and_folders_of_their_own()
    {
        w.Write(Home(@"Downloads\a.pdf"), "1"); w.Write(Home("lose.txt"), "2"); w.Write(Home(@"Neu\tief\b.txt"), "3");
        w.Write(Home(@"AppData\Roaming\x.dat"), "-"); w.Write(Home("NTUSER.DAT"), "-"); w.Write(Home(@".nuget\p.zip"), "-");
        w.Write(w.Doc("d.txt"), "-"); w.Write(Path.Combine(w.Pc.KnownPath(KnownFolder.Videos), "v.mp4"), "-");
        await w.Setup(KnownFolder.Rest);
        Assert.Equal([@"Downloads\a.pdf", "lose.txt", @"Neu\tief\b.txt"], Scanner.Scan(Path.Combine(w.Set.FilesDir, "Alles Weitere")).Files.Keys.Order(StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Rest_comes_back_after_a_reinstallation_with_a_new_user_name()
    {
        w.Write(Home(@"Downloads\a.pdf"), "1"); w.Write(w.Doc("d.txt"), "2");
        await w.Setup(KnownFolder.All);
        w.NewPc("neu"); w.Write(Home(@"AppData\fremd.dat"), "x");
        var set = (await S.FindForeignAsync()).Single();
        await S.AdoptAsync(set, S.MapFolders(set.Info));
        Assert.True((await S.RecoverAsync()).Complete);
        Assert.Equal("1", File.ReadAllText(Home(@"Downloads\a.pdf")));
        Assert.Equal("2", File.ReadAllText(w.Doc("d.txt")));
        Assert.Equal(Outcome.NoChanges, (await w.Run()).Outcome);
    }

    [Fact]
    public void Folder_rules_with_rest()
    {
        var all = new List<FolderRef>();
        S.AddFolder(all, null, Home(@"Downloads\Wichtig")); S.AddFolder(all, null, Home(@"AppData\Roaming\Spiel"));
        S.AddFolder(all, KnownFolder.Rest, null);
        Assert.Equal(["Spiel", "Alles Weitere"], all.Select(f => f.Alias));
        BackupService.FolderBlock B(string p) => S.CheckFolder(p, all, null).Block;
        Assert.Equal(BackupService.FolderBlock.AlreadyIncluded, B(Home("Downloads")));
        Assert.Equal(BackupService.FolderBlock.None, B(Home(@"AppData\Roaming\Anderes")));
    }

    [Fact]
    public async Task Program_list_survives_the_reinstallation_until_everything_is_back()
    {
        ProgramEntry git = new("Git", "Git.Git"), print = new("Drucker", null), edit = new("Editor", "E.Editor");
        w.Write(w.Doc("a.txt"), "x"); await w.Setup();
        await S.SetProgramsAsync([git, print]);
        Assert.Equal([git, print], BackupSet.FindAll(w.Pc.Drives()).Single().Info.Programs);
        w.NewPc("neu"); await S.SetProgramsAsync([edit]);
        var set = (await S.FindForeignAsync()).Single();
        await S.AdoptAsync(set, S.MapFolders(set.Info)); await S.RecoverAsync();
        Assert.Equal([git, print], S.MissingPrograms);
        await w.Run(); await w.Run();
        Assert.Equal([edit, git, print], BackupSet.FindAll(w.Pc.Drives()).Single().Info.Programs);
        await S.SetProgramsAsync([edit, new("Git 2.60", "git.git")]);
        Assert.Equal([print], S.MissingPrograms);
        await S.ForgetMissingProgramsAsync();
        Assert.Empty(S.MissingPrograms);
        Assert.Equal(2, BackupSet.FindAll(w.Pc.Drives()).Single().Info.Programs.Count);
    }

    [Fact]
    public void Winget_output_is_understood()
    {
        const string json = """{"Sources":[{"Packages":[{"PackageIdentifier":"Git.Git"},{"PackageIdentifier":"Microsoft.VCLibs.14"},{"PackageIdentifier":"A.Lang"},{"PackageIdentifier":"X.Ohne"}]}]}""";
        const string table = "   - \r   \\ \rName        ID        Version  Verfügbar\n-------------\nGit         Git.Git   2.55.0.5 2.56\nEin sehr langer Na… A.Lang 1.0\nVC++ Paket Microsoft.VCLibs.14 14.0\n";
        var known = WindowsPrograms.Combine(json, table);
        Assert.Equal(["Git", "VC++ Paket", "Ein sehr langer Na", "X.Ohne"], known.Select(k => k.Name));
        var all = WindowsPrograms.Merge(known, ["Git", "Ein sehr langer Name", "NVIDIA Treiber", "Druckersoftware"]);
        Assert.Equal([("Druckersoftware", null), ("Ein sehr langer Na", "A.Lang"), ("Git", "Git.Git"), ("X.Ohne", "X.Ohne")], all.Select(p => (p.Name, p.Id)));
    }

    [Theory]
    [InlineData("Git.Git", true)] [InlineData("Notepad++.Notepad++", true)] [InlineData("--manifest", false)] [InlineData("a b", false)] [InlineData("x\" --y", false)]
    public void Only_real_ids_are_installed(string id, bool ok) => Assert.Equal(ok, WindowsPrograms.IsValidId(id));

    [Fact]
    public async Task Winget_on_this_pc()
    {
        // Not every build machine has winget; then there is no list, but no error either.
        if (await new WindowsPrograms().ListAsync() is { } list) Assert.All(list, p => Assert.NotEmpty(p.Name));
    }
}
