using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.UI
{
    internal sealed partial class GalaxySetupPanel
    {
        private void RenderVirtualAnchorSettings(Transform content)
        {
            RectTransform warning = _controls.Card(content, "Rogue start", accentColor: DspTheme.AmberBorder,
                paddingH: 9, paddingV: 7, spacing: 6);
            Paragraph(warning, _draft.VirtualAnchor
                ? L("Rogue start active", "流浪开局已启用")
                : L("Before enabling Rogue start", "启用流浪开局前须知"), DspTheme.Amber);
            Paragraph(warning, VirtualAnchorDescription(), DspTheme.Amber);
            Paragraph(warning, L(
                "Simple mode and stock body layouts only. The system count includes the anchor. Turn this off to use expanded presets, Expert or Master.",
                "仅支持简单模式和原版天体布局。星系数量包含虚拟锚点。关闭后可使用扩展预设、专家或大师模式。"));
            Paragraph(warning, VirtualAnchorProfileNotice());
            _controls.ToggleRow(warning, L("Rogue start (experimental)", "流浪系统开局（实验）"),
                null, _draft.VirtualAnchor, _draft.Mode == GenerationMode.Simple,
                () => SetVirtualAnchor(!_draft.VirtualAnchor));
        }

        private void SetVirtualAnchor(bool enabled)
        {
            if (_draft.Mode != GenerationMode.Simple || _draft.VirtualAnchor == enabled) return;
            _draft.VirtualAnchor = enabled;
            ClampStars();
            ClearConfirmation();
            _nav.Reset();
            SchedulePreview();
            RenderTab();
        }

        private string VirtualAnchorDescription() => L(
            "A stationary virtual anchor replaces the starting star and retains planet ownership, navigation and saves. It provides no sunlight, solar power or Dyson systems. Dark Fog follows the vanilla setting.",
            "静止虚拟锚点代替出生恒星，保留行星归属、导航和存档。锚点无日照、太阳能和戴森系统，黑雾沿用原版设置。");

        private string VirtualAnchorProfileNotice() => L(
            "Rogue start is an explicit choice for this new world and is not stored in user profiles. Turn it off to save or export. Opening or importing a standard profile turns it off.",
            "流浪开局需为本次新世界明确选择，暂不写入用户配置。关闭后才可保存或导出；打开或导入标准配置会关闭此选项。");

        private void RenderVirtualAnchorPreview(Transform content)
        {
            Paragraph(content, VirtualAnchorDescription(), SetupControls.Warning);
        }
    }
}
