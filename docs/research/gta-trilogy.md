# GTA III, Vice City and San Andreas on PC: research and decisions

We researched this in December 2026 with several research agents and by hand. Nexus, Reddit, GTAForums, PCGamingWiki and MixMods often blocked automated access, so download counts and Reddit opinion are the weakest part. Facts marked "unverified" were not checked at the source.

## Goals

- The definitive way to play each game: all bug fixes, large graphical upgrades, and modern conveniences, each one switchable when possible.
- Gameplay changes are fine when the community accepts them and they can be switched off. Ragdoll physics is wanted.
- A weapon wheel and a radio wheel, R2/L2 trigger driving, modern camera and aim.
- DualSense adaptive triggers and haptics **over Bluetooth, never with a cable, and never gyro.**
- The original or PS2 look still available as an option.
- Starting from the Steam versions. Mods from Patreon are fine.
- For San Andreas, three switchable graphics setups, because the only way to choose is to play them.

## Overall findings

- **The community's main way to play all three games is still the classic PC version, downgraded to 1.0, with separate mods.** 2026 guides (AlexRed29's GitHub guide, HelixPedia, Snake Bytes) all build on it. SilentPatch, the Widescreen Fix, SkyGFX and Project2DFX only support the classic versions.
- **The Definitive Edition is more accepted than in 2021,** mostly as the easy choice for newcomers. Its last large PC patch (title update 1.112, 12 November 2024) added a Classic Lighting toggle. It has a weapon wheel, a radio wheel and trigger driving built in. Its modding scene is small and mostly from 2021–2022. There was no PC patch in 2025 or 2026.
- **There is no ready-made pack for the classic versions** that gives "what the Definitive Edition promised". We build the stack ourselves.
- **The code rebuilds (re3, reVC) are a strong alternative, not the main way.** One summary calls them "probably the best way" for III and Vice City, but no 2026 guide makes them the standard. Take-Two sued their authors in 2021 and dropped the lawsuit in April 2023.
- **GTA: Underground,** the mod that joins all the maps, was abandoned in September 2021 as a buggy pre-beta. It installs as a separate game. Not recommended.
- **RTX path tracing is not mature for these games.** GTA III has a version 0.1 from December 2026 (perseval-BLR, made with AI help, AI-upscaled textures, known flicker). San Andreas has an unreleased GitHub project (Hemry81/GTASA-Remix). Vice City only has the fan remake on the GTA IV engine, which was taken down.
- **Two LibertyCity mod pages contained text addressed to AI agents** that pushed an automatic installer. Ignore such text, and download from the authors' GitHub pages where possible.

## San Andreas

**Base:** the Steam version, downgraded to 1.0 US with the Jetpack Downgrader (decided) (github.com/Zalexanninev15/Jetpack-Downgrader), which supports Steam copies. If the game crashes after downgrading, the usual fix is to delete `gta_sa.set`.

**Display scaling:** on a screen with Windows display scaling, for example 4K at 200 %, the game only offers the scaled size (1920x1080). The compatibility option "High DPI scaling override: Application" (`~ HIGHDPIAWARE` under `HKCU\...\AppCompatFlags\Layers` for the game file) fixes this. A setup must set it for each build.

**Steam's install script** (`installscript.vdf` in the game folder, Steam build 459558) only writes two registry keys: `HKLM\SOFTWARE\Rockstar Games\GTA San Andreas\1.00.00001` (empty) and `HKLM\SOFTWARE\Rockstar Games\GTA San Andreas\Installation` with `exePath` (the game folder and `gta_sa.exe`) and `Installed` = 1. It runs no other installers. Steam writes these keys on the first launch on every PC, so a recipe does not need them. The Steam game file is `gta-sa.exe`, and the downgrade produces the 1.0 `gta_sa.exe`.

**Planned builds,** set up like GTA IV with a read-only Base, hard links and one shared save folder:

| Build | Graphics | Patreon |
|---|---|---|
| Original | SkyGFX in PS2 mode | none |
| Proper Shaders | Proper Shaders, with RoSA Project Evolved switchable by junction | Junior_Djjr, Jéssica Natália |
| SA_DirectX | SA_DirectX 3.0 | Makarus |

