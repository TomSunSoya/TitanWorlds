# 5× 赤道工厂 / 5× Equatorial Factories

三份原创 DSP 蓝图，适用于 Titan Worlds 的 **5× 岩质天体、实际半径 1,000、500 段建造网格**。赤道一格约 2.51 米。每组使用独立进出料带，按实际格距布置建筑、分拣器端口与电塔。可把三个 `.txt` 复制到游戏蓝图目录的同一子文件夹。

Three original DSP blueprints for Titan Worlds, built for a **5x rocky body with an actual radius of 1,000 and a 500-segment build grid**. One equatorial cell is about 2.51 m. Each group uses its own input and output belts, and places buildings, sorter ports and power poles at the actual cell spacing. Copy the three `.txt` files into the same subfolder of the game blueprint directory.

选择已铺平的赤道空地，以默认方向沿东西向粘贴，避开建筑、裸露矿物和纬带分界线。有地表矿脉阻挡时可另选空地，或在试验地块使用埋矿地基。蓝图内的电塔需要接入电源。

Choose a paved, empty stretch of the equator and paste along the east-west direction in the default orientation, avoiding buildings, exposed ore and latitude band boundaries. If surface veins block the spot, pick another empty spot or use buried-ore foundations on a test plot. The power poles in the blueprints need to be connected to a power source.

| 蓝图 | 对象数 | 生产设施 | 皮带 / 分拣器 | 估算满负荷供电预算 |
|---|---:|---|---:|---:|
| 01 赤道铁齿轮双线 | 798 | 40 座电弧熔炉、40 台二级制造台 | 510 / 160 | 48 MW |
| 02 赤道铜锭 | 4,624 | 384 座电弧熔炉 | 3,232 / 768 | 195 MW |
| 03 赤道铁齿轮 | 11,400 | 576 座电弧熔炉、576 台二级制造台 | 7,272 / 2,304 | 687 MW |

| Blueprint | Objects | Production facilities | Belts / sorters | Estimated full-load power budget |
|---|---:|---|---:|---:|
| 01 Equatorial iron gear, dual line | 798 | 40 arc smelters, 40 Assembler Mk.II | 510 / 160 | 48 MW |
| 02 Equatorial copper ingot | 4,624 | 384 arc smelters | 3,232 / 768 | 195 MW |
| 03 Equatorial iron gear | 11,400 | 576 arc smelters, 576 Assembler Mk.II | 7,272 / 2,304 | 687 MW |

**沙盒压测**。开启沙盒工具，接通电塔，进料监测器会在每组皮带上生成铁矿或铜矿，出料监测器回收齿轮或铜锭。可用一台满额供电的人造恒星驱动 01。**正常模式**下，向各组西端的原料带送矿，从东端的成品带取货。01 有两组，02 有 16 组，03 有 24 组。每组 01 每分钟最多消耗 1,200 铁矿，02 / 03 每组最多消耗 1,440 铜矿或铁矿。功耗表按设备铭牌估算，实际随运转占空比变化。

**Sandbox stress test.** Turn on the sandbox tools and connect the power poles; the input monitors generate iron or copper ore on each belt group and the output monitors take back the gears or copper ingots. A fully powered artificial star can drive 01. In **normal mode**, feed ore onto the raw-material belt at the west end of each group and take goods from the product belt at the east end. 01 has two groups, 02 has 16 groups and 03 has 24 groups. Each group of 01 consumes at most 1,200 iron ore per minute, and each group of 02 / 03 consumes at most 1,440 copper or iron ore. The power table is estimated from equipment nameplates and varies with the operating duty cycle in practice.

**实机验证**。DSP 0.10.35.29151，种子 32177647，狐狸座 γ - 12 号星的隔离档案。三份蓝图分别有 798、4,624、11,400 个对象通过原版建造条件并成功提交。最大阵列完工时有 2,304 个两端连接的分拣器、48 个接在带上的监测器和 72 条输送路径。双线样本接入装有反物质燃料棒的人造恒星，观测到全部 40 座熔炉与 40 台制造台同时工作，两个输出监测器合计 40 齿轮/秒。铜锭样本提交后首帧实体统计过早，稍后运行快照确认了 384 座铜锭配方熔炉。

**In-game verification.** DSP 0.10.35.29151, seed 32177647, an isolated save at planet 12 of Gamma Vulpeculae (狐狸座 γ). The three blueprints with 798, 4,624 and 11,400 objects each passed the vanilla build conditions and were committed successfully. When the largest array was complete it had 2,304 sorters connected at both ends, 48 monitors attached to belts and 72 transport paths. The dual-line sample was connected to an artificial star loaded with antimatter fuel rods, and all 40 smelters and 40 assemblers were observed working at the same time, with the two output monitors totaling 40 gears per second. The entity statistics of the first frame after committing the copper ingot sample were taken too early; a later runtime snapshot confirmed 384 smelters with the copper ingot recipe.
