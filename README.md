# ReStage: redesign an empty room in place with phone AR

Point a phone at an empty room, trace its corners, then repaint the walls, change the floor and furnish it at real size. A rule checker warns about blocked doors and tight walkways, or the app can lay out the whole room by itself.

Built in Unity 6 with AR Foundation for Android (ARCore) and iPhone (ARKit). No LiDAR needed. Final project for Virtual and Augmented Reality, NYU, Fall 2026, by Lakshin Nagpal · [Project page with demo](https://lakshin10.github.io/projects/restage/)

![A full session on a moto g 5G](docs/figures/app_walkthrough.png)

*Left to right: finding the floor, tracing the room, measuring a door, placing a table, checking a chair's clearance, repainting the walls.*

## What it does

- **Room capture by tapping corners.** Works on plain walls, where automatic wall detection is unreliable. Two taps mark a door or window and measure it.
- **Repaint that keeps the real light.** The shader multiplies the new colour by the room's own shading, so window light and shadows stay.
- **Furniture with live rules.** Pieces turn red, orange or green as you move them, and the message says what is wrong.
- **Furnish.** Simulated annealing arranges the whole room in a Scandinavian, Industrial or Japandi style.
- **Before/After**, a floor-plan minimap, a measuring tool, and saved rooms that can be re-aligned with two taps.

![Repainting keeps the real light](docs/figures/repaint.png)

*Left: the real white wall with a virtual floor. Right: the same place repainted. People are painted over too, because the app does not detect them.*

## How it works

![System overview](docs/figures/system_overview.png)

- **Corners.** A ray from the crosshair meets the floor plane. Taps farther than 4.5 m or shallower than 17° are refused, because a small tilt of the phone would move them a long way.
- **Staying in place.** The room follows an AR anchor through a smooth filter, and its height is corrected by at most 5 cm at a time, so it does not jump.
- **Paint.** Each pixel's brightness is divided by the median brightness of its wall, then multiplied by the new colour. Window light and soft shadows carry over.
- **Layout.** Every room gets a cost: overlaps, blocked doors and unreachable pieces weigh most, then clearances and style rules. Simulated annealing lowers it with 2,500 moves per piece. The same cost drives the live warnings.

## Results

| Test | Result |
|---|---|
| Automatic layouts with no hard rule broken | 27 of 27 (random placement: 0 of 900) |
| Time to solve a room, desktop CPU | 158 ms median |
| Time to solve a room, moto g 5G | up to 106 s, in the background |
| Frame rate on the moto g 5G | 23.6 to 30 fps |
| Corner error after walking 6.8 m (one measurement) | 3.9 cm |

Average rule violations per layout, over 3 rooms and 3 styles:

| Rule | Random placement | Solver |
|---|---|---|
| Overlapping pieces | 2.43 | 0 |
| Outside the room | 2.62 | 0 |
| Blocks a door | 1.58 | 0 |
| Cannot be reached | 1.82 | 0 |

![Layouts found by the solver](docs/figures/solved_layouts.png)

Five people tried the app in an informal study and were satisfied with it. There was no controlled measurement.

**Limits.** It is for empty rooms: real furniture and people get painted over. Tracking gets worse in rooms larger than about 5 × 5 m, and Furnish is slow on a mid-range phone.

## Repository

| Path | Contents |
|---|---|
| `Assets/ReStage/Core/` | Room model, layout cost, solver and rule checker in plain C#, with no Unity dependency |
| `Assets/ReStage/Runtime/` | AR capture, anchoring, rendering, furniture editing and UI |
| `Assets/ReStage/Editor/` | Project setup, furniture importer and build tools |
| `Assets/ReStageMain.unity` | The app scene |
| `Tools/CoreTests/` | Tests and solver benchmark that run without Unity |

## Try the solver without Unity

Needs the .NET 8 SDK.

```bash
cd Tools/CoreTests
dotnet run -c Release -- --seeds 3 --random 100
```

This runs the checks and the comparison with random placement, and rewrites the files in `out/`.

## Build the app

1. Open the folder in Unity 6 with Android Build Support installed. The version is in `ProjectSettings/ProjectVersion.txt`.
2. Open `Assets/ReStageMain.unity`.
3. **Without a phone:** turn on XR Simulation under Project Settings → XR Plug-in Management → Standalone, press Play and choose *Load demo*.
4. **Android:** switch the build profile to Android, connect an ARCore phone with USB debugging on, then Build And Run.
5. **iPhone:** build for iOS on a Mac, then run the Xcode project on the phone.

## What is not in this repository

- **Seven furniture models.** They come from SketchUp 3D Warehouse and are not mine to hand out as separate files. Without them the app uses simple placeholder shapes. To add them, download each one as a Collada (`.dae`) file from the links in `Assets/ReStageInbox/furniture.csv`, put it in a folder named after its `id` (for example `Assets/ReStageInbox/rug_scandi/rug_scandi.dae`), then run *ReStage → Import Furniture* in Unity.
- **Unity's template files.** The sample scene, tutorial, extra interaction samples and TextMesh Pro resources were removed because the app scene and scripts don't use them.

## Credits

Lato font (SIL Open Font License), Unity AR Foundation, ARCore and ARKit. The repaint and layout methods build on Merrell et al. (2011) and Yu et al. (2011) for furniture layout, and on real-time intrinsic decomposition (Meka et al., 2016) for recolouring. Anthropic Claude helped with code, debugging and drafting the write-up.
