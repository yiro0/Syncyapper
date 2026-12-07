# Syncyapper

Discord sign-up bot for Aion 2 Sanctuary runs. C# / .NET 10, Discord.Net, SQLite.

## Setup

1. Discord Developer Portal → your app → **Bot**: copy the token, enable **Server Members Intent**.
2. Invite with scopes `bot` + `applications.commands`.
3. Put the token in user-secrets (never commit it):

```powershell
# run from the repo root
dotnet user-secrets set "Bot:Token" "<bot token>" --project src/Syncyapper
```

Alternatively copy the `Bot` section into `src/Syncyapper/appsettings.Local.json` (git-ignored).

4. Run:

```powershell
dotnet run --project src/Syncyapper
```

The SQLite database and the logs (one file per day, kept for 21 days) are in `src/Syncyapper/storage`, which git ignores. A database from an older version is moved there on start. Back up that folder, and don't use `git clean -x`: it deletes ignored files.

5. In every server the bot is in, a server administrator runs `/setup` and picks at least a Lead role and a Member role.

One running bot serves all servers it is invited to. Each server has its own roles, channels, members, events and logs.

## Commands

Server administrator:

- `/setup [lead_role] [member_role] [remove_role] [signup_channel] [voice_channel] [log_channel] [logging] [close_minutes]` - without options it shows the current settings. Roles are added one at a time, several are allowed.

Member:

- `/register character server class [cp] [gs]` – register a character (required before signing up). Use it again to add more. `server` is searchable and also accepts the full name or 3-letter tag
- `/member update [character] …` – change any detail of a character (your default one if not picked), `make_default` to use it when signing up, `hide_stats` to remove its CP and GS. Posts of upcoming events with that character update right away
- `/member remove character` – remove a character
- `/member view [user]` – your profile (Leads can view anyone)
- **Manage** button on the event post – your answer, your place and a character switch. Leads get the event panel instead (see below)
- `/signup event [response] [character]` – answer Yes or No (same as the buttons on the event post). No asks to confirm. The answer stays until the other one is given. Uses your default character; with several the bot asks which one
- `/help` – every command in Polish and English (shows only what you can use)
- `/unregister` – leave all open events; no sign ups or pings until you `/register` again

Lead:

- `/event create sanctuary time [note] [channel] [voice]` – posts the sign-up message with buttons. The post shows the parties, unassigned and No lists and updates live. `time` accepts a Discord timestamp code (`<t:1795871220:F>`, e.g. from hammertime.cyou), unix seconds, or plain text in `Events:DateTimeFormat`
- `/event list` – open and closed events with response counts
- `/event add event user [character] [even_if_no] [tell]` – sign someone up, also after sign-ups close
- `/event remove event user [tell]` – take someone off; they count as No and aren't reminded
- `/lead register user character server class [event]` – register someone else, and sign them up
- `/lead unregister member [tell]` – the same as that person's own `/unregister`: they leave open events and get no sign ups or pings until they `/register` again
- `/members view [class]` – everyone registered
- `/event repost event [channel] [style]` – sends the post again with everything in it, deletes the old one
- `/event backup event`, `/event restore file [replace] [channel]` – an event as a text file, and back. A copy of every event is also kept in `storage/backups`
- `/event reschedule event time [ping]` – new time, answers and parties stay
- `/event close | cancel | reopen event`
- `/event ping event who [message]` – ping everyone who said Yes, hasn't answered, is in a party or isn't. No waiting between pings, only the same group twice within 30 seconds is stopped (a double click)
- `/event takeover event` – become the event's Lead, so Lead pings go to you
- `/reminders [preset] [custom] [event]` – menus to pick a preset, add a reminder for a group (who → when → where) or for picked people, up to 25 (now, once, or until they answer), and remove one. "Now" pings right away; picked people get one DM each, or one channel message that mentions all of them. Typing a preset or custom text still works. Without `event` it changes the whole server, and reminders for one person then go out for every event
- **Manage** button on the event post (Leads) – a private panel: a menu per party slot (picking someone from another slot swaps them, "empty" takes them out), sign people up (with a character menu for people who have several), change someone's character, take people out of their party (they stay signed up, so they can be placed again right away), take people off (they count as No; several at once; switches for "Message them" and "Also if they said No", both off by default), ping a group, reschedule (with or without a ping), close or reopen, settle parties, and the event's reminders
- `/party assign event user party slot` – place a signed-up member; slot autocomplete shows who holds each slot; a taken slot is swapped
- `/party unassign event user`, `/party clear event`
- `/party settle event [settled]` – parties are final: everyone in a party is told their spot
- `/party view event [public]` – parties with class/CP plus the unassigned list

## Configuration

`appsettings.json`:

- `Sanctuary:Classes` – class list offered by autocomplete and accepted on `/register`.
- `Sanctuary:Parties` – party layout. Each party has a name and a list of slots; add/remove parties or slots to change party size.
- `Sanctuary:SlotClasses` – which classes fit which slot. Decides who is on the waitlist and who gets pinged; Leads can place anyone anywhere.
- `Events:TimeZone` / `Events:DateTimeFormat` – only used when a Lead types plain text instead of a Discord timestamp code (default `Europe/Warsaw`, `yyyy-MM-dd HH:mm`; a server can set its own zone with `/setup time_zone`). Posts always show Discord timestamps, so every viewer sees their own local time.
- `Events:Sanctuaries` – sanctuary names offered in autocomplete; `Events:RestrictToKnownSanctuaries` to only allow those.
- `Sanctuary:ClassIcons` / `ClassIconFolder` – class icon files. The bot uploads missing ones as application emojis on start.
- `help.json` – texts of `/help` in Polish and English.
- `GameServers` – game servers offered on `/register`. Names and tags must be unique.
- `Events:CloseMinutesBefore` – when members' sign-ups close by themselves (default 30 minutes before start, 0 = at start). Change it per server with `/setup close_minutes`. Leads can still manage closed events.
- `Reminders` – default reminder times, how late a reminder may still be sent, Lead ping timing, how soon the same group can be pinged again by hand, how long picked people are remembered in the menus.
- `Profile` – characters per user (`MaxCharacters`), character name length and combat power / gear score ranges.
- `AuditLog:Enabled` / `AuditLog:Verbose` - logging a new server starts with. Change it per server with `/setup logging`.

## Migrations

```powershell
dotnet tool restore
dotnet ef migrations add <Name> --project src/Syncyapper -o Data/Migrations
```

Then rename the generated `<timestamp>_<Name>.cs` / `.Designer.cs` files to `<Name>.cs` / `<Name>.Designer.cs` (no ids in file names).
