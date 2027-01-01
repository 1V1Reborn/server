# Verification

Checked 2027-01-01 on Windows 11 with .NET SDK 10.0.404 and 1v1.LOL 4.713.

## Setup

- .NET 10 SDK, Steam signed in, game installed.
- Start: `dotnet run --project OneVOne.Server`
- The game was tested on a patched copy. The Steam install was not changed.

## Checks

| Criterion | Command or action | Expected | Observed | Result |
|---|---|---|---|---|
| Starts from nothing | Start command in a copied folder with an empty NuGet cache | Answers HTTP, creates its database | Answered after 4 s, `1v1.db` created | PASS |
| Automated tests | `dotnet test OneVOne.Tests` | All pass | 32 of 32 | PASS |
| Accounts survive a restart | `Accounts_survive_a_restart` | Same id and name after restart | Same | PASS |
| Fake login refused | `A_bad_ticket_gets_nowhere` | 401 over HTTP, refused on Photon | Both refused | PASS |
| Boxes and rewards in the config | `Every_box_spin_and_reward...` | Everything can be handed out, or the sale is refused | 2 boxes and 7 bundles have missing contents and refuse | PASS |
| Matchmaking, rooms and chat | Two clients built on the game's own Photon DLLs | Match, sync, host change, rejoin, chat | 18 of 18 | PASS |
| Replies fit the game | The game's own classes read 43 replies | All parse | 42 parse. `friends/friendData` needs Unity running, so it can't be checked this way | NOT RUN for that one |
| Real game logs in | Patched copy, real Steam ticket | Lobby loads | Lobby and profile loaded, Photon and chat connected | PASS |
| Real game: pass and boxes | Used in the running game | Saved to the account | 1 pass reward claimed, 2 boxes opened | PASS |
| Real game: real-money item | Clicked in the shop | Clean refusal | Refused 3 times | PASS |
| Chat reconnect loop | Count failures in the game log | 0 | 359 with the old patch, 0 with this one | PASS |
| Practice map | Entered with an earlier build | Loads | Loaded | PASS |
| Names stick | `Any_name_the_game_lets_you_type_is_kept`, then renamed from the running game | Saved | Names under 3 characters used to be refused. Now all are saved | PASS |
| Website | Home page and admin panel at 1280 and 375 px wide | No overflow, usable by keyboard | Fits, focus is visible, saving a name works. Checked in Chromium only | PASS |
| Admin panel gives everything | `/admin` on a real account, then the game | All items owned | New skins and level 50 weapons used in a match | PASS |
| Admin panel is local only | `The_admin_panel_saves_for_you_and_refuses_everyone_else` | Refused over the network, a tunnel or without its form token | All refused | PASS |
| Players find each other | `Two_players_get_matched...` and `Players_with_different_trophies...` | Same room | Both failed before the fixes: each player waited in a room of their own | PASS |
| Online 1v1 between two real games | Two copies of the exe on one PC, 1v1 Clash, twice | Full match, result saved for both | Won 2-1, then a rematch with 20 and 0 trophies. Both saved for both players | PASS |
| Play over a LAN | `--Listen 0.0.0.0 --PublicHost ...` | A second PC connects | | NOT RUN |

## Evidence

- `verification/tests.txt`
- `verification/desktop.png`, `mobile.png`, `admin-desktop.png`, `admin-mobile.png` (made-up players)
- `verification/game-photon-client.txt`
- `verification/game-classes.txt`

The last two came from throwaway programs that load the game's DLLs, so they aren't included here.

## Limitations

- The last change gives new accounts an empty challenge record, to stop a null error in the lobby. It passed the checks above but the full game hasn't been restarted with it.
- The game logs about 90 null errors from `AdsManager` in its first seconds. They come from the game asking about ads before its ad manager exists.
- The online 1v1 used one Steam account. A throwaway test server told the second copy apart, the real one has no such exception.
- If two players press Play within the same few milliseconds they can still miss each other. Cancel and search again.
- The server trusts match results from the game, so cheating your stats is easy.
- The admin panel has no password. Anyone using the server PC can open it.
- "Give everything" leaves trophies and album stickers alone.
- A stolen Steam ticket could be reused to log in as that player. Chat identifies players by IP address.
- Some shop pictures are missing because the game's image hosts no longer have them.

## Unity project (`%USERPROFILE%\1v1-unity`, outside this repo)

### Setup

