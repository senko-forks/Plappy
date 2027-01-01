# Third-party notices

Plappy is licensed under the GNU General Public License v3.0 (see `LICENSE`). It contains code adapted from these projects, all under the same license but for Mare's file format, which is under the MIT License (see [MCDF](#mcdf)):

| Project | What | Where |
| --- | --- | --- |
| [VFXEditor](https://github.com/0ceal0t/Dalamud-VFXEditor) (GPL-3.0) | Loading and sampling Havok animations, by way of Universal Mod Converter and Instant Edit | `Plappy/Game/Havok.cs` |
| [VFXEditor](https://github.com/0ceal0t/Dalamud-VFXEditor) (GPL-3.0) | The layout of animation files, by way of Universal Mod Converter | `Plappy/Library/ClipMove.cs` |
| [VFXEditor](https://github.com/0ceal0t/Dalamud-VFXEditor) (GPL-3.0) | The layout of sound files and of a timeline's sounds | `Plappy/Library/SilentSound.cs`, `tools/make_silent_scd.py` |
| [Brio](https://github.com/Etheirys/Brio) (GPL-3.0) | Spawning actors in GPose and the guard over the game's height update, by way of Instant Pose | `Plappy/Game/PartnerSpawner.cs` |
| [Brio](https://github.com/Etheirys/Brio) (GPL-3.0) | The camera's projection for a gizmo, by way of Instant Pose | `Plappy/Game/GameCamera.cs` |
| [Brio](https://github.com/Etheirys/Brio) (GPL-3.0) | Bone overlay and picking, by way of Instant Edit and Instant Pose | `Plappy/Windows/LivePoseOverlay.cs`, `Plappy/Sync/LivePosePicking.cs` |
| [Brio](https://github.com/Etheirys/Brio) (GPL-3.0) | Reading MCDF files (`MareCharaFileHeader.cs`, `MareCharaFileData.cs`, `MCDFService.cs`), by way of Instant Pose | `Plappy/Library/McdfFile.cs` |
| [Ktisis](https://github.com/ktisis-tools/Ktisis) (GPL-3.0) | Reading MCDF files (`Data/Mcdf/McdfReader.cs`, `McdfData.cs`, `McdfManager.cs`), by way of Instant Pose | `Plappy/Library/McdfFile.cs` |
| Mare Synchronos, by rootdarkarchon and contributors (MIT) | The MCDF file format, by way of Brio | `Plappy/Library/McdfFile.cs` |

It links against:

| Library | License |
| --- | --- |
| [Penumbra.Api](https://github.com/Ottermandias/Penumbra.Api) | MIT |
| [K4os.Compression.LZ4 and K4os.Compression.LZ4.Legacy](https://github.com/MiloszKrajewski/K4os.Compression.LZ4) 1.3.8, by Milosz Krajewski, unmodified | MIT |
| [LinkUi](https://github.com/link-0402/LinkUi) | GPL-3.0 |
| [APE](https://github.com/link-0402/AnatomyPhysicsPosingEngine), the limb solver used by Instant Pose | GPL-3.0 |
| Dalamud, FFXIVClientStructs and Lumina | provided by Dalamud at run time |

Plappy uses Penumbra, Glamourer, Simple Heels and Slappy & Grabby through their plugin interfaces. The LivePose editor also accesses the local posing capability in the loaded Simple Heels module.

## MCDF

The MCDF character data file format is Mare's (Mare Synchronos). Plappy reads it through Brio's code, which carries Mare's MIT notice (Brio's `Acknowledgements.md`, "MCDF"):

```text
 MIT License

Copyright (c) 2022 - 2025 rootdarkarchon & contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
