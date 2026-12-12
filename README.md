# BetterLight

**Based on Dio's original [GorillaLighting](https://tianjo.cc/openai/GorillaLighting) mod. Full credit to Dio** for the original effects, the Stump Portrait preset, the player shadows and the overall design. BetterLight is a remake of that work, tuned to run faster.

A screen-space lighting plugin for the Windows Steam version of Gorilla Tag with BepInEx 5. Effects use the current camera image and depth buffer, so off-screen objects cannot appear in reflections or bounced light.

## What changed from GorillaLighting

- Ray marching is jittered per pixel, so fewer steps look smooth. The preset uses 8 steps instead of 10.
- Bounce and reflection rays fade out and stop past 45 m, where screen-space rays find almost nothing.
- Depth of field skips its 12 taps on pixels whose blur is under half a pixel.
- The rose edge accent skips its four depth reads on pixels that are not vivid cyan or yellow.
- Player shadows: players farther than 35 m are culled on the CPU, and each pixel skips casters out of reach.
- Exposure is computed once on the CPU instead of per pixel. Shader property IDs are cached.

## Install and use

Extract **dist/BetterLight.zip** into **BepInEx/plugins**. Keep **BetterLight.dll** and **betterlight.fx** together. Remove GorillaLighting first; running both doubles the effect.

- **F6** opens the settings panel. **F7** toggles the effect.
- Settings are stored in **BepInEx/config/local.betterlight.cfg**.

## Build

Needs the .NET SDK, Gorilla Tag with BepInEx 5 and Unity 6000.2.9f1 with Windows build support. Run **.\build.ps1**. Pass **-GameDir** and **-UnityEditor** for custom paths.
