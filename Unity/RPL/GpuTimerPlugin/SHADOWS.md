# Shadows on the Wii U

What Unity's shadows cost on the Wii U GPU, which settings matter, and a cheaper way to draw them. The times were
measured with this plugin (see `Debug/GpuTimer`) in a scene with 18 animated characters, a floor and one
directional light. Without shadows that scene's GPU frame is 13.2 ms. They are from one scene, so treat them as a
guide to what costs more, not as numbers your game will see.

## 1. Why Unity's shadows are slow

Unity's built-in forward renderer draws one directional light's shadows in four steps:

| Step | GPU time | Notes |
|---|---|---|
| Depth pass | 1.6 ms, any settings | Draws the whole scene again only to build the mask below |
| Shadow map | 1.2–4.9 ms | Draws the casters from the sun |
| Screen-space mask | 2.4–12.6 ms | Full-screen pass: rebuilds position from depth, picks a cascade, reads the map |
| Opaque pass | +0.6 ms | Reads the mask |

That's at least about 5 ms whatever the settings, more than the 3.5 ms the example scene had left for 60 fps.

The mask's cost grows with the shadow map's resolution, not with the number of pixels on screen.

## 2. Unity's shadow settings

From timing every combination of type, cascades, resolution, distance and projection:

- **1 cascade draws broken shadows on devkits.** It's one of the known bugs in the Unity for Wii U 4.0.2 readme.
- **Very High is the same as High**; resolution is capped on the Wii U.
- **Medium → High costs about 7 ms more**, mostly in the mask.
- **A longer shadow distance can be cheaper**: the casters cover fewer texels.
- **Soft shadows add about 2.5 ms** in the mask at Medium.
- The cheapest setup that draws correctly is hard shadows, 2 cascades, Low resolution, distance 150–200 and
  Close Fit: about **+6.5 ms**, roughly 50 fps in the example scene. Soft shadows, 2 cascades, Medium and distance
  50 cost about +10.9 ms.

## 3. A custom shadow map

Drawing the shadow map yourself skips the depth pass and the mask:

1. Turn the light's Unity shadows off. That removes the depth pass and the screen-space mask.
2. Each frame, draw only the shadow casters into a small square texture from the light's direction, fitted tightly
   around their bounds. Fitting to the casters alone keeps the texels small.
3. The receivers' shader reads that texture directly and dims the light with it.

In the example scene, with the characters casting and the floor receiving:

| Shadow map | GPU frame | Cost | Shadow pass |
|---|---|---|---|
| None (reference) | 13.2 ms | — | — |
| Receiver shaders, empty map | 14.5 ms | +1.2 ms | 0.1 ms |
| 256 hard / soft | 15.3 / 15.7 ms | +2.1 / +2.4 ms | 1.2 ms |
| 512 hard / soft | 15.5 / 15.9 ms | +2.2 / +2.6 ms | 1.3 ms |
| 1024 hard / soft | 15.9 / 16.2 ms | +2.6 / +2.9 ms | 1.6 ms |
| 2048 hard / soft | 17.8 / 18.2 ms | +4.5 / +4.9 ms | 3.6 ms, about 54 fps |

"Soft" averages 4 samples. Up to 1024 the scene stays at 60 fps, at about a third of the cost of Unity's cheapest
working setup. 512 soft or 1024 hard (both about +2.6 ms) are good choices.

About 1.2 ms of that is the receiver shader itself (Unity Standard lighting plus the lookup), so a simpler receiver
shader saves more. Snap the fitted area to the texel grid, or the edges shimmer as the casters move.

Ways to make it cheaper still:

- **The GPU's comparison sampler:** a depth map read through `UNITY_SAMPLE_SHADOW` (`shadow2D` on the Wii U), which
  blends the 4 nearest texels in hardware. It can give soft edges for close to the cost of hard ones. If the edges
  look speckled, do the comparison read outside any `if`.
- **Skipping pixels:** read the map only inside its area and on surfaces that face the light.

## 4. Gotchas

- In a surface shader, **multiplying `gi.light.color` in the lighting function has no effect** in the forward base
  pass. Doing it in the `_GI` function, after `LightingStandard_GI`, works.
- **A weak shadow can vanish in a bright scene:** at 0.6 strength, a white floor clipped back to white.
- **The GPU timer only reports frames that carry its markers.** Nothing is printed until a scene places them.

## 5. Other options

- **Pre-blurred floor shadows:** draw the casters as black shapes into a small texture from the light's direction,
  blur it once, and read it with bilinear filtering on flat receivers.
- **Blob or planar shadows:** cheaper still for a flat floor.
- **Unity's experimental scriptable render pipeline:** it is compiled into the Wii U player, both the managed DLL
  and the native libraries, but moving a project to it is a large job.
