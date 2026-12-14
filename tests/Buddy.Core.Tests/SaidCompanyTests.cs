using Buddy.Core.Vault;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Tests;

public class SaidCompanyTests
{
    private string _root = "";
    private string _gestio = "";
    private string _backup = "";
    private string _shared = "";
    private string _personal = "";

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("buddy-said-company-").FullName;
        _gestio = Directory.CreateDirectory(Path.Combine(_root, "Shard", "GestioPro")).FullName;
        _backup = Directory.CreateDirectory(Path.Combine(_root, "Shard", "BackupManager", "Trascrizioni")).Parent!.FullName;
        _shared = Directory.CreateDirectory(Path.Combine(_root, "Shard", "Comune")).FullName;
        _personal = Directory.CreateDirectory(Path.Combine(_root, "DailyPill")).FullName;

        File.WriteAllText(Path.Combine(_gestio, Said.FileName), Said.Header + "- [ ] 2026-12-01 · Simone · impegno · specifiche login\n");
        File.WriteAllText(Path.Combine(_backup, Said.FileName), Said.Header + "- [ ] 2026-12-02 · Simone · impegno · accesso al server\n");
        File.WriteAllText(Path.Combine(_backup, "Trascrizioni", "2026-12-10 Allineamento.md"),
            "# Allineamento\n\n## Azioni\n\n- [ ] **Simone:** chiave del backup (entro 2026-12-20)\n");
        File.WriteAllText(Path.Combine(_shared, Said.FileName), Said.Header + "- 2026-11-30 · Simone · accordo · le ferie si chiedono entro il 15\n");
        File.WriteAllText(Path.Combine(_personal, Said.FileName), Said.Header + "- [ ] 2026-12-03 · Luca · impegno · logo nuovo\n");
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    private BuddySettings Settings() => new()
    {
        ProjectPath = _gestio,
        SharedNotesPath = _shared,
        ActivePreset = "GestioPro",
        Presets =
        [
            new ProjectPreset { Name = "GestioPro", ProjectPath = _gestio, SharedNotesPath = _shared },
            new ProjectPreset { Name = "BackupManager", ProjectPath = _backup, SharedNotesPath = _shared },
            new ProjectPreset { Name = "DailyPill", ProjectPath = _personal, SharedNotesPath = "" },
        ],
    };

    [Test]
    public void The_company_commitments_come_from_every_project_sharing_the_notes()
    {
        var settings = Settings();
        using var vault = new VaultIndex(Options.Create(settings));

        var company = Said.Company(vault, settings);

        Assert.That(company.Select(e => (e.Text, e.Project)), Is.EquivalentTo(new (string, string?)[]
        {
            ("specifiche login", null),
            ("accesso al server", "BackupManager"),
            ("chiave del backup (entro 2026-12-20)", "BackupManager"),
            ("le ferie si chiedono entro il 15", Said.SharedLabel),
        }), "not DailyPill: another company");
        Assert.That(Said.SourceLabel(company.Single(e => e.Text.StartsWith("chiave del backup", StringComparison.Ordinal))), Is.EqualTo("BackupManager · call «Allineamento»"));
        Assert.That(Said.WithShared(vault, settings).Select(e => e.Text),
            Is.EquivalentTo(new[] { "specifiche login", "le ferie si chiedono entro il 15" }), "the Registro page: the project and the shared registry");
    }

    [Test]
    public void Another_project_commitment_is_ticked_in_its_own_note()
    {
        var settings = Settings();
        using var vault = new VaultIndex(Options.Create(settings));
        var call = Said.Company(vault, settings).Single(e => e.Text.StartsWith("chiave del backup", StringComparison.Ordinal));

        Said.SetDone(settings.ProjectPath, call, true, new DateOnly(2026, 12, 14));

        Assert.That(File.ReadAllText(Path.Combine(_backup, "Trascrizioni", "2026-12-10 Allineamento.md")),
            Does.Contain("- [x] **Simone:** chiave del backup (entro 2026-12-20) [fatto:: 2026-12-14]"));
        Assert.That(Said.Company(vault, settings).Single(e => e.Text.StartsWith("chiave del backup", StringComparison.Ordinal)).Done, Is.True);
    }

    [Test]
    public void A_company_entry_is_written_in_the_shared_registry()
    {
        var settings = Settings();
        using var vault = new VaultIndex(Options.Create(settings));

        var added = Said.AddShared(settings, new SaidEntry(new DateOnly(2026, 12, 14), "Simone", SaidKind.Impegno, "contratti firmati", null, null, false, Said.FileName, 0));

        Assert.That(added.Project, Is.EqualTo(Said.SharedLabel));
        Assert.That(File.ReadAllText(Path.Combine(_shared, Said.FileName)), Does.Contain("contratti firmati"));
        Assert.That(File.ReadAllText(Path.Combine(_gestio, Said.FileName)), Does.Not.Contain("contratti firmati"));
        Said.SetDone(settings.ProjectPath, Said.Company(vault, settings).Single(e => e.Key == added.Key), true);
        Assert.That(File.ReadAllText(Path.Combine(_shared, Said.FileName)), Does.Contain("- [x] 2026-12-14 · Simone · impegno · contratti firmati"));
    }

    [Test]
    public void Without_shared_notes_only_the_project_counts()
    {
        var settings = Settings();
        settings.SharedNotesPath = "";
        using var vault = new VaultIndex(Options.Create(settings));

        Assert.That(Said.Company(vault, settings).Select(e => e.Text), Is.EqualTo(new[] { "specifiche login" }));
        Assert.That(Said.SharedPath(settings), Is.Null);
    }
}
