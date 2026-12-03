using Buddy.Core.Vault;

namespace Buddy.Core.Tests;

/// <summary>The numbers behind the Flusso page: estimates read from cards, working days, buckets, medians, overrun.</summary>
public class FlowStatsTests
{
    [TestCase("4h", 4)]
    [TestCase("2 ore", 2)]
    [TestCase("30m", 0.5)]
    [TestCase("1g", 8)]
    [TestCase("1,5 giorni", 12)]
    [TestCase("2d", 16)]
    [TestCase("1h30", 1.5)]
    [TestCase("2-4h", 4)]
    [TestCase("1 settimana", 40)]
    [TestCase("3", 3)]
    public void Estimates_are_read_in_hours(string text, double hours) =>
        Assert.That(FlowStats.EstimateHours(text), Is.EqualTo(hours).Within(0.001));

    [TestCase(null)]
    [TestCase("")]
    [TestCase("S")]
    [TestCase("?")]
    public void Unreadable_estimates_are_null(string? text) => Assert.That(FlowStats.EstimateHours(text), Is.Null);

    [Test]
    public void Working_days_skip_the_weekend_and_count_both_ends()
    {
        var friday = new DateOnly(2026, 11, 27);
        Assert.That(FlowStats.Workdays(friday, friday), Is.EqualTo(1));
        Assert.That(FlowStats.Workdays(friday, friday.AddDays(3)), Is.EqualTo(2), "Friday and Monday");
        Assert.That(FlowStats.Workdays(new DateOnly(2026, 11, 28), new DateOnly(2026, 11, 29)), Is.EqualTo(1), "a weekend alone still counts one");
        Assert.That(FlowStats.Workdays(friday.AddDays(3), friday), Is.EqualTo(2), "in any order");
    }

    [Test]
    public void Values_fall_in_their_bucket()
    {
        Assert.That(FlowStats.Bucket(0, FlowStats.AgeBuckets), Is.EqualTo(0));
        Assert.That(FlowStats.Bucket(7, FlowStats.AgeBuckets), Is.EqualTo(0));
        Assert.That(FlowStats.Bucket(8, FlowStats.AgeBuckets), Is.EqualTo(1));
        Assert.That(FlowStats.Bucket(400, FlowStats.AgeBuckets), Is.EqualTo(3));

        var start = new DateOnly(2026, 11, 2); // a Monday
        var tasks = new[]
        {
            new ClosedTask("T-1", "a", start, start, 4),
            new ClosedTask("T-2", "b", start, start.AddDays(2), 8),
            new ClosedTask("T-3", "c", start, start.AddDays(30), null),
        };
        Assert.That(FlowStats.LeadHistogram(tasks), Is.EqualTo(new[] { 1, 1, 0, 0, 0, 1 }));
    }

    [Test]
    public void The_overrun_is_the_median_of_elapsed_over_estimated()
    {
        var monday = new DateOnly(2026, 11, 2);
        var tasks = new[]
        {
            new ClosedTask("T-1", "a", monday, monday, 8),              // 1 day for 8 h: 1×
            new ClosedTask("T-2", "b", monday, monday.AddDays(1), 8),   // 2 days: 2×
            new ClosedTask("T-3", "c", monday, monday.AddDays(3), 8),   // 4 days: 4×
            new ClosedTask("T-4", "d", monday, monday, null),           // no estimate: left out
        };

        Assert.That(FlowStats.Overrun(tasks), Is.EqualTo(2));
        Assert.That(FlowStats.Overrun(tasks.Take(2)), Is.Null, "fewer than 3 estimated tasks say nothing");
        Assert.That(FlowStats.Median([3, 1, 2, 10]), Is.EqualTo(2.5));
        Assert.That(FlowStats.Median([]), Is.Null);
    }

    [Test]
    public void Open_items_are_aged_from_their_date_and_counted_per_column()
    {
        var root = Directory.CreateTempSubdirectory("buddy-flow-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "To-Do.md"),
                "# To-Do\n\n## Task\n\n- [ ] T-001 · 2026-11-01 · Vecchio\n- [ ] T-002 · 2026-12-01 · Nuovo\n");
            File.WriteAllText(Path.Combine(root, "To-Do Fatti.md"), "# To-Do Fatti\n\n## Fatti\n\n- [x] T-000 · 2026-10-01 · Chiuso\n");
            var options = Microsoft.Extensions.Options.Options.Create(new BuddySettings { ProjectPath = root });
            var board = ProjectBoard.Load(new VaultIndex(options), options.Value.TaskIdPattern);

            var aging = FlowStats.Aging(board, new DateOnly(2026, 12, 3));

            Assert.That(aging.Select(a => (a.Id, a.Days)), Is.EqualTo(new[] { ((string?)"T-001", 32), ("T-002", 2) }), "oldest first, closed ones out");
            var histogram = FlowStats.AgeHistogram(aging, ["todo"]);
            Assert.That(histogram[0], Is.EqualTo(new[] { 1, 0, 1, 0 }));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