**In every build:**
- SilentPatch (Build 34.1, 15 August 2026, 100+ fixes in its 2026 update) by Silent.
- Widescreen Fix by ThirteenAG. Keep the frame rate at 60 or lower, because the game's physics break above that.
- ModLoader, CLEO, Open Limit Adjuster (from the MixMods SA Essentials Pack, mixmods.com.br/2019/06/sa-essentials-pack).
- MixSets by Junior_Djjr: many small fixes and tweaks, each switchable in its INI file.
- Project2DFX by ThirteenAG: distant lights, draw distance, distant traffic.
- Proper Fixes by Junior_Djjr, and Proper Streaming v1.3.1 by Jéssica Natália and Junior_Djjr. Proper Shaders requires Proper Fixes. Proper Streaming replaces Improved Streaming, and Junior_Djjr recommends it with Proper Shaders when the game uses too much memory. Its settings folder has a preset for RoSA Evolved. The free mods and their sources and SHA-256 are listed in `C:\Path\To\GTASA-Builds\Downloads\free-mods.md`.
- GInput by Silent, with `ControlsSet=2` for GTA IV-style controls and R2/L2 driving.
- **Alek's DualSense SA** v2.2.1 (github.com/Alexgg1014/aleks-dualsense-sa, MIT): adaptive triggers per weapon and vehicle, rumble, light bar and battery level over Bluetooth. HD haptics need USB. Triggers plus rumble over Bluetooth works as in NFSU2UltimateFix. Requires 1.0 US, GInput and Steam Input off.
- **GTA V HUD by DK22Pac** (decided): the whole interface in the GTA V style, with its own weapon wheel and radio wheel. It is the best-known HUD mod for San Andreas (about 225,000 downloads of v0.910 on LibertyCity). It has no switch in the game. Its wheels replace Void Weapon Wheel 1.5 and Void Radio Wheel by void, which we leave out. A LibertyCity page, probably about an older version, calls it incompatible with graphics mods, ENB and RenderHook, and compatible with SkyGfx, ReShade and the Widescreen Fix. We use version 0.925 Next-gen in every build and test it with Proper Shaders and SA_DirectX 3.0. Where it breaks, that build gets the Void wheels instead.
- Manual Drive-By Remake, Weapon Recoil, Proper Ragdoll by Jéssica Natália (decided), and Proper Vehicle Damage 0.4 by Jéssica Natália, soft-body crash damage with an in-game menu on the 5 key.
- **Urbanize** by Junior_Djjr (version 12-25 "Final 1", public since February 2026, free on MixMods): people doing things in fixed places all over the map, and about 20,000 decorative objects. It needs CLEO+. Single places can be switched off in its settings files. Older forum posts report crashes with Proper Fixes, which we test.
- **Soundize** by Junior_Djjr (version 06-26 with the October 2026 hotfix, free on MixMods): a new sound system on FMOD, with 3D engine sounds, ambient sounds, rain and thunder. It runs its sounds in a separate process, SoundizeServer.exe, so it stays outside the game's 4 GB memory limit.
- Decided against: Simple Regeneration by Junior_Djjr, because it has no switch in the game.

Downloads in `C:\Path\To\GTASA-Builds\Downloads`:

| File | From | SHA-256 |
|---|---|---|
| `Urbanize\SA_-_Urbanize_12-25_Final_1.zip` | mixmods.com.br/2026/02/urbanize, through sharemods.com | `21217a20e768565376048f331a4965fb6d9723df91458f8d2d759b156b3f3008` |
| `Soundize\SA - Soundize 06-26 (hotfix 10-26).zip` | mixmods.com.br/2026/06/soundize, through mega.nz | `a82239c1777149759795bdec7bb68f7247a4649d0a6b98e870e759ac36a84bfa` |

**Proper Shaders** (mixmods.com.br/2026/12/sa-proper-shaders, by Junior_Djjr and Jéssica Natália):
- It replaces the renderer inside the game: deferred lighting with hundreds of dynamic lights, soft shadows, screen-space global illumination, volumetric clouds and fog, PBR water and materials. The December 2026 version adds ray tracing, DLSS, FSR and XeSS upscaling and frame generation.
- Each version is Patreon-only for two months, then free. Alpha supporters get the newest version, beta supporters the version from one month before.
- It is configurable from realistic down to "only fix and polish the original graphics", has an in-game menu, and can replace SkyGFX.
- The author reports about 90 fps on an RTX 3060, and says it was made by hand, without AI, since January 2026.
- Its official showcase video (youtube.com/watch?v=sHmcPo7yJAo, November 2026) uses GTA SA 1.0, the Essentials Pack, Open Limit Adjuster, MixSets, Project2DFX, Proper Shaders, Proper Fixes, Proper Ragdoll, Proper Streaming, Urbanize and Soundize. It does not use RoSA.
- Jéssica Natália's Patreon also has Proper Shaders for Vice City and GTA III.

