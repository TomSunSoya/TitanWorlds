# Official system templates and copying a system

**English** · [简体中文](galaxy-designer-templates.zh-CN.md)

**1.2.0 development build · Offline checks complete.** In-game interaction, actual starts and loading the resulting saves in a new process still need verification. The diagrams show the birth systems from the offline fixtures. Marker sizes, paths and spacing are illustrative.

## Try a template

Open **Designer → Templates**, **Master → Preview official system templates** or **Profiles → Official system templates**. Select a template to generate an independent preview. The two built-in profiles both use Master mode, 20 systems and astrophysical rules. Native game settings such as combat and resource supply remain in effect.

**Replace entire draft** changes the seed, rules and all system edits. It also clears the undo history and detaches the new draft from the previous profile file. Save the current draft first if you want to keep it. **Cancel** or **Esc** returns to the original draft. Applying a template never writes a profile, starts a game or creates a save.

In both diagrams, Roman numerals indicate primary orbits. The boxes under each orbit list its moons. Gold marks the birth world, **#103**, the first moon of **#102**. The number next to each primary gives its radius multiplier relative to its own class.

### Twin Suns

[Full profile](../../src/Configuration/Templates/twin-suns.json) · Seed `00000020`

Star A keeps its native identity. This seed produces a G star. Star B is a K companion. Select **Stars** to inspect their paths, then return to the system view to explore nine planets and six moons. The first planet’s moon is **#107** because the generator reserves **#103** for the birth world.

![A G and K binary. Planet 102 has moons 103–106. Planets 101 and 112 each have one moon.](../images/galaxy-designer-plan/twin-suns.svg)

### Giant’s Cradle

[Full profile](../../src/Configuration/Templates/giants-cradle.json) · Seed `00004645`

This single-star system has four primary planets. The giant on orbit II has a radius of 3× and five moons, **#103–107**. Select **Moons** to inspect the family. Toggle **AU** for a distance scale measured from the parent.

![Planet 102 is a giant with five moons. The birth world is the innermost moon.](../images/galaxy-designer-plan/giants-cradle.svg)

## Copy inside the current galaxy

1. Select an outer system in the designer. Open the inspector on a compact screen.
2. Choose **Copy inherited layout** or **Copy system design**. Select an unedited outer system. Home, the source itself and destinations with edits are unavailable. Copying is disabled for wide layouts.
3. Check the destination number, star types, planet and moon counts and the list of other systems affected by generation. Compare **Before** and **After**. You can inspect the map, switch between the stellar and moon views and check distances in AU.
4. In **After**, choose **Copy to #…** once. The editor selects the destination and requests a fresh preview. **Undo** returns to the source in one step. **Redo** restores the copy. The profile file stays unchanged until you save it.

| Source | What the destination receives |
| --- | --- |
| Fully inherited | Star count with automatic choices, planet classes, radius multipliers and moon families from the current preview. The source keeps its inherited rules. |
| Only stars edited | Member count and choices. The target’s planets follow its own generation rules. |
| Only planets edited | The planet tree. The target keeps its own stellar rules. |
| Stars and planets edited | Both sets of choices. |

An explicit planet tree carries order, parent links, sizes, size and group locks, chosen themes, rotation and ore rules. Automatic choices stay automatic. Reroll counters start at zero. The target keeps its native host number and seed. The generator assigns body IDs, solves orbits and derives new seeds and terrain. A matching layout can produce different surface resources.

A failed preview, missing dependency, stale result or external profile edit prevents confirmation. If the file changed, cancel and **Save as** under another name to preserve your draft, or reload the file after reviewing it. Copying across galaxy seeds is outside this version.

See the [designer implementation notes](system-designer.md) and [offline verification record](galaxy-designer-requirements.md#11-template-and-copy-verification).
