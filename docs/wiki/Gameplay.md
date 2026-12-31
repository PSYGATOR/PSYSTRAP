# Gameplay

Settings > Gameplay. Stuff for normal everyday playing. Remember to hit Save at the bottom.

## Rejoin when you get disconnected

On by default. If Roblox drops you (lost connection, server shut down) PSYstrap closes that Roblox and opens it again in the same server. If the server shut down it puts you in another server of the same game instead.

It doesn't rejoin if:

- you left the game yourself or closed Roblox
- you got kicked or banned
- you joined from somewhere else on the same account ("you have joined a game from another device")
- it already rejoined 3 times in the last 10 minutes, so it can't get stuck in a loop

If you're on a [saved account](Accounts.md) it comes back as that account.

## Anti-AFK

Off by default. Roblox kicks you after 20 minutes of not doing anything. With this on, PSYstrap moves the mouse by 1 pixel and taps right click after 15 minutes of no input (you can change it to 5, 10 or 18).

If the Roblox window is in the background it waits until you haven't touched your PC for a minute, quickly does the wiggle in Roblox, then puts you back in the window you were using. Macros playing count as activity, so it won't get in their way.

This is fake input, so it can break Roblox's rules just like macros. Read the warning on the [Macros](Macros.md) page.

## Mute windows in the background

On by default. With more than one Roblox open, only the window you used last makes sound. The others get muted in the Windows volume mixer and come back when you click into them.

Windows remembers a mute per app, so if you close a window while it's muted it would open muted next time. PSYstrap unmutes it when it opens, so you don't have to go into the volume mixer.

## Reopen Roblox if it crashes or freezes

On by default. If Roblox crashes, or stops responding for a whole minute while you're in a game, PSYstrap opens it again and puts you back in the same server (as the same saved account). Closing Roblox normally doesn't count as a crash. It shares the "3 times in 10 minutes" limit with rejoining.

## Roblox windows

**Turn off Roblox's crash reporter** (on by default) - every Roblox window starts a RobloxCrashHandler process whose only job is sending crash reports to Roblox. PSYstrap closes it as soon as it starts, which saves a bit of RAM per window. It only touches the ones from PSYstrap's own copy of Roblox, not Studio's.

**Minimize to tray** (off by default) - a minimized Roblox disappears from the taskbar, so a pile of AFK windows doesn't fill it up. Left click the window's PSYstrap icon in the tray (bottom right, by the clock) to bring it back. The window keeps running the whole time.

**Recap when you leave a game** (on by default) - a little popup saying how long you played, and how long today in total.

**Game icon on the Roblox window** (on by default) - the title bar, taskbar and Alt+Tab show the icon of the game that window is in instead of the Roblox logo, so you can tell your windows apart. It goes back to the Roblox logo when you leave the game. The PSYstrap loading window also shows the game's icon and name when you open a game, and the Instances window shows each account's profile picture with the game it's in.

**Join links you copy** (off by default) - while Roblox is open, copying a Roblox game link, private server link or share link pops up "Play this game?". Click it to go.

**Sort screenshots by game** (off by default) - new screenshots in Pictures\Roblox get moved into a folder named after the game you took them in.

## Game booster

Off by default. While any Roblox is open:

- **High performance power plan** - switches Windows to it. Some laptops don't have that plan, then nothing changes.
- **Close these apps** - closes the apps you list. Use the names from Task Manager's Details tab without .exe, separated by commas, like `chrome, Spotify, EpicGamesLauncher`. It asks them to close normally first (so they can save), and only forces them after 8 seconds.

When the last Roblox closes, the old power plan comes back and the apps it closed get opened again.

## Remap keys

Make a key or mouse button act like a different one, only while Roblox is the focused window. Outside Roblox your keys do what they normally do.

Pick or type the two names and press Add. Some examples:

| From | Acts as | Why |
|---|---|---|
| Mouse4 | E | interact with the side button |
| Mouse5 | LeftShift | sprint on the other side button |
| CapsLock | LeftCtrl | shift lock on a key you don't use |
| MouseMiddle | F | |

Key names are the normal ones: letters, numbers `0`-`9`, `F1`-`F12`, `Space`, `LeftShift`, `LeftCtrl`, `LeftAlt`, `Tab`, `CapsLock`, `Enter`, `Up`/`Down`/`Left`/`Right` and so on. Mouse buttons are `MouseLeft`, `MouseRight`, `MouseMiddle`, `Mouse4` (back) and `Mouse5` (forward).

Each key or button can only have one remap. Adding a new one for the same key replaces the old one.

## Keyboard as a controller

Some games only take a controller, or work better with one. With this on, Roblox thinks an Xbox controller is plugged in, and you play it with your keyboard.

**Some games ban you for this.** They call it device spoofing. Use it at your own risk. PSYstrap can't tell you which games mind.

Turn it on here or in the in-game menu under Controller. If Roblox is already open, press "Rejoin this server" after turning it on. Roblox has a bug where it often ignores controllers until it's closed. PSYstrap gets around that by opening Roblox's home page first and joining from there, so you see that page for a few seconds. You join as the account that's signed in to Roblox. Saved accounts opened from PSYstrap can't go that way, so there it only works about half the time. If your keys do nothing, press F2 and rejoin. The controller shows up right after you join a game. There's a "PAD" line with your counters that tells you if it's on.

**Press F2 to pause it.** While it's on, W, A, S, D and the other keys belong to the controller, so you can't type in the chat. F2 gives you your keyboard back, and F2 again turns the controller on.

### Change the keys

