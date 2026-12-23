# SemanticLens branding

## Files

| File | Use |
| --- | --- |
| `SemanticLens.svg` | Editable vector master (1024 × 1024 canvas) |
| `SemanticLens.png` | 1024 × 1024 raster, transparent outside the tile |
| `SemanticLens.ico` | Windows icon: 16, 24, 32, 48, 64, 128 and 256 px |
| `favicon.ico` | Browser icon: 16, 32 and 48 px |
| `favicon.svg` | Scalable browser icon, based on the 16 px drawing |
| `source/SemanticLens-{16,24,32}.svg` | Separate drawings for small sizes |

## Palette

| Role | Hex | Contrast on background |
| --- | --- | --- |
| Background | `#0F172A` | n/a |
| Primary cyan: lens, nodes | `#22D3EE` | 9.9:1 |
| Secondary violet: dependencies | `#8B5CF6` | 4.2:1 |
| Highlight: selected symbol | `#E2E8F0` | 14.5:1 |

All fills are flat. There are no gradients, shadows or text.

## Design rationale

- The **lens** stands for source exploration. It has the largest shape and the
  strongest color, so it carries the silhouette at every size.
- The **pale hexagon** is the symbol being inspected.
- The **cyan nodes** are related symbols, and the **violet edges** are the
  dependencies between them. Violet is used for nothing else.
- The edges leave alternate corners of the hexagon, 120 degrees apart, and the
  graph is symmetrical about the axis of the handle.

## Small sizes

Small sizes are redrawn, not scaled down from the master.

| Size | Drawing |
| --- | --- |
| 48 px and up | Master: hexagonal hub, three dependencies |
| 32 px | Heavier strokes, round hub, three dependencies |
| 24 px | Hub and two dependencies |
| 16 px | Two pixel-aligned nodes and one dependency |

When the master changes, update the drawings in `source/` and rebuild both ICO
files from them. Do not generate the ICO files from `SemanticLens.png` alone.

## Usage

- Use `SemanticLens.svg` or `SemanticLens.png` at 48 px and above.
- Use the ICO files or the matching drawing in `source/` below 48 px.
- Keep clear space of at least 1/8 of the icon width on every side.
- Keep the tile. The lens is not designed to sit directly on a light background.
- Do not recolor, rotate, stretch, outline or add text or effects to the icon.

## License

These assets were drawn for SemanticLens from basic geometric shapes, without
third-party artwork, icon sets or fonts. They are distributed under the
repository's MIT license.