- Unity 2022.3.53f1 with a free Personal licence. Keep Unity Hub open. Open the project through `%USERPROFILE%\1v1-unity`, a link to `1v1-unity/`: the real path is too long for Windows.
- Open `Assets/Scenes/InitialScene.unity` and press Play.
- Start the server first. The address is `ServerHost` in `Assets/Scripts/1v1/ApiUrls.cs`.
- Build: menu `1v1.LOL > Build Windows exe`, output in `1v1-unity/Build/`.

### Checks

| Criterion | Command or action | Expected | Observed | Result |
|---|---|---|---|---|
| Game code compiles | C# 9 compiler with Unity 2022.3.53f1's own libraries | 0 errors | 0 errors in all four game assemblies and the editor scripts | PASS |
| Scene and prefab scripts point at source | Rewiring tool, unmatched count | 0 unmatched | 192,607 links for the game's code and 383,175 for Unity's packages, 0 unmatched | PASS |
| Project opens in Unity | Batch mode import | Imports | 17,608 files imported, exit code 0 | PASS |
| Boots and logs in | Play from `InitialScene` with the server running | Main menu | Steam login, Photon connected, main menu at 115+ fps | PASS |
| Menu looks right | Same run | No error-pink | Main menu draws with no pink | PASS |
| Custom shaders draw in the editor | Draw all 143 on a test quad | Only the FallbackError shaders are pink | 138 draw. The 5 FallbackError shaders are pink by design | PASS |
| Custom shaders survive a build | Full build, then a second one from cache | Every custom shader in the build is an original | 84 of 84 both times | PASS |
| Loads a map | Practice from the editor | Map loads | `NormalMap` ran 60 s at 123 to 154 fps, no pink | PASS |
| Windows exe | Build menu, then played | Runs, loads maps | Menu, two maps and building worked at 275 fps, no pink | PASS |
| Animations with a weapon out | `AnimationCheck.Run` | Legs move | 0 to 5 degrees before the fix, 84 after, with every weapon | PASS |
| Animations in the exe | Walked with a gun, walked and jumped with the pickaxe, online | Legs move | They do | PASS |
| Interface fades | Look up every component the 123 affected animations point at | All exist | 945 links pointed at missing libraries, now 0 | PASS |
| Interface fades in the exe | Loaded a Clash map and played the score animation | The dark glow fades out | Opacity 1.00 to 0 in 2 s, and it stays at 0 | PASS |
| Menu speed | Same run with 2 and with 74 Trophy Road tiles, then old exe against new exe | Faster | 382 and 357 fps against 275 in the same run. 319 to 327 fps before, 440 after with Spotify paused | PASS |
| Menu memory | Old exe against new exe, capped at 144 fps | Less | 2,600 to 1,470 MB private, video memory 1,177 to 430 MB | PASS |
| Map speed | Old exe against new exe, uncapped | Not slower | 540 to 554 fps before, 461 after with Spotify paused. Other apps still used 1 to 2.5 cores. Corrected for that, 6 to 14% slower, cause unknown. Holds 144 fps when capped | NOT RUN under equal conditions |
| Trophy Road builds its tiles | Jumped to rank 40, then rank 10 | Same position as the old exe | Same, 74 different tiles | PASS |
| Shop and season images | Opened both screens | Images load | They do | PASS |
| Chat after a server restart | Restarted the server while the game ran | A retry every 3 s | 8 tries in 25 s, was 854 with 454 threads. Tested with the code in a copy of the old exe | PASS |

### Evidence

- `verification/unity-compile.txt`
- `verification/unity-links.txt`
- `verification/unity-boot.txt`
- `verification/unity-menu.png`
- `verification/unity-shaders.txt`
- `verification/unity-map.png`, `unity-exe.jpg`, `unity-1v1.png`
- `verification/unity-animations.txt`
- `verification/unity-performance.txt`

### Limitations

- 90 methods that were stripped from the libraries were added back. Most only throw an error, because the shipped game never used them.
- Custom shaders can't be edited, because their source is gone. `ShaderRestorer` copies the original compiled ones into each build.
- The ripper dropped the animation masks. They were rebuilt from the original files, in `Assets/AvatarMask`.
- The injected-code check was removed: it only knew the original files, so it closed every rebuilt exe. The speed and memory checks are still there.
- Trophy Road builds 72 of its 74 tiles on the first open after each menu load, so a jump to a far rank takes about 4 s instead of 1.3 s. After that the menu is as slow as before until it reloads.
- After a server restart the chat keeps being refused until the game is restarted, because the game doesn't log in again.
- The exe shares its settings with the Steam copy. The unconverted files are in `1v1-archive/unity-shaders-original.zip`.
- `UniTask.dll` had a method stripped out. It was added back so new `async UniTask` code compiles. Other third-party DLLs are stripped too.
- The built-in browser (`zf_cef`) isn't copied in. The game used it for payment pages.
- The art, sound and code still belong to the game's owners, so the project is in `.gitignore`.

