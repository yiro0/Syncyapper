using Syncyapper.Data;

namespace Syncyapper.Services;

/// <summary>
/// Who would play if parties were filled now. Suggested: people without a place who fit a free one.
/// Waitlist: people no free place is left for. Missing: free places nobody who signed up fits.
/// </summary>
public sealed record RosterPlan(
    IReadOnlyDictionary<Signup, (int Party, int Slot)> Suggested,
    IReadOnlyList<Signup> Waitlist,
    IReadOnlyList<(int Party, int Slot)> Missing);

public static class Roster
{
    /// <summary>Slots that aren't in SlotClasses take anyone.</summary>
    public static bool Fits(SanctuaryOptions options, string slot, string characterClass) =>
        !options.SlotClasses.TryGetValue(slot, out var classes) || classes.Contains(characterClass, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Earlier answers go first, and nobody loses their place to a later one. Someone can still be moved to
    /// another place that fits them, so that more people fit in.
    /// </summary>
    public static RosterPlan Plan(SanctuaryOptions options, SanctuaryEvent ev)
    {
        var layout = options.Parties;
        var yes = ev.Signups.Where(s => s.Status == SignupStatus.SignedUp && s.Member.IsRegistered).ToList();
        var taken = yes.Where(s => PartyService.IsPlaced(layout, s)).Select(s => (s.PartyIndex!.Value, s.SlotIndex!.Value)).ToHashSet();
        var free = layout.SelectMany((party, p) => party.Slots.Select((_, i) => (Party: p, Slot: i)))
            .Where(x => !taken.Contains(x))
            .OrderBy(x => options.SlotClasses.TryGetValue(Name(x), out var classes) ? classes.Count : int.MaxValue)
            .ThenBy(x => x.Party).ThenBy(x => x.Slot)
            .ToList();
        var owners = new Dictionary<(int, int), Signup>();
        var waitlist = new List<Signup>();

        foreach (var s in yes.Where(s => !PartyService.IsPlaced(layout, s)).OrderBy(s => s.SignedAtUtc).ThenBy(s => s.Id))
            if (!FindPlace(s, [])) waitlist.Add(s);

        return new RosterPlan(
            owners.ToDictionary(o => o.Value, o => o.Key),
            waitlist,
            free.Where(x => !owners.ContainsKey(x)).Order().ToList());

        string Name((int Party, int Slot) x) => layout[x.Party].Slots[x.Slot];

        bool FindPlace(Signup s, HashSet<(int, int)> tried)
        {
            foreach (var place in free.Where(x => Fits(options, Name(x), s.Character.Class)).OrderBy(x => owners.ContainsKey(x)).ToList())
            {
                if (!tried.Add(place)) continue;
                if (owners.TryGetValue(place, out var owner) && !FindPlace(owner, tried)) continue;
                owners[place] = s;
                return true;
            }
            return false;
        }
    }
}
