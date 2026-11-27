LaserBeam 0.2.0 for After the Fall
==================================

When a gun has the laser attachment, the game draws only a dot where the laser hits. This mod
adds a thin, softly glowing beam of light from the laser on the gun to that dot, in the colour
you chose for the laser in the game's settings. A faint glow also lights the surface around the
dot. When the laser hits nothing, a short beam fades out in front of the gun.

The beam behaves like light scattering in air. Its brightness varies in soft patches that drift
like haze and stay in place when you move the gun. Dust specks twinkle where the beam catches
them, near you. In smoke, steam or dust effects it gets brighter, wider and softer, and thick
fog makes it denser. It is a little brighter in the dark, fainter in daylight, and brighter
when you look along it.

You see a beam exactly when the game draws the dot: on guns you hold that have the laser
attachment, with the laser setting on. The mod is visual only and local to your PC. It sends
nothing over the network and changes nothing in the game. Other players do not see the beam.


Install
-------

1. Install MelonLoader 0.7.3 into the game folder (the MelonLoader installer, pointed at
   AfterTheFall.exe). Start the game once and quit.
2. Copy LaserBeam.dll into the game's Mods folder:
       <After the Fall>\Mods\LaserBeam.dll
3. Start the game. The mod creates
       <After the Fall>\UserData\LaserBeam\
   with settings.txt and log.md.

To remove it, delete Mods\LaserBeam.dll.


Settings
--------

UserData\LaserBeam\settings.txt is written with comments on the first run. Saved changes apply
within a second, also while you play. Delete the file to get the defaults back. A file from an
older version gets the new keys added at its end; your values stay.

enabled          on      off draws no beam (the game's dot stays)
width            2.5     width of the bright core, millimetres
glow_width       9       width of the soft glow around it, millimetres
brightness       1       0 to 3
glow             0.35    strength of the glow relative to the core, 0 to 1
fade_in          5       centimetres over which the beam fades in from the gun
fade_distance    15      metres at which the beam is about a third as bright as near the gun
width_per_metre  0.8     millimetres of extra width per metre, so a far beam does not flicker
halo             0.35    glow on the surface around the dot, 0 to 1 (0 is off)
no_hit_length    4       metres of fading beam when the laser hits nothing (0 is off)
scatter          1       0 to 2: patchy haze in the beam; 0 is the clean beam of 0.1.0 and
                         also turns off the motes and the responses below
motes            1       0 to 3: twinkling dust specks (0 is off)
smoke_response   1       0 to 3: how much the beam blooms in smoke, steam or dust
fog_response     1       0 to 3: how much scene fog thickens the beam
light_response   1       0 to 2: brighter in the dark, fainter in daylight (0 ignores it)
view_angle       0.5     0 to 1: brighter when you look along the beam (0 is off)
shader           auto    which of the game's shaders draws the beam; if the beam shows in one
                         eye only, try Sprites/Default

There are no keys to press.


If something looks wrong
------------------------

UserData\LaserBeam\log.md describes the session (the previous one is log-previous.md). Send
that file.
