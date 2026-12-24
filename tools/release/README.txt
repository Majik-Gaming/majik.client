Majik - desktop client (alpha)

How to play
1. Unzip this folder anywhere (it is portable: nothing is installed).
2. Double-click Majik.exe.
   Windows may show "Windows protected your PC" because the program is not signed:
   click "More info", then "Run anyway".
3. "Play against the bot", or "Play a friend" (below).

Play a friend
- Both of you need this same version of Majik.
- One of you hosts: Play a friend > Host a game > pick a deck. Copy the invite it shows
  (it looks like 100.101.1.2:42420#K7FQ2M) and send it to your friend.
- The other joins: Play a friend > Join a game > pick a deck > paste the invite > Join.
- Your friend's computer has to reach the host's. The easiest way: both install Tailscale
  (free, tailscale.com), sign in, share the host's computer with your friend, and use the
  Tailscale address (the host's screen lists it first). Otherwise the host forwards TCP port
  42420 on their router to their computer and shares their public address.
- Windows may ask the host to allow Majik on the network: allow it for private networks.
- If the connection drops, the game waits 90 seconds for the player to come back.
- The host's computer runs the game. Play with people you trust.

Notes
- Card images are downloaded from Scryfall the first time each card is shown and kept
  on your computer. Without internet the cards are drawn as plain frames.
- "Get precon decks" downloads deck lists from MTGJSON (mtgjson.com, MIT licence, see
  NOTICE) only when you ask, and keeps them on your computer.
- Settings and the image cache live in your user folder, not in this folder.
- This is an early alpha: some cards are not implemented and some rules may be wrong.

Majik is open source under the Apache License 2.0 (see LICENSE and NOTICE).
Magic: The Gathering is a trademark of Wizards of the Coast. Majik is not affiliated with,
endorsed by or sponsored by Wizards of the Coast.
