# Titan Worlds · UI Review

Open `index.html` directly in a desktop browser, or serve this directory with a static file server. Both scenes, the procedural artwork, and all seven preview captures run locally. The language switch changes the entire workbench between Simplified Chinese and English.

## Review a build

1. Choose the galaxy setup or in-game badge scene. Use the viewport selector to fit a virtual game resolution inside your browser. Collapse the review bar for more space.
2. Select a quick scenario to inspect a captured seed, locate every tied maximum, edit Expert weights, or switch the Master chart between stellar and system scales. The selector retains the last applied scenario. Editing a draft and then choosing a replacement opens a confirmation. In the badge scene, select a sample, hover its size, and click its name to test renaming.
3. Open **Review notes & export** to rate each acceptance item or add a comment. **Pin on stage** records coordinates relative to the full virtual frame. Open a numbered pin to find its note. Resolving a note keeps it in the report.
4. Copy the Markdown summary or download a Markdown or JSON report. The footer marks review changes awaiting export. Notes, checklist entries, and saved profiles use browser-local storage. Each origin and browser profile has its own review data.

The Profiles panel exports new natural layouts as schema v12 JSON. Importing a v11 profile retains its independent size draws and exports it as v11. Paste into the text box when clipboard access is unavailable. Earlier formats and browser-only weighted parent capacities display a notice. The quick scenarios also cover pending and failed previews, correction of invalid input, rogue starts, legacy selections, the legacy combat restriction, and an unavailable Dyson radius. The latter cases exercise browser review states.

## Preview data

The recorded cases use DSP build **0.10.35.29151**, 20 requested systems, and seed **24681357**, plus one alternate seed. The six expanded captures use `titanworlds-layout-3-astro`.

| Captured configuration | Seed | Bodies |
| --- | ---: | ---: |
| Large Worlds | 24681357 | 234 |
| Moon Rich | 24681357 | 377 |
| More Planets | 24681357 | 296 |
| Mixed | 24681357 | 226 |
| Vanilla Equivalent | 24681357 | 68 |
| Master, four-star 2+2 birth system | 24681357 | 234 |
| Large Worlds | 12345678 | 231 |

The exporter ran the managed generator and `GalaxyPreview.FromSnapshot` against the local product and game assemblies. Each capture includes its frozen descriptor, contract identity, preview highlights, body rows, and native orbit samples where applicable. Large Worlds at the primary seed selects **#305**, a **5×** rocky primary with a **1,000 m** radius on system 3’s fifth orbit. Its moon **#306** is **1.5×**. The badge scene illustrates the primary. Resource-type counts describe theme vein types or collectible gas items. Rare-vein counts describe planned evolution clusters.

Layout-3 keeps every rocky size drawn in a system and its birth moon at 1×. Each rocky parent receives the largest size in its family. An oversized giant moon exchanges sizes with an eligible moon of a larger giant, then with a rocky primary if needed. If neither slot is available, the moon retains its draw.

Other settings open a deterministic **Simulated live preview** for interaction testing. Its environmental values and orbital illustration are approximations. The native layout uses a fixed moon capacity per parent class. The review site's weighted capacity option samples a feasible cap per system and is labeled as a browser simulation. Start ends the browser demonstration at the handoff to DSP's native goal selection. Badge sample names can be edited within the session.

## Static hosting

Use the complete contents of `docs/ui-review/` as the GitHub Pages deployment artifact, with `index.html` and the empty `.nojekyll` at its root. Preserve the relative locations of all scripts, stylesheets, and snapshot data. The same files work under a repository URL prefix and on a local drive. There is no install or build step.
