# Arch Designer (Unity)

The building tool behind the Arch Designer demo on my portfolio, as a standalone Unity project: a house is plain data and every edit rebuilds its meshes (walls, openings, floors, stairs, roofs).
Unity **6000.0.85f2**, Built-in Render Pipeline.

## Try it

1. Open the project in Unity 6000.0.85f2.
2. Open `Assets/ArchDesigner/Examples/TwoBedroomHouse.unity`.
3. Select **TwoBedroomHouse** and press **Enter Build Mode** in the Inspector. The Scene view overlays then let you draw rooms and walls, place doors, windows, stairs and columns, change roofs and paint.
4. To start fresh: **Tools > Arch Designer > New Building**.

## What's here

- `Assets/ArchDesigner/`: the tool (Runtime, Editor and its materials) and the example house, copied unchanged from my working project.
- The `arch ...` commands for the Unity CLI need the `com.unity.pipeline` package (already in the manifest).

Everything in this repo is my own work; it has no third-party assets.
