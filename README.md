# Syncyapper

Discord sign-up bot for Aion 2 Sanctuary runs. C# / .NET 10, Discord.Net, SQLite.

## Setup

1. Discord Developer Portal → your app → **Bot**: copy the token, enable **Server Members Intent**.
2. Invite with scopes `bot` + `applications.commands`.
3. Put your IDs and token in user-secrets (never commit the token):

```powershell
cd src/Syncyapper
dotnet user-secrets set "Bot:Token" "<bot token>"
dotnet user-secrets set "Bot:GuildId" "<server id>"
dotnet user-secrets set "Bot:LeadRoleId" "<lead role id>"
dotnet user-secrets set "Bot:MemberRoleId" "<member role id>"
```

Alternatively copy the `Bot` section into `src/Syncyapper/appsettings.Local.json` (git-ignored).

4. Run:

```powershell
dotnet run --project src/Syncyapper
```

The SQLite database (`syncyapper.db`) is created/migrated on start. Logs go to the console and `logs/`.

## Configuration

`appsettings.json`:

- `Sanctuary:Classes` – class list shown in the profile dropdown.
- `Sanctuary:Parties` – party layout. Each party has a name and a list of slots; add/remove parties or slots to change party size.
- `AuditLog:Enabled` – basic log (sign up / withdraw / register times).
- `AuditLog:Verbose` – broader log (party moves, notifications, profile edits).
- `AuditLog:ChannelId` – optional Discord channel to mirror the log into (0 = off).

## Migrations

```powershell
dotnet tool restore
dotnet ef migrations add <Name> --project src/Syncyapper -o Data/Migrations
```
