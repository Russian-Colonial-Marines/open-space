# Detective UI assets

Adapted from [kinneb's /tg/station Detective UI #74459](https://github.com/tgstation/tgstation/pull/74459), merged at [99592fe8ee6134381036f307b2ce3da027a3596b](https://github.com/tgstation/tgstation/commit/99592fe8ee6134381036f307b2ce3da027a3596b). The assets come from [screen_detective.dmi](https://github.com/tgstation/tgstation/blob/99592fe8ee6134381036f307b2ce3da027a3596b/icons/hud/screen_detective.dmi) under [CC BY-SA 3.0](https://creativecommons.org/licenses/by-sa/3.0/), per the source README. No /tg/station code, layout, or game actions are included.

## Visual action map

`Slots/X.png` is the inventory placeholder for the native Arcane slot X. The placeholders do not bind keys or change interactions.

| Native Arcane texture | /tg/ state | Treatment |
|---|---|---|
| `SlotBackground.png` | `template` | 32×32 crop |
| `Slots/back.png` | `back` | 32×32 crop |
| `Slots/belt.png` | `belt` | 32×32 crop |
| `Slots/ears.png` | `ears` | 32×32 crop |
| `Slots/ears_right.png` | `ears` | 32×32 crop, mirrored for right ear |
| `Slots/glasses.png` | `glasses` | 32×32 crop |
| `Slots/gloves.png` | `gloves` | 32×32 crop |
| `Slots/hand_l.png` | `hand_l` | 32×32 crop |
| `Slots/hand_r.png` | `hand_r` | 32×32 crop |
| `Slots/head.png` | `head` | 32×32 crop |
| `Slots/id.png` | `id` | 32×32 crop |
| `Slots/mask.png` | `mask` | 32×32 crop |
| `Slots/neck.png` | `neck` | 32×32 crop |
| `Slots/pocket.png` | `pocket` | 32×32 crop |
| `Slots/shoes.png` | `shoes` | 32×32 crop |
| `Slots/suit.png` | `suit` | 32×32 crop |
| `Slots/suit_storage.png` | `suit_storage` | 32×32 crop |
| `Slots/toggle.png` | `toggle` | 32×32 crop |
| `Slots/uniform.png` | `uniform` | 32×32 crop |
| `template_small.png` | `template_small` | 32×32 crop |

### Native fallback adaptations

These retain the native Arcane art, geometry and alpha; only the colors change. Source: `Resources/Textures/Interface/Default` at Arcane revision d4475826594a4dafc3fd4e98c771891b54ae4bf4. The existing Default slot art attribution (Goonstation, PixelTK, YoungThugSS14; CC BY-NC-SA 3.0) is retained where applicable; no license change is made to any Arcane texture.

- `Slots/hand_l_no_letter.png`
- `Slots/hand_m.png`
- `Slots/hand_r_no_letter.png`
- `Slots/plug.png`
- `Slots/socks.png`
- `Slots/toggle-alt.png`
- `Slots/undershirt.png`
- `Slots/underwear.png`
- `Slots/web.png`
- `Slots/wrists.png`
- `item_status_left.png`
- `item_status_left_highlight.png`
- `item_status_right.png`
- `item_status_right_highlight.png`
- `slot_highlight.png`

All other textures (including storage, interaction verbs, combat toggle, drop, throw, hit-zone selector, cooldowns and disabled overlays) resolve to the stock Arcane/SS14 resource. The /tg/ `64x16_actions.dmi` entry `screen_detective` is only a preview swatch; its 64×16 artwork and /tg/-specific button labels are not transplanted as Arcane bindings. Powered-on/off, selected, hover, blocked and disabled behaviors remain native.
