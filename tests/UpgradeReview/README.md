# Galaxy upgrade · Design review evidence

[Architecture review](../../docs/architecture/galaxy-upgrade-review.md) · [中文审查](../../docs/architecture/galaxy-upgrade-review.zh-CN.md) · [Interaction study](../../docs/architecture/galaxy-upgrade-walkthrough.html)

**2026-12-29 · Offline only.** The C# observations describe the plugin. Node tests exercise the illustrative interface. A separate Mono host checks the native reader hooks. These checks do not start DSP or a browser or accept a personal save path.

**仅限离线评审。** C# 观察程序记录现有实现的行为，包含缺陷复现，不计入通过数。Node 测试针对提案样例中的状态逻辑及输出文本。两者都不能证明插件实机可用。程序使用自行创建的模拟数据，不接收玩家存档路径。

## Reproduce from the repository root

Use .NET SDK 10 and a verified isolated DSP 29659 managed directory with the matching BepInEx core. Replace the example path with the local isolated copy. The 1.3.0 working-tree changes must be present. Do not run from a plain 1.2.0 checkout. No release or deployment script is needed.

~~~powershell
$game = (Resolve-Path -LiteralPath '..\.local\dsp-29659-game').Path
$profile = (Resolve-Path -LiteralPath 'tests/UpgradeReview/UpgradeReview.targets').Path
dotnet build build/TitanWorlds.Build.csproj -c Release "-p:GameCopy=$game"
if ($LASTEXITCODE) { throw 'Core build failed' }
dotnet build tests/Validation/TitanWorlds.ValidationTests.csproj -c Release "-p:GameCopy=$game" "-p:CustomAfterMicrosoftCommonTargets=$profile" -p:OutputPath=bin/UpgradeReview/ -p:IntermediateOutputPath=obj/UpgradeReview/ -p:AppendTargetFrameworkToOutputPath=false
if ($LASTEXITCODE) { throw 'Audit build failed' }
dotnet tests/Validation/bin/UpgradeReview/TitanWorlds.ValidationTests.dll
if ($LASTEXITCODE) { throw 'Observation did not finish' }
node --test tests/UpgradeReview/walkthrough.test.cjs
~~~

[UpgradeReview.targets](UpgradeReview.targets) is opt-in. It adds [UpgradeReview.cs](UpgradeReview.cs) to the existing Validation sources for that one build, substitutes the entry point and puts its output in a separate folder. The file tests create a unique temporary directory and remove only that fixture in a finally block. The synthetic main file has a test scan section at offset 128 and arbitrary surrounding bytes. It is not a playable save.

仅上述命令为本次编译引入观察程序。常规 Validation、CI 和插件不引用此入口。观察程序复用已有恒星和轨道夹具，在临时目录创建合成主副档，用完清理。主档偏移 128 只属于合成样例，不能用于真实游戏。正常编译并运行 `--galaxy-upgrade` 与此程序是两条独立路径。

## Reader guards on standalone Mono

Use 64-bit Windows Python and the verified isolated copy with BepInEx 5.4.17.0. Run the core build above, then build the ordinary Validation host without the observation target.

~~~powershell
dotnet build tests/Validation/TitanWorlds.ValidationTests.csproj -c Release "-p:GameCopy=$game"
if ($LASTEXITCODE) { throw 'Validation build failed' }
python -B tests/UpgradeReview/run_reader_mono.py $game
if ($LASTEXITCODE) { throw 'Mono reader checks failed' }
~~~

[The runner](run_reader_mono.py) checks the game assembly, Mono runtime and HarmonyX hashes before starting the opt-in [managed checks](../Integration/UpgradeReaderChecks.cs). The desktop CLR cannot install every Unity hook. The standalone Mono process can install the reader and call its guarded entry points. It has no Unity native bindings. The diagnostic about unresolved `UnityEngine.Behaviour::set_enabled` means the live menu callback remains untested. A successful run covers the printed checks only. Keep the ordinary three- and four-argument compatibility checks separate.

