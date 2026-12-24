# S3 蓝图模块

[English](README.md) · **简体中文**

`tests/Performance/Scenarios/S3BlueprintGenerator.cs` 使用在 29659 核实的原型编号生成蓝图。所有模块只用原版建筑，不使用监测器生成物品。

在全新目录执行 `dotnet run --project tests/Performance/Scenarios/S3BlueprintGenerator.csproj -c Release -p:GameCopy=<isolated-copy> -- <output>`。29151 和 29659 的引用程序集生成相同文件。逐个重新导入，核对对象数和所有分拣器两端。参见[独立供料线检查](../1.1.5-recheck/MIXED.md)。

| 文件 | SHA-256 | 内容 |
| --- | --- | --- |
| s3-circuit.txt | `253b0b7923a7561460bcd5ec00933520ead76a44d803d00a10727e116f3f96eb` | 117 个对象。8 台二级制造台（配方 50）、74 条带、19 个分拣器、3 个仓储箱（铁锭和铜锭单料箱共用一条混带，另有成品箱）、12 座电塔、1 颗人造恒星。 |
| s3-copper.txt | `52aaaacd3925e47a5dbde6820bf45b72e083a98d8e551021b7ef427481d6c712` | 133 个对象。10 座电弧熔炉（配方 3）、90 条带、22 个分拣器、2 个仓储箱、8 座电塔、1 颗人造恒星。 |
| s3-gear.txt | `66c333df9f2be4d26a27d9783311e9984993ad96f2a5d7a1ef6d513a525ac641` | 214 个对象。10 座电弧熔炉（配方 1）、10 台二级制造台（配方 5）、135 条三级带、42 个分拣器、2 个小仓储箱、14 座电塔、1 颗人造恒星。 |
| s3-circuit-split.txt | `3481ba80881a234128ddc7f65525f65ff703f4cefab58da9536b6d2c4b60d3b5` | 128 个对象。5 台二级电路板制造台、84 条三级带、22 个分拣器、7 个小仓储箱、9 座电塔、1 颗人造恒星。铁、铜独立供料。 |
| s3-station.txt | `6db0b5b71c2608ea5bc71ad8a6776d50b9c0e3704f3309974fdb1b8ee349b7de` | 3 个对象。星际物流站（2104）、人造恒星（2210）、卫星配电站（2212）各一座。 |
