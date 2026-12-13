# Titan Worlds 新游戏界面改造需求方案 / UI Redesign Requirements for the Titan Worlds New-Game Screen

定案 v0.2 · 2026-12-10 · 开发分支 `feat/ui-redesign` · 产品基线 `v1.0.0`（`79db5b7`）

Final v0.2 · 2026-12-10 · development branch `feat/ui-redesign` · product baseline `v1.0.0` (`79db5b7`)

## 一、要解决什么问题 / 1. The Problem to Solve

玩家在开新档时通常先有一个玩法愿望，例如“想找一颗大岩星建厂”或“想看看一颗行星带好几颗卫星”。这轮改造要让玩家在进游戏前回答三个问题：我选的预设会改变什么？这个种子实际生成了什么？我想去的天体在哪里？

When starting a new save, players usually have a play goal in mind first, for example "find a large rocky planet to build a factory on" or "see a planet with several moons". This redesign lets players answer three questions before entering the game: what will my chosen preset change, what did this seed actually generate, and where is the body I want to go to?

1.0 已有原版星图入口、五个预设、逐系预览和受校验的开始按钮。当前简单模式先展示标准／流浪开局，再列出预设。自然布局在设置页解释出生天体固定 1×、数量和卫星分配的生效范围；实际天体在预览页逐系查看。这是从现有代码可以确认的操作路径。“首次使用的人会卡在哪里”仍是待验证假设。首轮用可复现任务衡量找入口、找结果和纠错的成本。

Version 1.0 already has the vanilla starmap entry, five presets, a per-system preview and a validated start button. The current Simple mode first shows Standard / Rogue start and then lists the presets. The setup page explains that the natural layout fixes the birth body at 1x and where the counts and moon allocation apply; the actual bodies are viewed system by system on the preview page. This is the operating path that can be confirmed from the existing code. "Where a first-time user gets stuck" remains an assumption to be validated. The first round measures the cost of finding the entry, finding results and correcting errors with reproducible tasks.

## 二、首版范围和操作流程 / 2. First-Release Scope and Flow

主要服务两类人：想尽快开始一个特色世界的玩家，以及熟悉 DSP、想反复换种子挑世界的玩家。首版覆盖新游戏星图入口、简单／专家／大师／配置的操作改造、预览联动、游戏内行星详情的尺寸标记和安装页图示。不改变生成算法、平衡、存档格式、配置迁移或游戏内星图导航。

The feature mainly serves two kinds of players: those who want to start a distinctive world quickly, and those who know DSP and want to change seeds repeatedly to pick a world. The first release covers the new-game starmap entry, the reworked Simple / Expert / Master / Profiles interactions, preview linkage, the size badge in in-game planet details and the install-page illustrations. It does not change the generation algorithm, balance, save format, profile migration or in-game starmap navigation.

### 2.1 左右分栏与视觉 / 2.1 Split Panes and Visual Style

从原版新游戏星图打开居中的左右分栏模态窗口，基准约 `1180 × 760`。从 `1280 × 800`、1080p 到 4K 按可用空间适配。窄屏下两栏各自滚动，保留状态与开始等主要操作，不遮挡另一栏；高分辨率下保持字号和信息层次，不把控件简单拉伸到全屏。

A centered split-pane modal window opens from the vanilla new-game starmap, with a baseline of about `1180 × 760`. It adapts to the available space from `1280 × 800` and 1080p up to 4K. On narrow screens the two panes scroll independently and keep the status and Start actions visible without covering the other pane. At high resolutions it keeps font sizes and information hierarchy instead of simply stretching controls to full screen.

- **左栏设置**放模式入口、预设或编辑器、种子与恒星数，以及校验状态和开始操作。
  **Left pane (settings)** holds the mode entry, the presets or editor, the seed and star count, and the validation status and start action.
- **右栏实时预览**上方是当前结果的亮点卡，下方在「银河总览」和「星系详情」间就地切换。总览有可筛选的星系列表，详情有结构化天体表和多星轨道图。天体表区分主行星、卫星和母体关系，并显示实际尺寸；轨道图表达当前星系的恒星成员与轨道关系。两种视图共用同一预览和选中系统，切换不启动生成。
  **Right pane (live preview)** shows the highlight cards for the current result on top, and below them switches in place between "Galaxy overview" and "System detail". The overview has a filterable system list; the detail has a structured body table and a multi-star orbit diagram. The body table distinguishes primary planets, moons and parent relations and shows actual sizes; the orbit diagram shows the star members and orbit relations of the current system. Both views share the same preview and selected system, and switching does not start generation.
