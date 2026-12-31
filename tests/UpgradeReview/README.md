# Galaxy upgrade · Design review evidence

[Architecture review](../../docs/architecture/galaxy-upgrade-review.md) · [中文审查](../../docs/architecture/galaxy-upgrade-review.zh-CN.md) · [Interaction study](../../docs/architecture/galaxy-upgrade-walkthrough.html)

**2026-12-29 · Offline only.** The C# observations describe the plugin. Node tests exercise the illustrative interface. A separate Mono host checks the native reader hooks. The optional Python file comparison reads already isolated test copies. None of these commands starts DSP or a browser.

**仅限离线评审。** C# 观察程序记录现有实现的行为，包含缺陷复现，不计入通过数。Node 测试针对提案样例中的状态逻辑及输出文本。两者都使用自行创建的模拟数据。下方可选的跨版本检查和文件比较只用隔离测试副本，勿传入个人存档。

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

## Vanilla import checks

Run `verify_player_pair.py` on isolated inputs. For a vanilla source, first make an independently verified **as-is** copy. Pass its main file to `--vanilla-as-is` for both comparisons. Supply the scan offsets recorded by the private reader, without searching for marker bytes. For an as-is check use the reference itself as the destination and pass body ID 0. For a custom conversion pass an actual body ID on the changed system, plus `--also-host` for any other changed systems. For subsequent edits to a v13 world pass the paired source and omit `--vanilla-as-is`. Add `--history` to verify the matching isolated display record.

原版输入先创建通过重启验证的原样副本。分析原样迁移时，用相同副本作为目标与 `--vanilla-as-is` 参数，天体 ID 填 0。分析自定义迁移时保留该参数，把目标换成改造副本，天体 ID 选已改星系中的天体。扫描区间必须来自实际读取记录。再次改造 v13 副本时，两边均为配对存档，不传此参数。可加 `--history` 核对对应的隔离历史记录。

## Reader guards on standalone Mono

Use 64-bit Windows Python and the verified isolated copy with BepInEx 5.4.17.0. Run the core build above, then build the ordinary Validation host without the observation target.

~~~powershell
dotnet build tests/Validation/TitanWorlds.ValidationTests.csproj -c Release "-p:GameCopy=$game"
if ($LASTEXITCODE) { throw 'Validation build failed' }
python -B tests/UpgradeReview/run_reader_mono.py $game
if ($LASTEXITCODE) { throw 'Mono reader checks failed' }
~~~

[The runner](run_reader_mono.py) checks the game assembly, Mono runtime and HarmonyX hashes before starting the opt-in [managed checks](../Integration/UpgradeReaderChecks.cs). The desktop CLR cannot install every Unity hook. The standalone Mono process can install the reader and call its guarded entry points. It has no Unity native bindings. The diagnostic about unresolved `UnityEngine.Behaviour::set_enabled` means the live menu callback remains untested. A successful run covers the printed checks only. Keep the ordinary three- and four-argument compatibility checks separate.

默认的独立 Mono 测试在临时目录使用合成扫描数据。观察到 `Behaviour.set_enabled` 缺少 Unity 原生绑定及后续版本警告，菜单回调只核对调用顺序，未实测返回主菜单。不要将此项计入 Player 验收。

### Cross-version checks on disposable Player files

Use an existing isolated run with `isolated.flag` at its root and both original and upgraded manual pairs under `data/docs/Dyson Sphere Program/Save`. Keep the game closed. The optional second invocation requires the exact 1.2.0 reader built at `283164a`. Replace the paths with the trusted test locations.

~~~powershell
$fixtures = (Resolve-Path -LiteralPath '..\.local\runs\dev-130-scope-20261229').Path
$legacy = (Resolve-Path -LiteralPath '..\.local\runs\accept-120-283164a-20261228-150029\candidate-extract\TitanWorlds.dll').Path
python -B tests/UpgradeReview/run_reader_mono.py $game --fixture-root $fixtures
if ($LASTEXITCODE) { throw 'Current reader failed' }
python -B tests/UpgradeReview/run_reader_mono.py $game --fixture-root $fixtures --reader-120 $legacy
if ($LASTEXITCODE) { throw 'Legacy reader failed' }
python -B tests/UpgradeReview/run_reader_mono.py $game --fixture-root $fixtures --check-plans
if ($LASTEXITCODE) { throw 'Proposal check failed' }
~~~

