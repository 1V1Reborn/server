# 1V1Reborn

A replacement server for the Steam version of 1v1.LOL (4.713), in ASP.NET Core. The Unity project of 4.630, from before Champions, works with it too. It does accounts, loadouts, shop, boxes, trophies, pass and friends, plus matchmaking, rooms and chat.

This is an unofficial fan project, not made or approved by JustPlay or Playtika. You need your own copy of the game. The only game data here is the two files listed at the end.

![The home page, with who's online and the ranking](verification/desktop.png)

## Start

You need the .NET 10 SDK, and Steam running.

```powershell
dotnet run --project OneVOne.Server
```

Then close the game and point it at the server. You only do this once:

```powershell
dotnet run --project OneVOne.Server -- patch "C:\Program Files (x86)\Steam\steamapps\common\1v1.LOL"
```

Start the game from Steam like normal. `unpatch` with the same folder puts the original files back. A Steam update or "verify files" also undoes the patch.

Accounts are in `OneVOne.Server/1v1.db`, which is created on first run. Delete it to start over.

## Website and admin panel

While the server runs, http://127.0.0.1:3551 shows who's online and the ranking. `/admin` gives an account every item and plenty of money, and changes names and balances. Restart the game to see changes.

The admin panel has no password. It only opens in a browser on the PC running the server, and never through a tunnel or proxy. Friends on your network can see the home page.

## Playing with friends

1. Start the server so others can reach it, with the address they'll use:

   ```powershell
   dotnet run --project OneVOne.Server -- --Listen 0.0.0.0 --PublicHost 192.168.1.20
   ```

2. Let TCP 3551 and 4530-4533, and UDP 5055, through the firewall.
3. Everyone, including you, patches with that address at the end: `patch "<game folder>" 192.168.1.20`

Only do this with people you trust, over a LAN or VPN. Traffic is plain HTTP, including Steam login tickets, and match results are whatever the game reports.

## Unity project

The server was also tested with the game opened as a Unity project. That project is made of the game's own code and art, so it isn't in this repo. `VERIFICATION.md` has the results.

## What doesn't work

- Real-money purchases. Coins and tokens work.
- Ads and their rewards, challenges, daily spins, daily rewards, leaderboards.
- Seven shop bundles and two boxes whose contents were missing from the saved config. They refuse the sale.
- Matchmaking rating. Everyone can meet everyone.

Passes, events and albums are the old ones on rotation.

## Tests

```powershell
dotnet test OneVOne.Tests
```

## Where the data came from

`Data/RemoteConfig.json` is the game's own config, saved in [Zordon1337's backend repo](https://github.com/Zordon1337/1v1.lol-custom-backend). `Data/UpgradeCosts.json` is from the game files. Both belong to the game's makers.

## License

[MIT](LICENSE). It covers the code here, not those two data files or the game pictures in `verification/`.