- **原版风格**通过运行时复用 DSP 界面的原生精灵、字体和控件样式保持一致。全息面板采用半透明深海军蓝和 1 px 青色描边，当前目标和重点信息用琥珀色强调。强调状态需有文字标记，不能只靠颜色。
  **Vanilla style** is kept consistent at runtime by reusing the native sprites, fonts and control styles of the DSP interface. The holographic panel uses translucent deep navy with a 1 px cyan outline, and amber emphasizes the current target and key information. Emphasized states must also carry a text marker and must not rely on color alone.

### 2.2 简单模式与高级入口 / 2.2 Simple Mode and Advanced Entry

简单模式首屏是五张预设卡。每张卡用一句话同时解释玩法和生效范围，以下按默认扩展自然布局说明。已有配置按它实际生效的布局标注，不套用新版生成数值。结构不匹配时五张卡均不高亮，显示「自定义／已加载配置」横幅和通用亮点，仍可一键选用任一可用的预设。切换预设只改变面板草稿，不覆写已保存配置。

The first screen of Simple mode is five preset cards. Each card explains both the play style and the scope in effect in one sentence, described below for the default extended natural layout. An existing profile is labeled by the layout it actually runs under, without applying the newer generation values. When the structure does not match, none of the five cards is highlighted and a "Customized draft / Loaded profile" banner with generic highlights is shown, while any available preset can still be selected in one click. Switching presets only changes the panel draft and does not overwrite saved profiles.

| 预设 | 卡片说明 | 当次预览亮点与跳转 |
|---|---|---|
| 原版等价 `Vanilla` | 全银河沿用原版天体布局，适合原版方式开局。 | 明确说明为原版布局。 |
| 更多行星 `MorePlanets` | 提高外围系统的主行星数量，适合挑选天体较多的星系。 | 显示外围主行星实得范围，一键到达主行星最多的星系。 |
| 大型世界 `LargeWorlds` | 提高外围大尺寸岩质天体和巨星的出现机会，出生行星仍为 1×。 | 分别显示出生系和全银河最大的岩质天体，可各自一键定位；两者为同一天体时合为一条。 |
| 卫星丰富 `MoonRich` | 增加外围系统的卫星数量和母体的载月机会，适合寻找多卫星星系。 | 显示拥有最多直接卫星的母体、卫星数与所在星系，一键定位母体。 |
| 混合配置 `Mixed` | 在外围系统混合不同巨星数量和天体尺寸，适合兼顾多样性与探索。 | 显示出生系主行星数、卫星数与最大岩质天体，一键到达出生系。 |

| Preset | Card text | Highlight and jump for the current preview |
|---|---|---|
| Vanilla equivalent `Vanilla` | The whole galaxy keeps the vanilla body layout, for starting the vanilla way. | States clearly that this is the vanilla layout. |
| More planets `MorePlanets` | Raises the number of primary planets in outer systems, for picking systems with many bodies. | Shows the obtained range of outer primary planets and jumps in one click to the system with the most primary planets. |
| Large worlds `LargeWorlds` | Raises the chance of large rocky bodies and giants in outer systems; the birth planet stays 1x. | Shows the largest rocky body of the birth system and of the whole galaxy, each locatable in one click; if both are the same body they merge into one entry. |
| Moon-rich `MoonRich` | Increases moon counts in outer systems and the chance that a parent carries moons, for finding systems with many moons. | Shows the parent with the most direct moons, the moon count and its system, and locates the parent in one click. |
| Mixed `Mixed` | Mixes giant counts and body sizes in outer systems, balancing variety and exploration. | Shows the birth system's primary planet count, moon count and largest rocky body, and jumps to the birth system in one click. |

简单模式的「高级与实验选项」默认折叠。展开后可切换默认开启的「天体物理规则」、主动选择实验性「流浪开局」，也可从这里直接进入专家、大师和配置。天体物理规则沿用现有模式下的生效限制，原版等价与流浪开局不因开关而转用扩展生成。流浪开局启用前说明静止虚拟锚点不是实体恒星，但仍维持行星归属、导航和存档。请求总数包含该锚点，锚点无日照、太阳能和戴森系统，黑雾沿用原版设置。流浪开局只支持简单模式与原版天体布局，不写入用户配置，保存／导出前须关闭；打开或导入标准配置沿用关闭实验开局的规则。

The "Advanced & experimental" section of Simple mode is collapsed by default. Once expanded, it can toggle "Astrophysical rules" (on by default) and opt in to the experimental "Rogue start", and it also leads directly to Expert, Master and Profiles. Astrophysical rules keep the existing per-mode limits of effect; Vanilla equivalent and Rogue start do not switch to the extended generation because of the toggle. Before Rogue start is enabled, the panel explains that the static virtual anchor is not a physical star but still maintains planet ownership, navigation and saves. The requested system total includes this anchor; the anchor has no sunlight, solar power or Dyson system, and Dark Fog follows the vanilla setting. Rogue start supports only Simple mode with the vanilla body layout and is not written to user profiles; it must be turned off before saving or exporting, and opening or importing a standard profile follows the rule that turns the experimental start off.

