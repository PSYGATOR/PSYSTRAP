# Overlay

Small counters in the corner of the Roblox window, plus a menu and a quick wheel you open with Insert. It's its own window sitting on top of Roblox, not something inside the game.

## Counters

- **FPS** - green at 55+, yellow at 30+, red below 30
- **CPS** - left | right clicks in the last second (only counts while Roblox is focused)
- **RAM** - how much memory that Roblox window is using
- **Session** - how long Roblox has been open
- **Clock** - your PC time
- **Server** - how many players are in your server, plus the region if "Query server location" is on in Settings > Integrations (off by default)
- **Today** - how long you've played this game today, see [Playtime](Gameplay.md#playtime) (off by default)

You can turn each one on/off and pick which corner they go in, either in Settings > Overlay or the in-game menu. They hide when Roblox isn't the focused window.

The overlay works in windowed and F11 fullscreen. It won't show up if you use exclusive fullscreen (the Alt+Enter fast flag), because that draws over everything.

### FPS says n/a

The FPS counter uses Windows performance events, so it needs admin or for your account to be in the "Performance Log Users" group. It only works with Roblox's normal Direct3D renderer, not Vulkan or OpenGL.

## In-game menu

There are two ways to open it, both on the same key (Insert, unless you changed it):

- **Tap it** for the full menu. It goes over the whole game, with pages for your server, shaders, alts, speed, macros and counters. Tap again, press Esc or click next to it to close it. Anything you change saves straight away.
- **Hold it** for the wheel. Move your mouse towards what you want and let go. Let go in the middle and you get the full menu. Esc or a right click cancels.

You can change the key on the Counters page or in Settings > Overlay. If you don't like the wheel, turn off "Hold it for the wheel" in the same place and the key always opens the full menu.

Your character stops walking while either one is open, and the game keeps going behind it, so don't open it mid fight. Roblox doesn't see the menu key, so having it on Right Shift doesn't flip shift lock.

### The wheel

- **Bring alts**, **Hop server**, **Pick server**, **Lag check**, **Potato mode** - the same as in the menu, see below
- **Record** and **Play macro** - same as F6 and F7. They turn into stop buttons while something is recording or playing
- **Rejoin** - restarts Roblox and puts you back in the same server

Rejoin and Hop server close your game, so they count down from 3 first. Press the menu key to stay.

### What's in the menu

**Shaders** - change how the whole game looks. See [Shaders](#shaders).

**FPS cap** - PSYstrap writes this into Roblox's settings file right before Roblox starts. Pick one of the same options Roblox has (default 60, 60, 120, 144, 240), or pick **Custom** and type any number from 5 to 1000, like 75 or 165 to match your monitor. Roblox only reads it on startup, so if you change it while playing, hit "Restart to apply". That closes Roblox and puts you back in the same server.

**Live FPS limit** (experimental) - changes the frame rate while Roblox is running, no restart. Pick Experimental and type a number. Nothing to install and nothing touches Roblox: PSYstrap holds Roblox near your number by limiting how much CPU it gets, checking with the FPS counter every few seconds. It averages out close to your number but swings around from second to second, so it's best for AFK windows, not for playing. Needs the FPS counter to work (admin or the Performance Log Users group).

There's no RivaTuner option: RivaTuner's limiter didn't work on Roblox in testing (Roblox's anti-cheat keeps it out), so it was left out.

It can only bring the frame rate down: if the FPS cap above is 60, a live limit of 90 does nothing. Set the cap high (or Custom) if you want room. The in-game menu shows what the limit is doing right now.