This mode checks every manual `.dsv` and its `.dsv.twmeta` partner, skips names starting with `_`, and compares both hashes before and after reading. Both readers must accept the original fixtures. Only the current reader may accept a contract containing `upgrades`. Standalone Mono uses `--optimize=-float32` for this check because the float32 optimizer can change recomputed central-star values even in original saves. There is no retry or floating-point override in the plugin.

只用一次性隔离测试目录。两组命令分别运行当前和旧版的静态副档读取器。读前读后核对主副档完整摘要，要求旧版拒绝升级副本。该检查不启动游戏、不导入世界，也不代替正常游玩和重新存档验证。

The optional `--check-plans` run uses the current reader and a synthetic protection index. It prepares detached drafts against actual saved contracts, checks exclusions and reversibility, and never replays a playable world. Use the normal Validation host with `--galaxy-planning` for the current survey, template, draft and verification-record tests. They also run in `--galaxy-upgrade`.

`--check-plans` 对实际历史契约应用模拟保护标记，核对草稿准备和撤销。它不能证明真实星系的修改资格。独立运行 `--galaxy-planning` 可检查洞察、模板、草稿与验证记录。

## Companion file interoperability

The optional check below runs the DSPModSave 1.2.2 and UXAssist 1.6.4 or 1.6.5 serializers on synthetic data. Use the isolated DLL directory for exactly one version at a time. The host checks the input DLL hashes before calling the serializers. It does not start DSP, run plugin startup code, or require a save path.

~~~powershell
$hostExe = 'tests/Validation/bin/Release/net10.0/ReleaseCompat/TitanWorlds.ValidationTests.exe'
$core = (Resolve-Path 'dist/TitanWorlds/TitanWorlds.dll').Path
& $hostExe --upgrade-companion "$game\DSPGAME_Data\Managed" "$game\BepInEx\core" $core $pluginDirectory
if ($LASTEXITCODE) { throw 'Companion check failed' }
~~~

提供同一套隔离依赖目录，每次只放一份 UXAssist 和 DSPModSave。测试核对空记录容器，再写出六个计数和一条历史记录，清空测试内存后，用原模组代码读回，检查所有值和文件字节。该测试不会在游戏里启用其他插件。

## Independent Player file comparison

[verify_player_pair.py](verify_player_pair.py) is a read-only check for two **disposable test files** from an authorized isolated run. It takes the original and copied main files, the observed common scan start, the two exclusive scan ends and one target body ID. Use the actual positions recorded by the native import and copy transaction. Never estimate the offsets or reuse numbers from fixtures.

~~~powershell
python -B tests/UpgradeReview/verify_player_pair.py $source $copy $start $sourceEnd $copyEnd $bodyId
~~~

For a batch, pass `--also-host` once per additional approved system. Use the original plan to choose these IDs. Do not derive the allowed scope from the output being checked.

Supply `--history <path-to-twresult>` for a named copy. This additionally checks the bounded record, original name, generated suffix, tick, approved systems, planet and moon counts, and the upper bound for visible mineral coverage. All comparisons verify body roles, parent assignments and selected mineral rules against the saved scans. Run `python -B -m unittest discover -s tests/UpgradeReview` for synthetic counterexamples.

The script checks both complete SHA-256 pairs, writer information, bytes outside the observed block and total length field, unselected star contracts and rules, scan records, vegetation flags and optional companion bytes. The mineral totals refer to the given numeric ID. Its identity can change after adding a moon. The tool does not infer player eligibility or certify a playable world.

仅用于已获授权的隔离实机测试产物。参数依次为源主档、副本主档、共同的扫描区起点、源档扫描区末尾、副本扫描区末尾和目标天体编号。末尾使用读完该区间后的位置。更改天体结构可能改变编号对应的天体。不可把同一编号的矿量差异直接理解为同一颗行星的变化。

## Current iteration

See [iteration 6](../../docs/release/1.3.0-upgrade-iteration-6.md) for the tested builds and scope. Repeating the command above exercises private candidate storage. C05 and C06 check whether the normal reader accepts those bytes. The expected result for both is false. C03 demonstrates the original positional hazard. The editor regression checks stable selection separately.

当前工作区的结果见[迭代六记录](../../docs/release/1.3.0-upgrade-iteration-6.md)。以下哈希与旧观察只用于改动前后对比。新观察应拒绝过期方案、错位换序和用普通读档入口读取候选，并保持自动主题选择。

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