### 2.3 专家、大师与配置 / 2.3 Expert, Master and Profiles

本次追加的自然布局使用 `titanworlds-planetary-layout-3` 和用户配置 v12。每个星系先按权重完成原有抽取，再交换岩质天体的尺寸。岩质主行星取得本族最大档位。卫星大于巨星时，先寻找能容纳它的巨星系统内的卫星，再寻找可交换的岩质主行星；无合适位置时保留原尺寸。出生卫星固定 1×。v10、v11 配置和已有存档按各自记录的布局版本生成。

The natural layout added in this round uses `titanworlds-planetary-layout-3` and user profile v12. Each system first completes the original draws by weight, and then the sizes of rocky bodies are swapped. A rocky primary planet receives the largest tier of its family. When a moon is larger than a giant, the search first looks for a moon inside a giant system that can hold it, then for a rocky primary planet it can swap with; if there is no suitable place the original size stays. The birth moon is fixed at 1x. Profiles v10 and v11 and existing saves generate under the layout version each of them recorded.

专家、大师将相关控件按用途分组为卡片，相同参数采用一致的交互。数量分布使用「固定／范围」分段切换，数值可用 `−`／`+` 步进。尺寸权重使用紧凑的九列条形控件，对应 `1×、1.5×、2×、2.5×、3×、3.5×、4×、4.5×、5×`。恒星光谱和特殊星体用带文字、按类别着色的标签识别。配置页采用双栏管理，左侧列出内置和用户配置，右侧显示所选配置的模式、参数及适用操作，沿用现有导入、导出、另存和旧配置选择流程。

Expert and Master group the related controls into cards by purpose, and identical parameters use the same interaction. Count distributions use a "Fixed / Range" segmented switch, and values can be stepped with `-` / `+`. Size weights use a compact nine-column bar control corresponding to `1×, 1.5×, 2×, 2.5×, 3×, 3.5×, 4×, 4.5×, 5×`. Star spectra and special bodies are identified by text labels colored by category. The Profiles page uses two-pane management: the left lists the built-in and user profiles, and the right shows the mode, parameters and applicable actions of the selected profile, keeping the existing import, export, save-as and old-profile selection flows.

### 2.4 主要操作路径 / 2.4 Main Operation Paths

| 从哪里开始 | 玩家能做什么 | 操作后应看见什么 |
|---|---|---|
| 原版新游戏星图 | 打开 Titan Worlds | 简单模式下先看到玩法预设、当前选中项或自定义／配置横幅、右侧实时预览和开始操作；原版等价开局仍可选 |
| 简单模式 | 选「大型世界」或「卫星丰富」 | 就地看见该预设的作用范围、出生天体说明和当前种子的实际结果 |
| 当前种子 | 换种子，或点亮点的定位按钮 | 换种子时旧结果失效；跳转时直接进入星系详情并标出目标，返回时保留预设和种子 |
| 已就绪 | 直接开始，或展开高级入口 | 开始采用当前预览通过校验的设置；高级入口保留专家、大师、配置与实验开局 |

| Starting point | What the player can do | What they should see afterwards |
|---|---|---|
| Vanilla new-game starmap | Open Titan Worlds | In Simple mode, first the play presets, the current selection or the Customized / Profile banner, the live preview on the right and the start action; the Vanilla-equivalent start remains selectable |
| Simple mode | Choose "Large worlds" or "Moon-rich" | See in place the scope of that preset, the birth body note and the actual result for the current seed |
| Current seed | Change the seed, or click the locate button of a highlight | When the seed changes the old result becomes invalid; a jump enters the system detail directly and marks the target, and going back keeps the preset and seed |
| Ready | Start directly, or expand the advanced entry | Start uses the settings that passed validation in the current preview; the advanced entry keeps Expert, Master, Profiles and the experimental start |

## 三、首版需求与完成条件 / 3. First-Release Requirements and Completion Criteria

