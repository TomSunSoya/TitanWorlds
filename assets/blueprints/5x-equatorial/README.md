# 5× Equatorial Factories

**English** · [简体中文](README.zh-CN.md)

Three original DSP blueprints for Titan Worlds, built for a **5x rocky body with an actual radius of 1,000 and a 500-segment build grid**. One equatorial cell is about 2.51 m. Each group uses its own input and output belts, and places buildings, sorter ports and power poles at the actual cell spacing. Copy the three `.txt` files into the same subfolder of the game blueprint directory.

Choose a paved, empty stretch of the equator and paste along the east-west direction in the default orientation, avoiding buildings, exposed ore and latitude band boundaries. If surface veins block the spot, pick another empty spot or use buried-ore foundations on a test plot. The power poles in the blueprints need to be connected to a power source.

| Blueprint | Objects | Production facilities | Belts / sorters | Estimated full-load power budget |
|---|---:|---|---:|---:|
| 01 Equatorial iron gear, dual line | 798 | 40 arc smelters, 40 Assembler Mk.II | 510 / 160 | 48 MW |
| 02 Equatorial copper ingot | 4,624 | 384 arc smelters | 3,232 / 768 | 195 MW |
| 03 Equatorial iron gear | 11,400 | 576 arc smelters, 576 Assembler Mk.II | 7,272 / 2,304 | 687 MW |

**Sandbox stress test.** Turn on the sandbox tools and connect the power poles; the input monitors generate iron or copper ore on each belt group and the output monitors take back the gears or copper ingots. A fully powered artificial star can drive 01. In **normal mode**, feed ore onto the raw-material belt at the west end of each group and take goods from the product belt at the east end. 01 has two groups, 02 has 16 groups and 03 has 24 groups. Each group of 01 consumes at most 1,200 iron ore per minute, and each group of 02 / 03 consumes at most 1,440 copper or iron ore. The power table is estimated from equipment nameplates and varies with the operating duty cycle in practice.

**In-game verification.** DSP 0.10.35.29151, seed 32177647, an isolated save at planet 12 of Gamma Vulpeculae (狐狸座 γ). The three blueprints with 798, 4,624 and 11,400 objects each passed the vanilla build conditions and were committed successfully. When the largest array was complete it had 2,304 sorters connected at both ends, 48 monitors attached to belts and 72 transport paths. The dual-line sample was connected to an artificial star loaded with antimatter fuel rods, and all 40 smelters and 40 assemblers were observed working at the same time, with the two output monitors totaling 40 gears per second. The entity statistics of the first frame after committing the copper ingot sample were taken too early; a later runtime snapshot confirmed 384 smelters with the copper ingot recipe.