Open the PSYstrap menu in the game and go to **Controller**. Click a button, then press the key you want for it. It works right away. Esc keeps the old key, and a right click takes the key off. If another button already had that key, it loses it.

You can do the same here in Settings.

These are the normal keys. "Put the normal keys back" brings them back.

| Key | Controller |
|---|---|
| W A S D | left stick (walk) |
| Arrow keys | right stick (camera). Tap for a small turn, hold to turn faster |
| Space | A (jump) |
| E | X (use) |
| C, R | B, Y |
| Q, F | left and right bumper |
| X, Right Ctrl | left and right trigger |
| Left Shift, V | left and right stick press |
| 1 2 3 4 | D-pad up, right, down, left |
| Tab, B | Menu and View button |

### A setup for each game

In a game, turn on **Own setup** on the Controller page. From then on that game has its own keys, its own mouse switch and speed, and its own on/off switch. It comes back by itself every time you join. All other games keep using the normal setup.

- To use the controller in only one game, turn it on in that game's own setup and leave it off for every other game.
- **Copy from** takes over the setup of another game.
- Turning Own setup off goes back to the normal one, but keeps what you saved.
- In Settings, **Setup for** lets you change or delete the one of any game.

### Use the mouse for the camera

Turn on **Mouse moves the camera** if you don't want to look around with the arrow keys. Your mouse is then the right stick, left click is the right trigger and right click is the left trigger. The slider sets how fast it turns. In the middle it turns about as much as your mouse normally does.

You don't have a cursor while it's on. Press F2 to get it back, for example to click a menu. A controller stick can't turn faster than 240 degrees a second, so a fast flick takes a moment to catch up, and a really big one won't turn as far as you're used to.

**Leave this off in shooters.** Roblox itself has no aim assist, but some shooters add it for controller players. With a mouse on top that's cheating, and it's what games ban for.

### Good to know

- **It needs a driver called ViGEmBus.** It's free and lots of controller programs use it, so you may have it already. If not, there's a button that opens its download page. The people who made it don't update it anymore, but it still works.
- If the mouse option is off, leave your mouse alone while you play. If you move it, Roblox switches back to mouse and keyboard until you walk or turn again.
- With several windows open, only the one you're playing gets the controller.
- If a key also has a remap, the controller goes first.
- Macros you record don't see the keys that go to the controller. Pause it first.
- A game can still check in other ways if you have a keyboard, so it may not work everywhere.

## Game profiles

Give one game its own FPS cap or potato mode. For example potato mode on for an AFK game, and 240 FPS for a game you actually play.

Paste a place ID or a roblox.com/games/... link and press Add, or press "Add the game I'm in" while you're in it. Then pick the FPS cap (Custom lets you type any number), potato mode and mods for it. "Normal setting" means it uses whatever you have set on the [Overlay](Overlay.md) page.

**Mods** switches to a mod profile (fonts, sounds, sky...) for that game. You make mod profiles on the Mods page: set the mods up how you want, type a name, and press "Save current mods". Your normal mods come back when you open a game without one. All Roblox windows share one Roblox folder, so with several windows open the one you launched last decides the mods.

A profile kicks in when you open that game from the website, a link or the account launcher. It does nothing if you open Roblox on its own and then pick the game inside Roblox, because PSYstrap can't know the game before Roblox starts.

## Playtime

PSYstrap counts how long you play each game and shows your top games here: today, the last 7 days and all time. It's only stored on your PC (`%LocalAppData%\PSYstrap\Playtime.json`).

You can also put "Playtime today" for the game you're in on the [overlay](Overlay.md).

## Friend alerts

Off by default. A popup in the corner of your screen when someone on your friends list starts playing a game. Click it to join them.

It needs a [saved account](Accounts.md), because Roblox only tells you where your friends are if you're logged in. Pick which account's friends to watch. It checks once a minute while Roblox is open. If a friend has joins turned off in their privacy settings you get the alert but can't follow them in.

With a few Roblox windows open, only one of them does the checking, so you don't get the same popup 3 times.

## Game updates

Off by default. A popup when a game on your list gets an update. Click it to play. Add games with a link or place ID, or press "Add my most played" for your top 5 of the last 30 days, then hit Save.

Windows' Task Scheduler starts the check every 15 minutes, so it works with Roblox and PSYstrap closed. Roblox only says when a game was last changed, not what changed, so small fixes count too and now and then the alert is for nothing big. You get at most one alert per game every 3 hours.

No popups at all? Check that Do not disturb is off in Windows Settings > System > Notifications. It hides every PSYstrap popup, friend alerts too.

## Discord

These go with the Discord options in Settings > Integrations. "Show game activity" has to be on there.

**Show server info** - adds the player count of your server (shows as "3 of 12" next to the status) and the region, if "Query server location" is on in Integrations.

**Follow the window you're using** - Discord only has one status. With more than one Roblox open it shows the game in the window you clicked into last. Turn it off and it sticks with the first window you opened.

**Your own Discord app ID** - leave it empty and it uses the normal app. If you want Discord to say your own app name:

1. Make an application on the [Discord developer portal](https://discord.com/developers/applications). The name you give it is what shows up as "Playing ...".
2. Under Rich Presence > Art Assets upload an image called `psystrap` (the PSYstrap logo is in `fork/branding` in this repo).
3. Copy the Application ID into this box and save. It's used next time Roblox opens.

**Hidden games** - games on this list show up on Discord as just "Playing Roblox". No name, no picture, no join button. Add one with a place ID or link, or press "Hide the game I'm in". You can also hide or unhide the game you're in from the in-game menu (Insert), and it changes straight away.