| 编号／优先级 | 需求 | 可观察的完成条件 |
|---|---|---|
| U1 必做 | 简单模式按玩法选择 | 保留五种预设语义及首次打开的选择规则。每张预设卡用一句话解释玩法和适用范围；不匹配的草稿或配置不高亮任何卡，显示横幅及通用亮点，并可一键选用预设。标准开局无需处理实验选项；高级区保留默认开启的天体物理规则和启用前带警告的流浪开局。 |
| U2 必做 | 预设效果与种子结果同时可读 | 「大型世界」分别给出出生系和全银河最大的岩质天体，允许岩质卫星入选；两者相同则合为一条。「卫星丰富」给出拥有最多直接卫星的母体、卫星数和所在星系。「更多行星」显示外围系统实得的主行星数范围，排除卫星；没有外围系统时说明范围为空。「混合配置」显示出生系主行星数、卫星数和最大岩质尺寸。「原版等价」明确原版布局。所有数值均来自当前预览。 |
| U3 必做 | 跳到结果、换种子后继续比较 | 四个扩展预设的可定位结果均可一键打开目标星系。目标天体行以「★ 目标」及强调色标记并自动滚入视野，只有星系目标时则标记对应系统行及详情标题。详情有明确的「返回总览」入口，返回仍可看亮点并保留预设和种子。手动换星系、预设或种子时清除旧标记。并列与空状态遵循下方亮点口径，多个 1× 岩星也照实显示。 |
| U4 必做 | 在卡住的位置给出恢复动作 | 区分输入无效、等待计算、计算中、预览失败、待处理旧配置、可开始。数值错误标出字段及允许范围；计算失败可重试；旧配置沿用现有明确选择。连续换种、立即切预设或关闭重开时，过期结果不能恢复旧亮点或放行开始按钮。 |
| U5 必做 | 现有玩家沿原流程继续开局 | 从同一入口可进入专家、大师、配置导入导出和流浪开局。专家／大师有分组、固定／范围、步进、尺寸权重与恒星标签，配置页用双栏。打开已有配置时展示其实际模式及参数。仅查看预览、返回或切换标签不会覆写用户配置。中文和英文都有完整标签、状态和恢复动作。 |
| U6 配套 | 发布页提供一个可复现的开局示例 | 两张来自同一候选版的实机图分别标出星图入口和种子亮点。附游戏／Mod 版本、种子、恒星数、预设和影响结果的设置。用全新测试配置复现后才刊登示例数值。 |

| ID / Priority | Requirement | Observable completion criteria |
|---|---|---|
| U1 Must | Simple mode chooses by play style | Keep the five preset semantics and the selection rule on first open. Each preset card explains the play style and scope in one sentence; a non-matching draft or profile highlights no card, shows a banner and generic highlights, and a preset can be chosen in one click. The standard start needs no experimental option handling; the advanced section keeps the default-on astrophysical rules and the Rogue start with a warning before enabling. |
| U2 Must | Preset effect and seed result readable together | "Large worlds" gives the largest rocky body of the birth system and of the whole galaxy separately, and allows rocky moons; if they are the same they merge into one entry. "Moon-rich" gives the parent with the most direct moons, the moon count and its system. "More planets" shows the range of primary planet counts obtained in outer systems, excluding moons; when there are no outer systems it says the range is empty. "Mixed" shows the birth system's primary planet count, moon count and largest rocky size. "Vanilla equivalent" states the vanilla layout clearly. All values come from the current preview. |
| U3 Must | Jump to the result, keep comparing after changing the seed | The locatable results of the four extended presets each open the target system in one click. The target body row is marked "★ Target" with the emphasis color and scrolls into view automatically; if there is only a system target, the matching system row and the detail title are marked. The detail has a clear "Back to overview" entry, and going back still shows the highlights and keeps the preset and seed. Manually changing the system, preset or seed clears the old marker. Ties and empty states follow the highlight rules below, and multiple 1x rocky planets are shown as they are. |
| U4 Must | Give a recovery action where players get stuck | Distinguish invalid input, waiting for computation, computing, preview failed, old profile pending and ready. A numeric error marks the field and the allowed range; a failed computation can be retried; an old profile keeps the existing explicit choice. When seeds are changed repeatedly, a preset is switched immediately or the panel is closed and reopened, a stale result must not restore an old highlight or release the Start button. |
| U5 Must | Existing players continue the start in the original flow | From the same entry the player can reach Expert, Master, profile import and export, and the Rogue start. Expert / Master have grouping, Fixed / Range, stepping, size weights and star labels, and the Profiles page uses two panes. Opening an existing profile shows its actual mode and parameters. Only viewing the preview, going back or switching tabs does not overwrite user profiles. Both Chinese and English have complete labels, states and recovery actions. |
| U6 Supporting | The release page provides one reproducible start example | Two in-game screenshots from the same candidate build mark the starmap entry and the seed highlights. They come with the game / mod version, seed, star count, preset and the settings that affect the result. Example values are published only after reproducing them with a fresh test profile. |

