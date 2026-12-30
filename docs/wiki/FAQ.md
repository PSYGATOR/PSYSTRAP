# FAQ

**Will I get banned?**
It depends on what you use. PSYstrap doesn't inject into Roblox, touch its memory or bypass the anti-cheat, and it changes the same files Bloxstrap does.

Macros, smart macros and anti-AFK are the risky part. Roblox's [third party app policy](https://en.help.roblox.com/hc/en-us/articles/37924211313044-Creator-Third-Party-App-Policy) doesn't allow apps to fake clicks or automate things like moving in a game, with possible exceptions for games built around being AFK. We don't know if they'd use that against a strap, but you could get banned for it. They only do something if you turn them on or start them, so leave them off if you don't want the risk. Some games have their own rules against macros as well.

**Is this made by Roblox or the Bloxstrap people?**
No. It's based on [Bloxstrap](https://github.com/bloxstraplabs/bloxstrap) (MIT license) but it's a separate project.

**Can it limit how much internet Roblox uses?**
Not really. If you cap Roblox's connection you just rubber band and disconnect. Potato mode makes each window download a lot less, and minimizing windows you're not using helps too.

## Common problems

**Roblox won't open, crashes on start or acts weird**
Press "Fix Roblox" on the Home page. It checks if Roblox itself is down, closes Roblox, clears its cache and installs a fresh copy. Your mods, PSYstrap settings and Roblox settings stay, and you stay signed in. Games download their stuff again the first time you open them. Close Roblox Studio first, it uses the same cache.

**My game lags**
Press "Lag check" on the Home page, or "Why am I lagging?" in the Insert menu while you're playing. See [Overlay](Overlay.md#in-game-menu).

**Settings or the shortcuts won't open after installing**
You probably installed from an exe in a `bin` folder. Get `PSYstrap.exe` from the [releases](https://github.com/PSYGATOR/PSYSTRAP/releases/latest) and run that instead.

**My skybox goes away after I join**
That game has its own sky. See [Skybox](Skybox.md).

**FPS says n/a**
See [Overlay](Overlay.md#fps-says-na).

**The overlay isn't showing**
It doesn't work in exclusive fullscreen, use windowed or F11. It also hides when Roblox isn't the focused window.

**The FPS cap didn't change**
Roblox only reads it when it starts. Use "Restart to apply" on the Speed page of the in-game menu.

**Opening a second Roblox just switches to the first one**
Turn on Multi-instance in the Instances window and close all your Roblox windows once.

**"Roblox refused ... saved sign-in"**
The login expired (password change, logged out everywhere etc). Click Add account and log in again.

**Roblox has no sound**
If you have more than one Roblox open, only the one you clicked into last has sound. See [Gameplay](Gameplay.md#mute-windows-in-the-background). If it's the only window, check the Windows volume mixer.

**It rejoined when I didn't want it to (or didn't when I did)**
Turn "Rejoin when you get disconnected" off in Settings > Gameplay. If it got it wrong, send the log (see below), the disconnect reason is in there.

**A desktop shortcut says the favourite isn't there anymore**
You deleted that favourite. Add it again in Settings > AFK & launching and make a new shortcut.

**The scheduled launch didn't open**
Your PC has to be on and you have to be logged in at that time. Check that it's ticked, and that you pressed Save after adding it. The tasks are in Task Scheduler under a PSYstrap folder.

**Roblox disappeared from the taskbar**
That's minimize to tray. Left click the PSYstrap icon in the tray by the clock to get it back, or turn it off in Settings > Gameplay.

**I want the old loading window or the plain look back**
The loading window is picked in Settings > Appearance (the PSYstrap one is where the logo gets drawn in). The hand-drawn look comes with the PSY theme, also in Appearance; the Dark and Light themes look like normal Bloxstrap.

**The phone remote won't load on my phone**
Your phone has to be on the same Wi-Fi as the PC, Roblox has to be open, and the phone remote has to be on (Settings > AFK & launching). If Windows asked about the firewall and you clicked Cancel, allow PSYstrap in Windows Security > Firewall > Allow an app through firewall (private networks).

**All my Roblox windows got minimized**
That's "Minimize Roblox when you're away". Move the mouse and they come back, or turn it off in Settings > AFK & launching.

**A window closed and reopened by itself**
Check AFK history at the bottom of Settings > AFK & launching. It says why: crashed, froze, stuck joining or went over the RAM limit.

**My smart macro never does anything**
Take a new screenshot in the editor and click Test. Also check the Roblox window is visible, focused, and the same size as when you made it.

## Logs and reporting bugs

Logs are in `%LocalAppData%\PSYstrap\Logs`. If something's broken, [open an issue](https://github.com/PSYGATOR/PSYSTRAP/issues/new) and say what you did and what happened, and attach the newest log. Logs don't have passwords or saved logins in them, but they do have your Windows username in file paths, so have a quick look before you post one.