## 1v1.LOL 4.630 Unity project (`1v1.LOL-4.630-unity`, outside this repo)

### Setup

- Steam depot 2305791, manifest 4957353387300356637 (21 February 2024, the last build before Champions). Ripped with AssetRipper 2.1.0, code decompiled with ilspycmd 11.2.0.
- Made for Unity 2022.3.53f1. The game shipped with 2021.3.28f1, so the first open upgrades the assets.
- The server address is `ServerHost` in `Assets/Scripts/1v1/DPDALBJHNNF.cs`.

### Checks

| Check | Expected | Observed | Result |
|---|---|---|---|
| Compile all four code assemblies with csc against Unity 2022.3 | 0 errors | 0 errors, 2,276 files | PASS |
| Script links in scenes, prefabs and assets | None on removed DLLs | 439,992 links, 0 on removed DLLs | PASS |
| Script links in animation clips | None on removed DLLs | 649 in 82 clips were, now 0 | PASS |
| Animations with a weapon out | `AnimationCheck.Run` makes the legs move | 0 to 5 degrees before the masks were restored, 84 after, with every weapon | PASS |
| Custom shaders | No pink in the menu, shop or Practice map | None, after converting all 77 | PASS |
| Scenes in the build list | 29 found with matching IDs | 29 found, 0 mismatched | PASS |
| Asset bundles against the shipped game | Identical | Identical | PASS |
| Import in Unity 2022.3.53f1 (batch mode) | No compile errors | Exit 0 after 650 s, 0 compile errors, 15,136 imports | PASS |
| Press Play in the editor | Reaches the menu with no errors | Menu, battle pass and shop open with no exceptions | PASS |
| Play against OneVOne.Server | Logs in and joins a room | Logged in, connected to Photon, played on the Practice map at 131 to 154 fps | PASS |
| No champions in the 4.630 shop | 0, with everything else still there | 14 slots removed, no other item missing, no day left empty. Checked in the config, not in the game | PASS |
| No champions in 4.630 boxes | `Only_the_old_version_has_boxes_without_champions` | 460 champion drops before the fix, 0 after, and no box left empty. 4.720 still gets them. Not checked in the game | PASS |
| Changing skin in the menu | The character changes right away | Before: the old one vanished and the loading circle never stopped. After: 5 of 5 switches showed in 0.1 to 0.8 s | PASS |
| Neko Nova in the game | Shows and moves in the menu, locker and Practice | Idle, holding a rifle and running, at 132 fps. No exceptions after login | PASS |
| Neko Nova on the server | `Neko_Nova_only_exists_in_the_old_version` | 4.630 gets her, 4.720 doesn't | PASS |
| Online match between two 4.630 players | They see each other | Not tried | NOT RUN |
| Buying, boxes, upgrades and match rewards | Work like in the newer version | Not tried | NOT RUN |
| Build an exe | Starts, no pink shaders | Not tried | NOT RUN |

### Limitations

- The shipped code was obfuscated: about 60% of method names and 40% of type names in the main assembly are random letters.
- The server sends 4.630 the last live config, minus the champions in its shop and boxes. The box art still shows champions. Values 4.630 doesn't know are skipped and logged as `[config]`.
- Skins, weapons and pass rewards added after 4.630 are left out of its menus.
- The build script leaves out `ShaderRestorer`, so custom shaders may be pink in an exe.
- Opening the newer version takes Neko Nova off, because she only exists in 4.630. Her tail doesn't move on its own.
- `patch` doesn't recognise the original 4.630 game yet, so only the Unity project points at the server.
- Not recovered: the Crowdin translation plugin (missing from the shipped files), one font atlas image and the `SprintAbility` data.

### Evidence

- `verification/unity-4630-menu.png`
- `verification/unity-4630-shop.png`, taken before the champions were removed
- `verification/unity-4630-match.png`
- `verification/unity-4630-animations.txt`
- `verification/unity-4630-neko-nova.png`