### 3.1 亮点口径 / 3.1 Highlight Rules

“最大岩质天体”包含岩质主行星与岩质卫星，按实际半径取三位小数后比较，并展示相对于该类别标准半径的倍率。已知尺寸优先于未知尺寸。若仅有未知尺寸的岩质天体，仍选取确定的定位目标并标注「尺寸未知」，与「无岩质天体」区分。展示保留真实的岩质天体数、1× 数量和最大值并列情况，不把多个 1× 隐去。历史非半档尺寸显示实际倍率，不改写数据。

"Largest rocky body" includes rocky primary planets and rocky moons, compared by actual radius rounded to three decimals, and shows the multiple relative to the standard radius of that category. A known size takes precedence over an unknown size. If there are only rocky bodies of unknown size, a definite locate target is still chosen and marked "Size unknown", which is distinguished from "No rocky bodies". The display keeps the real count of rocky bodies, the count of 1x bodies and the ties for the maximum, and does not hide multiple 1x bodies. Historical sizes that are not half steps show the actual multiple without rewriting data.

出生系优先取包含出生天体的系统，其次匹配快照记录的有效出生恒星 ID。两者都找不到时不把列表首个系统当成出生系，出生系亮点为空，主行星范围统计全部系统。已知出生系则从范围中排除该系统。主行星数包含无母体的岩质天体与巨星，不计卫星；无外围系统时明确说明。银河最大岩质天体及最多直接卫星的母体并列时，依次优先出生系、较低恒星 ID、较低天体 ID；出生系最大岩质天体并列时优先较低天体 ID。外围主行星数上限并列时选较低恒星 ID。没有直接卫星时不显示虚假的母体目标。

The birth system is preferably the system that contains the birth body, then the one matching the valid birth star ID recorded in the snapshot. If neither is found, the first system in the list is not taken as the birth system, the birth-system highlight is empty and the primary planet range covers all systems. When the birth system is known, it is excluded from the range. The primary planet count includes rocky bodies and giants without a parent and does not count moons; when there are no outer systems this is stated clearly. When the largest rocky body of the galaxy or the parent with the most direct moons is tied, the order of preference is birth system, lower star ID, lower body ID; when the largest rocky body of the birth system is tied, the lower body ID wins. When the upper bound of outer primary planet counts is tied, the lower star ID is chosen. When there are no direct moons, no false parent target is shown.

定位沿用本次预览的系统编号和天体标识，有天体目标就标出天体行，只有星系目标则标出该系统。界面只有在数据支持时才描述资源、航程或适建性。比如可以说“本系最大岩质卫星为 3×”，仅凭半径不能判定它最适合建厂。此处的 3× 为文案例句。

Locating reuses the system numbers and body identifiers of the current preview: with a body target the body row is marked, and with only a system target that system is marked. The interface describes resources, travel range or buildability only when the data supports it. For example, it can say "the largest rocky moon in this system is 3x", but radius alone cannot show that it is the best place for a factory. The 3x here is a sample sentence.

### 3.2 游戏内行星详情尺寸标记 / 3.2 In-Game Planet Detail Size Badge

`UIPlanetDetail` 在行星名称后紧接一个 DSP 风格、不可编辑的胶囊尺寸标记，显示 1×–5× 倍率。根据名称实际占宽定位，自动将徽标限制在 `menuButton` 前，避免与菜单或名称重叠。`nameInput` 进入编辑时自动隐藏标记，结束编辑后按当前行星和名称恢复。标记独立于名称控件，不写入 `nameInput` 或 `overrideName`，也不参与名称保存。

`UIPlanetDetail` places a DSP-style, non-editable capsule size badge right after the planet name, showing the 1x-5x multiple. It is positioned by the actual width of the name and automatically limited to stay before `menuButton`, avoiding overlap with the menu or the name. When `nameInput` enters editing the badge is hidden, and after editing it is restored for the current planet and name. The badge is independent of the name controls and is not written to `nameInput` or `overrideName`, nor does it take part in saving the name.

标记按 `1×`、`1.5×–3.5×`、`4×–5×` 三档着色，分别采用中性蓝灰、青色和淡紫蓝。悬停提示显示天体类别和实际有效半径，名称被徽章挤短时还会显示全名。倍率和半径取当前行星的数据。

The badge is colored in three tiers, `1×`, `1.5×–3.5×` and `4×–5×`, using neutral blue-gray, cyan and light violet-blue respectively. The hover tooltip shows the body category and the actual effective radius, and also shows the full name when the badge has shortened the name. The multiple and radius are taken from the current planet.

