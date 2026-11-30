using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Syncyapper.Data;

namespace Syncyapper.Services;

public sealed record AssignOutcome(SanctuaryEvent Event, Signup Signup, Member? Displaced);

/// <summary>Places signed-up members into the party/slot layout from Sanctuary:Parties.</summary>
public sealed class PartyService(BotDbContext db, AuditLog audit, IOptionsSnapshot<SanctuaryOptions> sanctuary)
{
    public IReadOnlyList<PartyTemplate> Layout => sanctuary.Value.Parties;

    public Task<SanctuaryEvent?> GetEventAsync(ulong guildId, int eventId) =>
        db.Events.Include(e => e.Signups).ThenInclude(s => s.Member).Include(e => e.Signups).ThenInclude(s => s.Character).FirstOrDefaultAsync(e => e.GuildId == guildId && e.Id == eventId);

    public async Task<Result<AssignOutcome>> AssignAsync(ulong guildId, int eventId, ulong leadId, ulong userId, int partyIndex, int slotIndex)
    {
        var ev = await GetEventAsync(guildId, eventId);
        if (ev is null) return Result<AssignOutcome>.Fail("Event not found.");
        if (ev.Status == EventStatus.Cancelled) return Result<AssignOutcome>.Fail("That event is cancelled.");

        if (partyIndex < 0 || partyIndex >= Layout.Count)
            return Result<AssignOutcome>.Fail("Unknown party.");
        var party = Layout[partyIndex];
        if (slotIndex < 0 || slotIndex >= party.Slots.Count)
            return Result<AssignOutcome>.Fail($"Unknown slot for {party.Name}.");

        var signup = ev.Signups.FirstOrDefault(s => s.Member.DiscordUserId == userId);
        if (signup is null || signup.Status == SignupStatus.Declined || !signup.Member.IsRegistered)
            return Result<AssignOutcome>.Fail("That user isn't signed up (or tentative) for this event.");

        if (signup.PartyIndex == partyIndex && signup.SlotIndex == slotIndex)
            return Result<AssignOutcome>.Fail("They're already in that slot.");

        var occupant = ev.Signups.FirstOrDefault(s => s != signup && s.PartyIndex == partyIndex && s.SlotIndex == slotIndex);
        if (occupant is not null)
        {
            occupant.PartyIndex = signup.PartyIndex;
            occupant.SlotIndex = signup.SlotIndex;
        }

        var from = SlotName(signup.PartyIndex, signup.SlotIndex);
        signup.PartyIndex = partyIndex;
        signup.SlotIndex = slotIndex;
        await db.SaveChangesAsync();

        await audit.VerboseAsync(guildId, leadId, "party-assign", userId, ev.Id,
            $"{from} → {SlotName(partyIndex, slotIndex)}" + (occupant is null ? "" : $"; {occupant.Character.FullName} → {SlotName(occupant.PartyIndex, occupant.SlotIndex)}"));
        return Result<AssignOutcome>.Success(new AssignOutcome(ev, signup, occupant?.Member));
    }

    public async Task<Result<SanctuaryEvent>> UnassignAsync(ulong guildId, int eventId, ulong leadId, ulong userId)
    {
        var ev = await GetEventAsync(guildId, eventId);
        if (ev is null) return Result<SanctuaryEvent>.Fail("Event not found.");

        var signup = ev.Signups.FirstOrDefault(s => s.Member.DiscordUserId == userId);
        if (signup?.PartyIndex is null) return Result<SanctuaryEvent>.Fail("That user isn't in a party for this event.");

        var from = SlotName(signup.PartyIndex, signup.SlotIndex);
        signup.PartyIndex = null;
        signup.SlotIndex = null;
        await db.SaveChangesAsync();

        await audit.VerboseAsync(guildId, leadId, "party-unassign", userId, ev.Id, from);
        return Result<SanctuaryEvent>.Success(ev);
    }

    public async Task<Result<SanctuaryEvent>> ClearAsync(ulong guildId, int eventId, ulong leadId)
    {
        var ev = await GetEventAsync(guildId, eventId);
        if (ev is null) return Result<SanctuaryEvent>.Fail("Event not found.");

        foreach (var s in ev.Signups) { s.PartyIndex = null; s.SlotIndex = null; }
        await db.SaveChangesAsync();

        await audit.VerboseAsync(guildId, leadId, "party-clear", eventId: ev.Id);
        return Result<SanctuaryEvent>.Success(ev);
    }

    /// <summary>True if the stored position still exists in the current layout (config may have changed).</summary>
    public bool IsPlaced(Signup s) => IsPlaced(Layout, s);

    public static bool IsPlaced(IReadOnlyList<PartyTemplate> layout, Signup s) =>
        s.PartyIndex is { } p && s.SlotIndex is { } i && p >= 0 && i >= 0 && p < layout.Count && i < layout[p].Slots.Count;

    public string SlotName(int? party, int? slot) =>
        party is { } p && slot is { } i && p < Layout.Count && i < Layout[p].Slots.Count
            ? $"{Layout[p].Name} {Layout[p].Slots[i]} (#{i + 1})"
            : "unassigned";
}