**Frame generator** - draws extra frames between the real ones, so it looks smoother. See [Frame generator](#frame-generator).

**Potato mode** - turns everything down: lowest textures, no grass, no anti-aliasing, lowest detail, graphics level 1. Good for slow PCs, bad wifi (less to download when you join a game) and running lots of windows. It only uses flags that Roblox still allows, and it kicks in next time Roblox opens.

By default potato mode also caps Roblox at 60 FPS, so your alt windows aren't drawing hundreds of frames nobody's watching. You can turn that part off with "Cap at 60 FPS in potato mode". While it's on it overrides your normal FPS cap.

If you're running a bunch of windows, also turn on efficiency mode in the [Instances window](Multi-instance.md).

**Why am I lagging?** - watches your PC and Roblox for about 10 seconds and tells you what's slowing it down, in plain words. It looks at:

- your CPU, graphics card, RAM and disk, and which app is using them up
- your Wi-Fi and internet, separately, so you know which one is the problem
- battery saver, power settings, your screen's refresh rate and Windows recording your game
- Roblox's own FPS, and whether the game's server is lagging (then it's not your PC)

If PSYstrap can fix it there's a button for it, and nothing changes until you press one. Closing an app always asks first. The same check is on the Home page as "Lag check".

**Bring my alts here** - see [Bring my alts](Accounts.md#bring-my-alts). You can pick who comes along right under it.

**Rejoin this server** - closes Roblox and puts you back in the same server, on the same account (if it's saved in PSYstrap).

**Smallest server** - moves you to the emptiest public server of the game you're in.

**Pick a server** - every public server of the game you're in, so you can pick one. See [Server browser](AFK-and-launching.md#server-browser).

**Hide this game from Discord** - your Discord status just says "Playing Roblox" for this game from now on. Press it again to undo. See [Discord](Gameplay.md#discord).

**Instances window** - opens the [Instances window](Multi-instance.md).

## Shaders

These change how Roblox looks, in any game. Open the menu, go to Shaders and click one. You see it straight away, and it stays on until you pick Normal. It's in Settings > Overlay too.

- **Hand drawn** - the PSYstrap look, wobbly marker lines and scribbled shadows
- **Reflective** - wet, shiny ground that mirrors whatever is standing on it
- **RTX** - like the RTX shaders in videos: warm sun, soft shadows on the ground, light rays, strong colours, and lamps and signs that glow in the dark. It's a look and not real ray tracing, so you don't need an RTX card
- **Neon** - everything goes dark and the edges glow
- **Cinema** - richer colours, sharper, and bright things glow
- **Comic book** - flat colours, thick ink and printed dots
- **Dream** - soft pastel glow
- **Retro** - big pixels on an old TV
- **Old handheld** - four shades of green

### How it works

Windows gives PSYstrap a copy of the Roblox window, the same way OBS records one. PSYstrap draws the look on that copy and shows it right on top of Roblox. Your clicks and keys go straight through to the game. Nothing goes into Roblox and none of its files are changed.

**Can you get banned for it?** Nobody has said. Roblox doesn't allow shaders that load into the game (like RoShade), and this doesn't do that. But they haven't said anything about this kind either, so use it at your own risk.

### Good to know

- It works on a flat picture, so shadows and light are guessed. Reflective and RTX guess where the ground is, so a wall in the same colour as the floor can turn shiny with Reflective or get a shadow with RTX.
- Chat, buttons and names get the look too. Small text is hard to read with Retro and you can't really read it with Old handheld.
- It uses your graphics card. Retro and Old handheld are the lightest, Neon and RTX are the heaviest. If your FPS drops, pick a lighter one or make the Roblox window smaller.
- What you see is a few milliseconds behind the real game. Most people won't notice, but turn it off if you're sweating in a PvP game.
- With several Roblox windows open, only the one you're playing gets it.
- It works in windowed and F11 fullscreen, not in exclusive fullscreen (the Alt+Enter fast flag).
- To record it, capture your whole screen. If you capture just the Roblox window you get the normal look.
- While a smart macro or turn taking is running, the shader doesn't show up in screenshots or recordings. That way the macro still sees the game's real colours. You still see the shader.
- It needs Windows 10 version 2004 or newer. On Windows 10 you may get a thin yellow line around Roblox while it's on. Windows draws that and it can't be turned off there.

## Frame generator

Draws new frames in between the ones Roblox makes. Roblox runs at 60 FPS, and on a 144 Hz screen you see 144. Turn it on in the menu under Speed, or in Settings > Overlay. It's off by default, and it works together with the shaders.

The FPS counter then shows both numbers, like "60 → 144". The first one is what Roblox really does, the second one is what you see. Neither is made up: the second one is what Windows says it put on your screen.

### When it does something

It only helps when Roblox is slower than your screen. If Roblox already makes 200 FPS on a 144 Hz screen there's nothing to add, so it waits. That still uses a few percent of your graphics card, because it keeps watching. On a 60 Hz screen it only does something when Roblox is under about 48 FPS.

It works best with an even frame rate. If your game jumps around between 70 and 110, set the FPS cap to 60 and turn this on. The text under the switch tells you what it's doing right now.

### What to know before you use it

- **It's a bit late.** To draw something between two frames it has to wait for the second one. At 60 FPS that's about 30 milliseconds. Fine for obbies, tycoons and driving, not great for PvP.
- **It doesn't make Roblox faster.** Your clicks still only count as often as Roblox makes a real frame.
- **It uses your graphics card.** If that's already at 100%, it takes real frames away, so turn it off. "Why am I lagging?" tells you when that's happening. RTX or Neon on top is a lot for a laptop without its own graphics card, and then you may see less than your screen can show. On such a laptop the processor and the graphics also share their power, so in a busy game Roblox can lose some real frames. The text under the switch tells you when that happens.
- **It's guessing.** While you turn, name tags and other small text that moves can look scrambled, and thin things like poles and fences can tear.
- It stops while another window is in front.

It works the same way as the shaders: on a copy of the Roblox window, with nothing put into the game. Roblox hasn't said anything about this kind, so use it at your own risk.
