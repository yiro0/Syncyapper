using System.Globalization;

namespace Syncyapper.Services;

public enum Audience
{
    /// <summary>Everyone who said Yes.</summary>
    Yes,

    /// <summary>Registered members who haven't answered.</summary>
    NoReaction,

    /// <summary>People in a party once parties are settled, everyone who said Yes before that.</summary>
    Going
}

public sealed record ReminderRule(Audience Audience, TimeSpan Before, TimeSpan? Every, bool Dm, bool UnlessVoice)
{
    public string Key => $"{Audience} {Before} {Every} {Dm}";

    /// <summary>The moment this reminder should go out, if that moment is now (or passed at most grace ago).</summary>
    public DateTime? DueAt(DateTime start, DateTime now, TimeSpan grace)
    {
        var due = start - Before;
        if (Every is { } every && now < due) due -= every * Math.Ceiling((due - now) / every);
        return due <= now && now - due <= grace ? due : null;
    }
}

/// <summary>Reads reminders typed as text, e.g. "yes 3d channel; noreaction 1d every 2d channel; going 10m dm unless-voice".</summary>
public static class ReminderRules
{
    public const string Syntax =
        "`who when [every how-often] where [unless-voice]`, separated by `;`\n"
        + "who: `yes`, `noreaction`, `going` · when: `3d`, `5h`, `10m` before the start · where: `channel` or `dm`\n"
        + "Example: `yes 1d channel; noreaction 1d every 2d channel; going 10m dm unless-voice`";

    private static readonly TimeSpan Longest = TimeSpan.FromDays(365);

    public static Result<IReadOnlyList<ReminderRule>> Parse(string? text, ReminderOptions options)
    {
        var parts = (text ?? "").Split([';', ',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return Fail("Write at least one reminder.");
        if (parts.Length > options.MaxRules) return Fail($"At most {options.MaxRules} reminders.");

        var rules = new List<ReminderRule>();
        foreach (var part in parts)
        {
            var words = new Queue<string>(part.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));
            if (!TryAudience(Next(words), out var audience)) return Fail($"`{part}`: start with yes, noreaction or going.");
            if (!TryTime(Next(words), out var before)) return Fail($"`{part}`: the time should look like 3d, 5h or 10m.");

            TimeSpan? every = null;
            if (words.TryPeek(out var word) && word == "every")
            {
                words.Dequeue();
                if (!TryTime(Next(words), out var repeat)) return Fail($"`{part}`: after every, write a time like 2d.");
                if (repeat < TimeSpan.FromHours(options.MinRepeatHours)) return Fail($"`{part}`: repeat at most every {options.MinRepeatHours}h.");
                every = repeat;
            }

            var where = Next(words);
            if (where is not ("channel" or "dm")) return Fail($"`{part}`: end with channel or dm.");
            var dm = where == "dm";
            if (dm && audience == Audience.NoReaction) return Fail($"`{part}`: people who haven't answered are only pinged in the channel.");

            var unlessVoice = words.TryPeek(out var last) && last == "unless-voice";
            if (unlessVoice) words.Dequeue();
            if (words.Count > 0) return Fail($"`{part}`: I don't understand `{words.Peek()}`.");

            var rule = new ReminderRule(audience, before, every, dm, unlessVoice);
            if (rules.Any(r => r.Key == rule.Key)) return Fail($"`{part}` is there twice.");
            rules.Add(rule);
        }
        return Result<IReadOnlyList<ReminderRule>>.Success(rules);
    }

    /// <summary>A rule as it would be typed, so rules can be added or removed one at a time.</summary>
    public static string Format(ReminderRule rule) =>
        $"{Word(rule.Audience)} {Time(rule.Before)}" + (rule.Every is { } every ? $" every {Time(every)}" : "")
        + (rule.Dm ? " dm" : " channel") + (rule.UnlessVoice ? " unless-voice" : "");

    /// <summary>A rule in plain words.</summary>
    public static string Describe(ReminderRule rule) =>
        $"{Who(rule.Audience)} · {Time(rule.Before)} before" + (rule.Every is { } every ? $", then every {Time(every)} before that" : "")
        + (rule.Dm ? " · DM" : " · channel") + (rule.UnlessVoice ? " (not if already in voice)" : "");

    public static string Who(Audience audience) => audience switch
    {
        Audience.NoReaction => "No answer yet",
        Audience.Going => "Going",
        _ => "Signed up"
    };

    public static string Word(Audience audience) => audience switch
    {
        Audience.NoReaction => "noreaction",
        Audience.Going => "going",
        _ => "yes"
    };

    /// <summary>The shortest way to type a time: 2d, 5h or 10m.</summary>
    public static string Time(TimeSpan time) =>
        time.TotalMinutes % (24 * 60) == 0 ? $"{(int)time.TotalDays}d"
        : time.TotalMinutes % 60 == 0 ? $"{(int)time.TotalHours}h"
        : $"{(int)time.TotalMinutes}m";

    /// <summary>Reads one time like 2d, 5h or 10m.</summary>
    public static TimeSpan? ParseTime(string? word) => TryTime(word?.ToLowerInvariant(), out var time) ? time : null;

    private static string? Next(Queue<string> words) => words.TryDequeue(out var word) ? word : null;

    private static bool TryAudience(string? word, out Audience audience)
    {
        audience = word switch { "noreaction" => Audience.NoReaction, "going" => Audience.Going, _ => Audience.Yes };
        return word is "yes" or "noreaction" or "going";
    }

    private static bool TryTime(string? word, out TimeSpan time)
    {
        time = default;
        if (word is null || word.Length < 2) return false;
        if (!int.TryParse(word[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number > 1_000_000) return false;
        switch (word[^1])
        {
            case 'd': time = TimeSpan.FromDays(number); break;
            case 'h': time = TimeSpan.FromHours(number); break;
            case 'm': time = TimeSpan.FromMinutes(number); break;
        }
        return time > TimeSpan.Zero && time <= Longest;
    }

    private static Result<IReadOnlyList<ReminderRule>> Fail(string error) => Result<IReadOnlyList<ReminderRule>>.Fail(error);
}
