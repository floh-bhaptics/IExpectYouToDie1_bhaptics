# IExpectYouToDie_bhaptics
bhaptics support for I Expect You To Die

Based on the hooks TrevTV found for his original [IEYTD bHaptics Integration](https://github.com/TrevTV/IEYTD-bHapticsIntegration) (used with his permission), rebuilt for current MelonLoader and the bHaptics SDK2 / Player.

## Installation
1. Get the [MelonLoader installer](https://melonwiki.xyz/#/?id=automated-installation) and install the latest version on your game executable.
2. Download the [latest release](https://github.com/floh-bhaptics/IExpectYouToDie1_bhaptics/releases/latest/download/IExpectYouToDie_bhaptics.zip) of the mod and unzip the contents into the "Mods" directory in your game folder.
3. Start the game. There should be a heartbeat on startup to show you that the mod is working.

## Featured effects
- Gun recoil (pistol, flare gun)
- Switchblade / levers / gear shifter on the arms
- Explosions (close and ambient), stun grenades
- Wearing hats, helmets, earpieces and goggles
- Eating
- Damage over time: guards, lasers, gas, radioactivity, fire, bees, electrocution, drowning/suffocation
- Level-specific events: car ignition and driving, cannon, cargo door, glass breaking, virus neutralization, bear explosion, armored car / plane destruction, train stop, seatbelt, Death Engine laser

## Building
Set `GameDir` in the .csproj if your game is not in `F:\SteamLibrary\steamapps\common\I Expect You To Die`.
The build copies the DLLs into the game's `Mods` folder and creates `Releases\IExpectYouToDie_bhaptics.zip`.

## Credits
- Original hooks: [TrevTV](https://github.com/TrevTV)