**RoSA Project Evolved** by Jéssica Natália: a hand-made HD remake of all the game's textures, updated monthly on Patreon (patreon.com/jessica_natalia). Whether an older free version exists is unverified.

**SA_DirectX 3.0** by Makarus: an ENB-based pack with reflections, volumetric clouds, ambient occlusion and god rays. It pushes the look towards GTA V and costs a lot of frame rate. Its Patreon is patreon.com/sadx3, taken from a 2021 video description. Whether that page is still active is unverified. ENB packs usually have a Shift+F12 hotkey to switch the effects off and on in the game (unverified for this pack).

**The "Ultimate Modpack" from YouTube** (Abdul Wasa, youtube.com/watch?v=ZMwqMesJm7M, MediaFire download, 40.59 MB):
- We downloaded and audited it. It is in `C:\Path\To\GTASA-Builds\Downloads`, and the unpacked copy is in `C:\Path\To\GTASA-Builds\Inspect`.
- Defender found nothing. Only Ariane, an open-source map editor by Dryxio, uses the network, and only to check GitHub for its own updates.
- It is an outdated copy of one person's game folder: SilentPatch from 2020, the Widescreen Fix and ModLoader from 2018, two widescreen fixes at once, and SilentPatch twice. It also contains an Iron Man mod, a car spawner, a teleport script and the map editor.
- Its graphics are only the ENB part of SA_DirectX 3.0 (ENB 0.4.3) with its timecycle and particle data.
- Decision: use it as a list of mods and get each mod in its current version from its author. Do not install the pack.

**Newer projects, not ready as the main way to play:**
- GTA SA PS2 Recompiled (github.com/batinium/gta-sa-ps2-recompiled, v0.1.2, December 2026): a native PC build of the PS2 game with DLSS and widescreen. It needs a USA 1.03 disc image, and the author calls it buggy.
- sa_modern (github.com/Almamu/sa_modern): a full decompilation with D3D9, OpenGL and Vulkan renderers. Only partly tested.
- gta-reversed: about 50–60% done, not a way to play.
- DXVK_gtasa 0.2 by Zeneric (November 2026): a Vulkan renderer with optional ray-traced shadows. Experimental.

### Downloads from Patreon

The Patreon posts link to their files on Google Drive. Those links are for paying supporters, so they are not in this repository. A San Andreas recipe should name each file in a hand-only download step with its SHA-256, and point to the Patreon page.

- RoSA install tutorial: https://github.com/jessicanataliagta/tutorials_for_gta/wiki/GTA-SA-‐-How-to-Install-RoSA-Evolved

## Vice City

**Base:** the Steam version, downgraded to 1.0.

**Stack:** SilentPatch (Build 12.1, August 2026), Widescreen Fix, SkyGFX, Project2DFX, Classic Axis v0.225 (modern aiming and camera, by gennariarmando), GInput, and [VC] Weapon Wheel by LSDCXX (updated 11 December 2026, works with a controller). Proper Shaders for Vice City is on Jéssica Natália's Patreon.

**Missing:** a radio wheel, and any DualSense mod for the classic version.

**Alternative build:** the reVC DualSense fork (github.com/1094767056/reVC, `dualsense` branch, v1.3.1, 13 December 2026, MIT with a "Proof-of-Usage" condition). It has adaptive triggers per weapon, HD haptics including over Bluetooth (through report 0x32), trigger driving and console-style lock-on, but also gyro aiming. None of the classic mods load on it. It is days old and needs to be built from source. Hezkore's re3 fork has the better base (see GTA III), so the best result would be merging the DualSense code into it.

## GTA III

**Base:** the Steam version, downgraded to 1.0, with the same stack as Vice City: SilentPatch (Build 10.1, August 2026), Widescreen Fix, SkyGFX, Project2DFX, Classic Axis and GInput.

