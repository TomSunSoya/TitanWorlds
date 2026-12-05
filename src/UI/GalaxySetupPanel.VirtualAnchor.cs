using TitanWorlds.Models;
using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    internal sealed partial class GalaxySetupPanel
    {
        private void RenderVirtualAnchorSettings(Transform content)
        {
            Heading(content, L("Starting system", "出生系统"));
            RectTransform choices = SetupControls.Row(content);
            Button standard = _controls.Button(choices, L("Standard galaxy", "标准星系"), () => SetVirtualAnchor(false));
            Button rogue = _controls.Button(choices, L("Rogue start (experimental)", "流浪系统开局（实验）"), () => SetVirtualAnchor(true));
            SetupControls.Choice(standard, !_draft.VirtualAnchor);
            SetupControls.Choice(rogue, _draft.VirtualAnchor);
            if (!_draft.VirtualAnchor) return;
            Paragraph(content, VirtualAnchorDescription(), SetupControls.Warning);
            Paragraph(content, L("Simple mode and vanilla body layouts only. Turn off Rogue start to use expanded presets, Expert or Master.",
                "当前仅支持简单模式和原版天体布局。关闭流浪系统开局后，才可使用扩展预设、专家或大师模式。"));
            Paragraph(content, L("The requested system count includes one virtual anchor; the other systems have visible stars. Existing saves are unchanged.",
                "请求的系统总数包含一个虚拟锚点，其余系统保留可见恒星。当前存档不会改变。"));
        }

        private void SetVirtualAnchor(bool enabled)
        {
            _draft.VirtualAnchor = enabled;
            ClearConfirmation();
            _systemIndex = 0;
            SchedulePreview();
            RenderTab();
        }

        private string VirtualAnchorDescription() => L(
            "A stationary virtual anchor retains planet ownership, navigation and saves. The game's Dark Fog setting controls combat, and the anchor remains without sunlight, solar power or Dyson systems.",
            "静止虚拟锚点保留行星归属、导航和存档。是否启用黑雾由原版设置决定。锚点无日照、太阳能和戴森系统。");

        private string VirtualAnchorProfileNotice() => L(
            "Rogue start is an explicit choice for this new world and is not stored in user profiles. Turn it off to save or export. Opening or importing a standard profile turns it off.",
            "流浪开局需为本次新世界明确选择，暂不写入用户配置。关闭后才可保存或导出；打开或导入标准配置会关闭此选项。");

        private void RenderVirtualAnchorPreview(Transform content)
        {
            Paragraph(content, VirtualAnchorDescription(), SetupControls.Warning);
            Paragraph(content, L("The first system uses a virtual anchor, not a physical star. Planet and moon IDs below remain the actual navigation and save identifiers.",
                "第一个系统使用虚拟锚点，并非实体恒星。下方行星与卫星编号仍是实际导航和存档标识。"));
        }
    }
}
