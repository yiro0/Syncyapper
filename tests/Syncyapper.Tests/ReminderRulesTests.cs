using Syncyapper.Services;

namespace Syncyapper.Tests;

public sealed class ReminderRulesTests
{
    private static readonly ReminderOptions Options = new() { MaxRules = 3, MinRepeatHours = 12 };

    [Fact]
    public void Reads_audience_time_place_and_repeat()
    {
        var r = ReminderRules.Parse("yes 3d channel; noreaction 1d every 2d channel, going 10m dm unless-voice", Options);

        Assert.True(r.Ok, r.Error);
        Assert.Equal(
        [
            new ReminderRule(Audience.Yes, TimeSpan.FromDays(3), null, false, false),
            new ReminderRule(Audience.NoReaction, TimeSpan.FromDays(1), TimeSpan.FromDays(2), false, false),
            new ReminderRule(Audience.Going, TimeSpan.FromMinutes(10), null, true, true)
        ], r.Value!);
    }

    [Theory]
    [InlineData("")]
    [InlineData("yes")]
    [InlineData("everyone 1d channel")]
    [InlineData("yes soon channel")]
    [InlineData("yes 0m channel")]
    [InlineData("yes 99999999999d channel")]
    [InlineData("yes 1d carrier-pigeon")]
    [InlineData("yes 1d channel sometimes")]
    [InlineData("yes 1d every channel")]
    [InlineData("noreaction 1d every 1h channel")]
    [InlineData("noreaction 1d dm")]
    [InlineData("yes 1d channel; yes 1d channel")]
    [InlineData("yes 1d channel; yes 2d channel; yes 3d channel; yes 4d channel")]
    public void Rejects_what_it_cannot_do(string text)
    {
        Assert.False(ReminderRules.Parse(text, Options).Ok);
    }

    private static readonly DateTime Start = new(2026, 12, 10, 18, 0, 0);
    private static readonly TimeSpan Grace = TimeSpan.FromMinutes(15);

    [Theory]
    [InlineData("2026-12-09T17:59:00", null)]
    [InlineData("2026-12-09T18:00:00", "2026-12-09T18:00:00")]
    [InlineData("2026-12-09T18:15:00", "2026-12-09T18:00:00")]
    [InlineData("2026-12-09T18:16:00", null)]
    public void Single_reminder_is_due_only_shortly_after_its_time(string now, string? due)
    {
        var rule = new ReminderRule(Audience.Yes, TimeSpan.FromDays(1), null, false, false);
        Assert.Equal(due is null ? null : DateTime.Parse(due), rule.DueAt(Start, DateTime.Parse(now), Grace));
    }

    [Theory]
    [InlineData("2026-12-05T18:01:00", "2026-12-05T18:00:00")]
    [InlineData("2026-12-06T18:01:00", null)]
    [InlineData("2026-12-07T18:01:00", "2026-12-07T18:00:00")]
    [InlineData("2026-12-09T18:01:00", "2026-12-09T18:00:00")]
    [InlineData("2026-12-10T17:59:00", null)]
    public void Repeating_reminder_counts_back_from_its_last_time(string now, string? due)
    {
        var rule = new ReminderRule(Audience.NoReaction, TimeSpan.FromDays(1), TimeSpan.FromDays(2), false, false);
        Assert.Equal(due is null ? null : DateTime.Parse(due), rule.DueAt(Start, DateTime.Parse(now), Grace));
    }
}