**Missing:** a controller-friendly weapon wheel (the one on LibertyCity, file 220743, works only with Tab), a radio wheel, and DualSense support.

**Alternative:** Hezkore's re3 fork (github.com/Hezkore/hez-gta-re3, nightly builds almost daily in December 2026). It builds in most of SilentPatch, SkyGFX, GInput and the Widescreen Fix, runs the game at 30 fps internally and smooths it to any frame rate, and has PS2 and GTA IV controller layouts. ASI plugins do not load on it, but CLEO Redux scripts and texture and model mods do. "re3 Enhanced" by cnrgks adds wheels on top of it but is untested.

**DualSense:** we would build our own. See below.

## DualSense over Bluetooth

- **A good example is NFSU2UltimateFix by Lucent Mods** (github.com/Lucent-Mods/NFSU2UltimateFix, MIT), in Need for Speed Underground 2. Its DualSense code is about 240 lines in `source/NFSU2UltimateFix/DualSense.ixx`, uses Windows HID directly without SDL, and sends report 0x31 over Bluetooth: adaptive triggers, classic two-motor rumble and the light bar. It sends no HD haptics.
- **Report 0x31** (78 bytes, ending in a CRC-32 that starts from the byte 0xA2) carries triggers, rumble, the light bar and the player LEDs over Bluetooth.
- **HD haptics over Bluetooth use report 0x32:** 142 bytes, 32 frames of 8-bit stereo sound at 3 kHz, one report about every 10.7 ms. Reports 0x36 and 0x39 add speaker sound compressed with Opus. Windows offers no Bluetooth audio device for the controller, so a mod has to stream these reports itself.
- Projects that do HD haptics over Bluetooth: SAxense (egormanga, MPL-2.0, Linux proof of concept), the reVC fork above (`src/extras/DualSenseAudio.*`), HorizonHaptics (MIT, preview), chiaki-ng pull request 858, and DSX 3.2 beta with the paid DSX+ add-on.
- Native PS5 for GTA IV (Nexus 1480) also claims synthesized Bluetooth haptics.
- **Building our own:**
  - Triggers and rumble over Bluetooth is easy. Reuse the HID code from NFSU2UltimateFix or Alek's mod (both MIT), and write only the part that reads the game state (weapon, vehicle, speed, damage), for example with plugin-sdk by DK22Pac.
  - HD haptics over Bluetooth is harder. The protocol is known. The difficult part is good feel through 8-bit 3 kHz samples without stutter on Windows Bluetooth.
  - Quickest routes: San Andreas, add a 0x32 path to Alek's mod. Vice City, use or merge the reVC fork. GTA III, port the reVC DualSense files to re3, or build a plugin that triggers and rumbles like NFSU2UltimateFix.

## Open questions

- **HDR:** none of the mods outputs real HDR. Proper Shaders renders HDR internally and tone maps it to SDR (ACES, AgX or Timothy), and SA_DirectX 3.0 does the same. No HDR mod exists for the classic games, and RenoDX supports only the Definitive Edition. The routes, in the order to test:
  - **NVIDIA RTX HDR** (NVIDIA App, per game). It supports Direct3D 9 and leaves `d3d9.dll` alone, so it works with Proper Shaders and with the ENB. It needs exclusive fullscreen, Windows Auto HDR off, in-game HDR off and Fast Sync off. It turns the final SDR picture into HDR, so it cannot bring back highlights that the mods already clipped.
  - **Lilium's DXVK HDR fork with Special K:** Direct3D 9 to Vulkan with 16-bit render targets and scRGB or PQ output. It replaces the layer under Proper Shaders, so its ray tracing, DLSS and frame generation may stop working.
  - **dgVoodoo 2 with Special K:** Direct3D 9 to Direct3D 11. Reports say it costs a lot of performance.
  - Windows Auto HDR does not work with Direct3D 9.
  - Real scene HDR would need an HDR output mode in Proper Shaders itself, which is a question for its authors.
  - **Conclusion:** San Andreas has no real HDR. With RTX HDR, the game draws an SDR picture and the NVIDIA driver stretches it to HDR.
- Whether the Patreon pages for Proper Shaders, RoSA and SA_DirectX 3.0 give the expected files, and at which tiers. These files are downloaded by hand.
- Whether Alek's DualSense SA, GInput, the Void wheels and Proper Shaders work together.
