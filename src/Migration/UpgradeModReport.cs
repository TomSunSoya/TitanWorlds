using System;
using System.Collections.Generic;
using System.Linq;
using TitanWorlds.Plugin;

namespace TitanWorlds.Migration
{
    // Descriptions only. No third-party identifier grants permission to import.
    internal static class UpgradeModReport
    {
        internal static string[] Blockers(IEnumerable<string> plugins) =>
            plugins.Where(id => id != TitanWorldsPlugin.Guid).OrderBy(id => id, StringComparer.Ordinal).ToArray();

        internal static string Reason(string id, bool zh)
        {
            string L(string en, string cn) => zh ? cn : en;
            switch (id)
            {
                case "crecheng.DSPModSave":
                    return L("DSPModSave · The reader copies supported records without running the save plugin.",
                        "DSPModSave · 可携带已验证的伴随记录，迁移时请勿加载保存插件。");
                case "org.soardev.uxassist":
                    return L("UXAssist · The v2 data record can travel with the copy. Live patches are not supported.",
                        "UXAssist · 可携带 v2 数据，迁移期间不支持同时启用其游戏补丁。");
                case "org.soardev.cheatenabler":
                    return L("CheatEnabler · Changes game logic. Isolated import has not been verified with it.",
                        "CheatEnabler · 会改变游戏逻辑，尚未验证同时迁移。");
                case "net.titanworlds.plugin.nebula":
                case "dsp.common-tools.common-api-nebula-compat":
                    return L("Nebula · Upgraded copies are single-player only.", "Nebula · 升级副本仅支持单机。");
                case "dsp.common-api.CommonAPI":
                case "me.xiaoye97.plugin.Dyson.LDBTool":
                    return (id == "dsp.common-api.CommonAPI" ? "CommonAPI" : "LDBTool") +
                        L(" · Check data dependencies before using a separate profile.", " · 请先核对存档是否依赖额外游戏数据。");
                default:
                    string label = !string.IsNullOrEmpty(id) && id.Length <= 80 && id.All(c =>
                        char.IsLetterOrDigit(c) || c == '.' || c == '_' || c == '-') ? id : L("Unknown plugin", "未知插件");
                    return label + L(" · No verified migration support.", " · 未验证迁移兼容性。");
            }
        }
    }
}