简单模式先给出当前种子的亮点，尺寸分布可按需展开。亮点按星系和轨道描述目标，最大半径有并列时可以逐颗查看。星系详情按主行星和直属卫星排表，并标明 AU 的参照物。大师轨道图默认按恒星轨迹定标，玩家可以切到全局范围查看临界轨道、戴森范围和最内行星轨道。

Simple mode first gives the highlights of the current seed, and the size distribution can be expanded on demand. A highlight describes its target by system and orbit, and when the largest radius is tied the tied bodies can be viewed one by one. The system detail lists primary planets and their direct moons in a table and states the reference body for AU. The Master orbit diagram scales by the star trajectories by default, and the player can switch to the global range to see the critical orbit, the Dyson range and the innermost planet orbit.

覆盖自定义预设或载入整份配置前须确认。输入无效或预览正在更新时保留最近有效的结果，以状态文字标识并禁用开局。有效设置通过「开始新游戏」交给 DSP 原生目标选择。

Confirmation is required before overwriting a custom preset or loading a whole profile. When the input is invalid or the preview is updating, the most recent valid result is kept, marked by status text, and starting is disabled. Valid settings are handed to the native DSP target selection through "Start new game".

## 四、实现约束与代码入口 / 4. Implementation Constraints and Code Entry Points

- [设置面板](../../src/UI/GalaxySetupPanel.cs)仍负责入口、草稿、模式、预览视图和开始。保留 `Start` 对 `TryGetStart` 返回的冻结设置及旧配置选择的核验。视图切换、筛选和定位只改变查看位置，不修改生成设置。
  The [setup panel](../../src/UI/GalaxySetupPanel.cs) remains responsible for the entry, the draft, the mode, the preview view and starting. Keep the verification of the frozen settings returned by `TryGetStart` in `Start` and of the old profile selection. View switching, filtering and locating only change the viewing position and do not modify the generation settings.
- [预览模型](../../src/Preview/GalaxyPreview.cs)提供系统、天体 ID、母体 ID、出生标记、实际半径、尺寸倍率与直接卫星数。`GalaxyPreview.FromSnapshot` 每次只构造一次不可变的 [亮点汇总](../../src/Preview/PreviewHighlights.cs)。切页、悬停和重绘均不重新汇总或生成银河。重试与快速换种沿用[现有请求管理](../../src/Preview/PreviewRequests.cs)，不允许旧结果重新授权开始。
  The [preview model](../../src/Preview/GalaxyPreview.cs) provides systems, body IDs, parent IDs, birth markers, actual radius, size multiple and direct moon counts. `GalaxyPreview.FromSnapshot` builds one immutable [highlight summary](../../src/Preview/PreviewHighlights.cs) per call. Page switching, hovering and redrawing never re-aggregate or regenerate the galaxy. Retries and fast seed changes keep using the [existing request management](../../src/Preview/PreviewRequests.cs), and a stale result must not authorize starting again.
- 预设识别通过 [GenerationPresets.Match](../../src/Configuration/GenerationPresets.cs) 比较 `Apply` 产生的布局结构（含生成戳），不按显示名、上一次点击的卡片、种子、恒星数或天体物理开关推断。虚拟锚点与大师模式不匹配简单预设。识别不修改草稿、预设或配置文件。
  Preset recognition goes through [GenerationPresets.Match](../../src/Configuration/GenerationPresets.cs), which compares the layout structure produced by `Apply` (including the generation stamp) and does not infer from the display name, the last clicked card, the seed, the star count or the astrophysics toggle. The virtual anchor and Master mode do not match a Simple preset. Recognition does not modify the draft, presets or profile files.
- [实验开局](../../src/UI/GalaxySetupPanel.VirtualAnchor.cs)和[大师模式](../../src/UI/GalaxySetupPanel.Master.cs)保留其各自的生成和校验语义。扩展自然布局的出生行星固定 1×；具体数量规则须注明作用于出生系、外围或全银河，按模式说明。
  The [experimental start](../../src/UI/GalaxySetupPanel.VirtualAnchor.cs) and [Master mode](../../src/UI/GalaxySetupPanel.Master.cs) keep their own generation and validation semantics. In the extended natural layout the birth planet is fixed at 1x; a concrete count rule must state whether it applies to the birth system, the outer systems or the whole galaxy, as described per mode.
- 游戏内尺寸标记与现有 [行星详情呈现](../../src/GameIntegration/PlanetPresentationPatches.cs) 共存，不改动原版重命名、菜单、轨道行和存档流程。运行时复用原版界面资源，不把游戏资源打包进 Mod。
  The in-game size badge coexists with the existing [planet detail presentation](../../src/GameIntegration/PlanetPresentationPatches.cs) and does not change vanilla renaming, the menu, the orbit rows or the save flow. It reuses vanilla interface resources at runtime and does not bundle game resources into the mod.