独立 Mono 测试只在临时目录使用合成扫描数据。观察到 `Behaviour.set_enabled` 缺少 Unity 原生绑定及后续版本警告，菜单回调只核对调用顺序，未实测返回主菜单。不要将此项计入 Player 验收。

## Current iteration

See [iteration 4](../../docs/release/1.3.0-upgrade-iteration-4.md) for the current working-tree DLL and observations. Repeating the command above now exercises private candidate storage. C05 and C06 check whether the normal reader accepts those bytes. The expected result for both is false. C03 demonstrates the original positional hazard. The editor regression checks stable selection separately.

当前工作区的结果见[迭代四记录](../../docs/release/1.3.0-upgrade-iteration-4.md)。以下哈希与旧观察只用于改动前后对比。新观察应拒绝过期方案、错位换序和用普通读档入口读取候选，并保持自动主题选择。

## Recorded build before iteration 1

The local Steam public manifest reported installed and target build `27202173`. Both the installed and isolated Assembly-CSharp files hashed to `35475698C4F8212FB67E2345F1C4427C3E6953BE0AB3D049CD5AF61FCA6DF67C`. The combined working tree used base `38da89754dcac58036c91908d610c0ddc2ddbc06`. The earlier [development record](../../docs/release/1.3.0-upgrade-offline.md) applies only to the previous base `bc9541b`.

The core and both runners used the same DLL, SHA-256 `CD304ACAC63991571C79B5755B6A13840668B222E38CA48E325ACF5B49496E98`. The optional bridge built separately alongside the core, SHA-256 `AEAF78F1EF1AB1DDB3F70BD58969E07C71C66A1A2C204A67ADDDC0D500BE579D`. The bridge hash does not imply multiplayer support.

| Check on the new base | Result |
|---|---|
| Release core, optional bridge, Validation and observation build | 0 errors, 0 warnings |
| Validation `--galaxy-upgrade` | 12 passed |
| Validation `--designer` | 27 passed, including the current automatic-theme regression |
| Validation `--ui-redesign` | 49 passed |
| Validation `--save-readback` | 7 passed |
| Node 24.13 `walkthrough.test.cjs` | 12 passed. Static rendering of 21 study states × 2 languages × 2 compact flags is included |
| Native loads, Unity input and rendering, browser layout, gameplay, timing and release package | NOT_RUN |

The pure Node tests evaluate the embedded model and view functions. They check values, output text, actions, diagram coordinate separation at the specified floor and JavaScript syntax. They do not execute the DOM adapter or assert a browser's computed layout.

## C# observations before iteration 1

~~~text
C01 oldTarget=LaySide newDraft=ClockwiseRotate verifyOld=accepted
C02 systems=19 oilEdits=197 autoToExplicit=216 ofWhichGiants=19
C03 index=1 beforeKey=2 sameIndexAfterKey=3 newIndexOfOriginal=0
C04 origin=Busy missingTarget=Unsupported
C05 complete pending=True pairValid=True sameProcess=InvalidDataException
C06 lostReceipt pending=False pairValid=True
C07 truncatedReceipt recover=EndOfStreamException stageHidden=True
C08 intactReceipt recovered=1 repeated=0
C09 badFirst recover=EndOfStreamException secondStillHidden=True
C10 originalHashesUnchanged=True
C11 limitedSwap firstKey=2 select=accepted
C12 unselectedScanIdentical=True
~~~

A zero exit means the observations ran and their control checks held. C01, C02, C03, C06, C07, C09 and C11 require changes or stronger guards. After fixes, compare new observations against the desired invariants before adding acceptance assertions to the main suite.

本次只对照同步后的构建做定向验证。样例界面的检查包括中英文、普通及紧凑状态的输出、异常路径及坐标间距，不等于浏览器排版验收。所有实机项目仍为 `NOT_RUN`，不得把旧包数据归入此构建。
