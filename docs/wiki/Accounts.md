# Accounts

Save your accounts once and open any of them later without logging in through your browser.

## Adding one

In the Instances window, click "Add account". The normal Roblox login page opens. Log in like you usually would (2-step verification works). That's it, the account shows up in the list.

## Is this safe?

- PSYstrap never sees your password. You type it into Roblox's page, and PSYstrap only keeps the login Roblox gives back after.
- That login is encrypted with Windows (DPAPI) so it only works for your Windows user on this PC. If someone copies `Accounts.json` to another PC it's useless.
- It's only ever sent to roblox.com and never goes in the log files.
- The login page uses a temporary browser profile that gets deleted after, and it can only load roblox.com.

## Opening accounts

Tick the accounts you want, choose where to send them and click Launch:

- **Join (name)'s server** - puts them in the same server another one of your windows is in. Shows up once that window is in a game. Good for getting alts into your main's server without friending them.
- **Smallest server of a game** - the emptiest public server of a game
- **Any server of a game** - any public server

For the last two, type the place ID. It's the number in the game link: roblox.com/games/**1234567890**/...

They all open at the same moment, each in its own window. Multi instance gets turned on automatically. If your PC struggles with that, turn off "Open accounts all at once" and they open one by one, about 12 seconds apart.

## Bring my alts

One button that sends all your alts to the server you're in. It's in the [in-game menu](Overlay.md#in-game-menu) (tap or hold Insert), and next to each window in the Instances window as "Bring alts here".

- Alts that are already in your server stay where they are.
- Alts in another server or game get closed and reopened in yours.
- Alts that aren't open yet get a new window.

If the server doesn't have room for everyone, it says who didn't fit. To leave an account out, untick "Comes with Bring my alts" next to it in the Instances window, or switch it off on the menu's Alts page. Some games put you in a special server nobody can be sent to from outside, and then it tells you that instead.

## How long do they last?

They stay until you remove them. But Roblox can log the session out if you change that account's password, use "log out of all other sessions", or don't use it for a long time. Logging out on your phone or browser doesn't affect it.

If one stops working you'll see "Roblox refused ... saved sign-in". Just click Add account and log into the same account again, it replaces the old one.

## Removing one

Click the bin icon next to it. That only removes it from PSYstrap, your actual account isn't touched.