- Phase 1 仅交付需求、亮点数据、预设匹配和离线测试，不修改 `src/UI/*` 或接入行星详情。Mod 目标为 `netstandard2.1`，离线套件目标为 `net10.0`，均用 C# 9。Phase 1 新类型不依赖 `UnityEngine.UI`。保留现有 API、生成契约、存档格式和配置往返，隔离游戏副本仅作离线编译与验证的引用来源。
  Phase 1 delivers only the requirements, highlight data, preset matching and offline tests, and does not modify `src/UI/*` or hook into the planet detail. The mod targets `netstandard2.1` and the offline suite targets `net10.0`, both with C# 9. New Phase 1 types do not depend on `UnityEngine.UI`. Keep the existing APIs, generation contract, save format and profile round trips; the isolated game copy serves only as the reference source for offline compilation and validation.

## 五、无需招募玩家的验收 / 5. Acceptance Without Recruiting Players

先用 1.0.0 记录下表任务的操作路径，再用同一环境与种子重复。计数从指定起点开始，点击按钮、切标签、翻页各算一次，等待计算单列。时间只作同机参考。测试由开发者或代理在独立 DSP Player、临时配置与测试档中完成；这些结果可证明路径可用和数据一致，真实玩家的偏好仍需后续反馈。

First record the operation paths of the tasks in the table below with 1.0.0, then repeat them in the same environment and with the same seed. Counting starts from the specified starting point; each button click, tab switch and page turn counts once, and waiting for computation is listed separately. Time is only a same-machine reference. The tests are done by the developer or an agent in an isolated DSP Player with temporary profiles and test saves; these results prove that the paths work and the data is consistent, while real players' preferences still need later feedback.

| 场景 | 方法和证据 | 通过条件 |
|---|---|---|
| 第一次找大岩星 | 全新配置，从原版星图开始，录屏或逐步截图 | 最多两次操作看到「大型世界」当前种子的出生系结果（打开面板、选预设），再一次定位；无需逐系翻页 |
| 卫星丰富／没有合适目标 | 用固定夹具覆盖并列、零卫星、仅 1×、尺寸未知、无岩质、无出生系、无外围系统，以及不同的出生和外围结果 | 展示值、母体、范围、并列选择与独立枚举一致。空结果与尺寸未知能区分 |
| 四个预设的单次定位 | 在总览和详情间切换，点击四个扩展预设的定位按钮并返回；随后手动换星系、切预设、换种子 | 每次定位只用一次操作，目标可见且标明「★ 目标」，无需重新生成；返回保留预设与种子，手动变更清除旧标记 |
| 连续改动与错误恢复 | A → B → C 连续换种并交错返回结果；输入非法值、关闭、修正后重试 | 只有 C 可显示为当前结果；过期失败与成功不能恢复旧亮点，等待、输入无效或关闭后不能开局，修正后可继续 |
| 预览到实机 | 固定设置记录亮点，开始新档后在星图／运行时快照核对，再保存、退出、冷载 | 种子、系统与天体标识、实际尺寸和母体卫星数与预览相符；冷载可继续 |
| 高级功能回归 | 覆盖原版等价、专家、大师、流浪和旧用户配置；导入匹配及不匹配的配置后预览并退出 | 原有入口可达，模式语义和设置往返一致；未匹配时不高亮任一预设，启用流浪开局前可读到警告，仅浏览不改写配置文件 |
| 可读性与响应 | 简中／英文各检查 1280×800、1080p 和 4K，切换银河总览、详情与筛选；同机同种子记录预览耗时与请求次数 | 两栏、星系列表、天体表和多星轨道图可读，主要文字与操作不重叠；切换详情不生成新银河；输入时能继续编辑 |
| 游戏内尺寸标记 | 在行星详情检查三个尺寸色档、短名／长名、进入／退出重命名、切换行星及悬停；核对保存前后 `overrideName` | 胶囊紧随名称且不会盖住菜单，编辑时隐藏，提示的类别和有效半径正确，原名不含徽标文本，重命名和冷载沿用原流程 |
| 发布页复现 | 用同一候选版、全新配置、发布页标示的设置重新生成 | 入口图与亮点图均来自该候选版，示例数值可复现 |

