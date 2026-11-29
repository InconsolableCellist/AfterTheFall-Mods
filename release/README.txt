CustomAvatars 0.9.3 for After the Fall
======================================

Wear your own avatar in After the Fall: in the hub mirror, and when you look down in first
person, with its own hands in place of the game's gloves. Its face follows VRCFaceTracking if you
run it. Friends who also have the mod see your avatar, and its face, in your missions.


Install
-------

1. Install MelonLoader 0.7.3 into the game folder (the MelonLoader installer, pointed at
   AfterTheFall.exe). Start the game once and quit.
2. Copy CustomAvatars.dll into the game's Mods folder:
       <After the Fall>\Mods\CustomAvatars.dll
3. Start the game once more. The mod creates
       <After the Fall>\UserData\CustomAvatars\
   with settings.txt and an empty Avatars folder.
4. Put your avatar into
       <After the Fall>\UserData\CustomAvatars\Avatars\
   An avatar is two files: <name>.navatar and <name>.manifest.json.


Making an avatar file
---------------------

Import "Avatar Exporter (DoE + AtF).unitypackage" (in this folder) into the Unity project of
your VRChat avatar. Select the avatar, then click
    Tools > Foxipso > DoE Avatar Export > Export Selected Avatar + Neutral File (After the Fall)
Unity writes <name>.navatar and <name>.manifest.json into <avatar project>\DoEExport\. Copy both
into the Avatars folder.


Keys (the game window must be in front)
---------------------------------------

F2   next avatar
F3   your avatar on or off (off is the plain game, and other players see your normal body)

Holding a T-pose (arms straight out at shoulder height) for 1.5 seconds rebuilds your avatar if
it ever looks wrong. The small panel at the top left of the desktop window shows your avatar,
the keys, and the other players who have the mod.


Playing with friends
--------------------

Everyone needs the mod, and everyone needs everyone else's avatar files (the .navatar and the
.manifest.json) in their Avatars folder. Swap them before you play. The mod recognises a file by
its contents, so the name does not matter, but an edited or re-exported file does not match.
There is no file transfer. If you lack a friend's file, the panel says "file missing" next to
them and they look normal to you.

Nothing is ever sent while you are in the hub. In a mission or lobby with your party, the mod
says a tiny hello to the other players. Only once every other player in the session has answered
does it send which avatar you wear and your face tracking (about 1.5 kB/s). A player without the
mod gets only the hello, and the game drops it unread. AI companions are never changed.

To switch networking off, set
    net = off
in settings.txt.

Since 0.9.1 other mods can send a few small messages through the same connection. StayPutVR
uses it for biting. Those messages follow the same rules: nothing in the hub, and nothing while
a player without the mod is in the session. Players on 0.9.0 or older drop them.


Settings
--------

<After the Fall>\UserData\CustomAvatars\settings.txt. Changes apply within two seconds, also
while the game runs. The defaults need no editing. The first few keys are the ones a player
might change (avatar, enabled, overlay, net, face, hand_fit, first_person_body); the rest is
marked "Advanced".


Face tracking
-------------

Run VRCFaceTracking and point its OSC output at 127.0.0.1, port 9000 (OSCAddress and OSCOutPort
in %AppData%\VRCFaceTracking\VRCFaceTracking\ApplicationData\LocalSettings.json). VRChat must not
be running, because it holds the same port.


If something goes wrong
-----------------------

Read <After the Fall>\UserData\CustomAvatars\status.md first. The full log of each session is
the session-<time>.md file beside it.

If the game ever crashes while the mod's network code runs, the mod notices at the next start
and keeps networking off for that run (the panel says so). To try again, delete
    <After the Fall>\UserData\CustomAvatars\net-crash-guard.txt
and restart the game.

If your avatar's hands follow yours but its fingers do not move, delete
    <After the Fall>\UserData\CustomAvatars\glove-space.txt
The mod keeps there how it reads the game's finger data, and decides again without it.

To uninstall, delete Mods\CustomAvatars.dll.
