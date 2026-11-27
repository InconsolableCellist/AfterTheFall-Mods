StayPutVR 0.1.0 for After the Fall
==================================

Drives a shock device through the StayPutVR desktop app. When a zombie hits you, your device
fires. When a syringe heals you, it vibrates. Bite another player who allows it, and theirs
fires.

How hard a hit shocks depends on how much of the health you had left it took; the hit that
downs you is the strongest. The mod only says how hard, from 0 to 1. The app scales that by the
max intensity you set in it.


What it never does
------------------

- It sends nothing while disarmed, and it starts disarmed on a new install.
- It never changes the game: no health, damage, items or saves. A bite only fires the other
  player's device.
- By default only a zombie hitting you shocks. Friendly fire, your own explosives, falls and the
  environment do not (setting: sources).
- At most one shock every 2 seconds and 15 a minute. The hit that downs you always fires; hits
  while you are down do not.
- No keyboard keys.


What you need
-------------

- The StayPutVR app 1.5.2 or newer for shocks, with OSC Query on (the default). The mod finds
  the app by itself.
- The StayPutVR app 1.5.6 or newer for the heal vibration.
- CustomAvatars 0.9.1 or newer with face tracking, for biting only.
- MelonLoader 0.7.3.

In the app, enable the Shock trigger and set its intensity there. For biting enable Bite, for
the heal vibration the vibrate trigger (1.5.6).


Install
-------

1. Install MelonLoader 0.7.3 into the game folder. Start the game once and quit.
2. Copy StayPutVR.dll into the game's Mods folder:
       <After the Fall>\Mods\StayPutVR.dll
3. Start the game. The mod creates
       <After the Fall>\UserData\StayPutVR\
   with settings.txt and a logs folder.

Do the first session with the device off, or with the app's intensity at its lowest.


Arming
------

Click BOTH thumbsticks in at the same time. A quarter of a second disarms; a second and a half
arms. Both controllers buzz: three short pulses for armed, one long soft pulse for disarmed.
The state is saved in settings.txt (armed = on / off), and you can also change it there.


Biting
------

Needs CustomAvatars with face tracking. Open your mouth, hold it briefly, snap it shut next to
another player's head or hand. bite = on lets you bite; bite_victim = on lets others bite you,
only while you are armed. Both mods check consent, and at most 6 bites a minute fire.


Settings (UserData\StayPutVR\settings.txt, applied within a second)
--------

armed             off       on sends, off sends nothing
sources           zombies   zombies, or all (every hit shocks)
cooldown_seconds  2         no second shock inside this window
max_per_minute    15        most shocks a minute, 0 = no ceiling
severity_curve    0.5       below 1 lifts small hits
bite              on        you can bite
bite_victim       on        others can bite you (only while armed)
heal_vibrate      on        a syringe heal vibrates
host, port        127.0.0.1, 9001   used only while the app is not found over OSC Query
panel             on        the panel at the top right of the desktop window


If something is wrong
---------------------

UserData\StayPutVR\logs\ has one file per session: every hit, heal and bite, and whether it
fired or why it was held back. If the game closed inside one of the mod's native steps, that
feature stays off next time and the log names the crash-guard file to delete.