| Scenario | Method and evidence | Pass criteria |
|---|---|---|
| First time finding a large rocky planet | Fresh profile, start from the vanilla starmap, screen recording or step-by-step screenshots | At most two actions to see the birth-system result of "Large worlds" for the current seed (open the panel, choose the preset), then one more to locate; no system-by-system paging |
| Moon-rich / no suitable target | Fixed fixtures covering ties, zero moons, only 1x, unknown size, no rocky body, no birth system, no outer systems, and different birth and outer results | Displayed values, parent, range and tie selection agree with an independent enumeration. An empty result and an unknown size can be told apart |
| One-shot locate for the four presets | Switch between overview and detail, click the locate button of the four extended presets and go back; then manually change the system, switch the preset and change the seed | Each locate takes one action, the target is visible and marked "★ Target" with no regeneration; going back keeps the preset and seed, and a manual change clears the old marker |
| Consecutive changes and error recovery | A -> B -> C consecutive seed changes with interleaved results; enter an invalid value, close, correct and retry | Only C can be shown as the current result; stale failures and successes cannot restore an old highlight, starting is impossible while waiting, with invalid input or after closing, and can continue after correction |
| Preview to in-game | Record the highlights for fixed settings, start a new save and check against the starmap / runtime snapshot, then save, quit and cold load | Seed, system and body identifiers, actual sizes and parent moon counts match the preview; the cold load can continue |
| Advanced feature regression | Cover Vanilla equivalent, Expert, Master, Rogue start and old user profiles; import matching and non-matching profiles, then preview and quit | Original entries are reachable and mode semantics and settings round trips are consistent; with no match no preset is highlighted, the warning is readable before enabling Rogue start, and just browsing does not rewrite profile files |
| Readability and responsiveness | Check Simplified Chinese / English at 1280x800, 1080p and 4K, switching Galaxy overview, detail and filters; record preview time and request counts for the same seed on the same machine | The two panes, system list, body table and multi-star orbit diagram are readable, and main text and actions do not overlap; switching detail generates no new galaxy; editing continues while typing |
| In-game size badge | In planet detail, check the three size color tiers, short and long names, entering and leaving rename, switching planets and hovering; compare `overrideName` before and after saving | The capsule follows the name and does not cover the menu, is hidden while editing, the tooltip category and effective radius are correct, the original name contains no badge text, and renaming and cold load follow the original flow |
| Release page reproduction | Regenerate with the same candidate build, a fresh profile and the settings shown on the release page | Both the entry image and the highlight image come from that candidate build, and the example values are reproducible |

每次实测记录构建、种子、设置、操作次数、结果与截图或日志位置。离线断言、Player 实测、视觉复核分别登记。Phase 1 只运行亮点、匹配、请求时序和既有离线回归。表中的 UI 路径、操作次数、视觉、预览到实机与冷载均需后续隔离 Player 验收，不能用离线结果替代。

Each real run records the build, seed, settings, number of actions, result and the location of screenshots or logs. Offline assertions, Player runs and visual review are registered separately. Phase 1 runs only the highlights, matching, request ordering and the existing offline regression. The UI paths, action counts, visuals, preview-to-in-game and cold loads in the table all need later isolated Player acceptance and cannot be replaced by offline results.

## 六、交付顺序 / 6. Delivery Order

1. **Phase 1 · 需求与离线底座**。锁定本文的布局、操作和验收条件。实现预览聚合和预设匹配，以固定快照和 A → B → C 交错请求验证数据及状态，不改动界面。
   **Phase 1: requirements and offline foundation.** Lock the layout, operations and acceptance criteria of this document. Implement preview aggregation and preset matching, and verify the data and states with fixed snapshots and A -> B -> C interleaved requests, without changing the interface.
2. **交互落地与基线对照**。按定案覆盖默认页、成功预览和失败恢复。记录 1.0.0 对照操作，用真实种子走通“大岩星”与“多卫星”两条路径，再完成全部 U1–U5 交互及游戏内尺寸标记。
   **Interaction rollout and baseline comparison.** Cover the default page, successful preview and failure recovery as finalized. Record the 1.0.0 baseline operations, walk through the "large rocky planet" and "many moons" paths with real seeds, then complete all U1-U5 interactions and the in-game size badge.
3. **隔离 Player 验收**。按矩阵复核完整开局、高级入口、旧配置、名称编辑和冷载。记录简中／英文及不同分辨率的视觉结果。
   **Isolated Player acceptance.** Re-check the full start, the advanced entries, old profiles, name editing and cold load against the matrix. Record the visual results for Simplified Chinese / English and different resolutions.
4. **发布准备**。在实测通过的候选上制作 U6 图示，连同验收记录评审后决定版本与发布。下载量、点赞数和外部试玩人数均不作为本轮放行条件。
   **Release preparation.** Produce the U6 illustrations on a candidate that passed real runs, and decide the version and release after reviewing them with the acceptance records. Download counts, likes and the number of outside testers are not release criteria for this round.
