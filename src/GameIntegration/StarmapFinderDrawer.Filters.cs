using System;
using TitanWorlds.Models;
using TitanWorlds.UI;
using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.GameIntegration
{
    internal sealed partial class StarmapFinderDrawer
    {
        private sealed class FilterControl
        {
            internal int Index;
            internal Button Button;
            internal Text Caption;
            internal string ZhTitle, EnTitle;
            internal string[] ZhChoices, EnChoices;
            internal Action<int> Apply;

            internal void ShowChoice()
            {
                Caption.text = L(ZhTitle + "  ·  " + ZhChoices[Index], EnTitle + "  ·  " + EnChoices[Index]);
                Highlight(Button, Index != 0);
            }
        }

        private void BuildFilters()
        {
            AddFilter("Kind", "类别", "Kind",
                "全部|岩星|岩质主星|卫星|气巨星|冰巨星|多星系",
                "All|Rocky|Rocky primary|Moon|Gas giant|Ice giant|Multi-star",
                i => query.Kind = (StarmapBodyKindFilter)i);
            int?[] sizes = { null, 3, 4, 6, 8, 10 };
            AddFilter("Size", "尺寸 ≥", "Size ≥",
                "不限|1.5×|2×|3×|4×|5×", "Any|1.5×|2×|3×|4×|5×", i => query.MinSizeHalfSteps = sizes[i]);
            AddFilter("Surface", "地表液体", "Surface",
                "不限|水|硫酸|熔岩|冰|无水", "Any|Water|Sulfuric acid|Lava|Ice|Dry",
                i => query.Water = (StarmapWaterFilter)i);
            AddFilter("Singularity", "特殊属性", "Singularity",
                "不限|1:1 潮汐|任意潮汐|横躺|逆向", "Any|1:1 tidal lock|Any tidal lock|Horizontal|Retrograde",
                i =>
                {
                    query.AnyTidalLocked = i == 2;
                    query.RequiredSingularity = i switch
                    {
                        1 => StarmapSingularityFlags.TidalLocked1To1,
                        3 => StarmapSingularityFlags.LaySide,
                        4 => StarmapSingularityFlags.ClockwiseRotate,
                        _ => StarmapSingularityFlags.None
                    };
                });
            int?[] moons = { null, 2, 3, 4, 6 };
            AddFilter("Moons", "卫星 ≥", "Moons ≥", "不限|2|3|4|6", "Any|2|3|4|6",
                i => query.MinDirectMoons = moons[i]);
            AddFilter("Star", "恒星特征", "Star",
                "不限|多星 2+|多星 3+|四星|黑洞|中子星|白矮星|蓝巨星|红巨星|O型星",
                "Any|2+ stars|3+ stars|4 stars|Black hole|Neutron star|White dwarf|Blue giant|Red giant|O-type",
                i =>
                {
                    query.MinStarMembers = i >= 1 && i <= 3 ? i + 1 : (int?)null;
                    query.RequiredStarFeature = i switch
                    {
                        4 => StarmapStarFeatureFlags.BlackHole,
                        5 => StarmapStarFeatureFlags.NeutronStar,
                        6 => StarmapStarFeatureFlags.WhiteDwarf,
                        7 => StarmapStarFeatureFlags.BlueGiant,
                        8 => StarmapStarFeatureFlags.RedGiant,
                        9 => StarmapStarFeatureFlags.OType,
                        _ => StarmapStarFeatureFlags.None
                    };
                });
            EVeinType[] veins = { EVeinType.None, EVeinType.Mag, EVeinType.Grat, EVeinType.Fractal,
                EVeinType.Diamond, EVeinType.Bamboo, EVeinType.Fireice, EVeinType.Crysrub, EVeinType.Oil };
            AddFilter("Resource", "已观测资源", "Resource",
                "不限|单极磁石|光栅石|分形硅|金伯利|刺笋|可燃冰|有机晶体|原油|重氢(巨星)|可燃冰(巨星)",
                "Any|Unipolar magnet|Optical grating|Fractal silicon|Kimberlite|Spiniform|Fire ice|Organic crystal|Crude oil|Deuterium (giant)|Fire ice (giant)",
                i =>
                {
                    query.RequiredVeinType = i > 0 && i < veins.Length ? (int)veins[i] : (int?)null;
                    query.RequiredGasMask = i == 9 ? StarmapFinderEngine.GasItemBit(1121) :
                        i == 10 ? StarmapFinderEngine.GasItemBit(1011) : 0u;
                });
            AddFilter("Sort", "排序", "Sort",
                "尺寸 ↓|距离 ↑|卫星 ↓|光度 ↓|名称 ↑", "Size ↓|Distance ↑|Moons ↓|Luminosity ↓|Name ↑",
                i => query.Sort = (StarmapSortMode)i);
        }

        private void AddFilter(string name, string zhTitle, string enTitle, string zhChoices, string enChoices,
            Action<int> apply)
        {
            var filter = new FilterControl
            {
                ZhTitle = zhTitle, EnTitle = enTitle, ZhChoices = zhChoices.Split('|'),
                EnChoices = enChoices.Split('|'), Apply = apply
            };
            filter.Button = Button(filterGrid, name, "", "", () =>
            {
                filter.Index = (filter.Index + 1) % filter.ZhChoices.Length;
                filter.Apply(filter.Index);
                filter.ShowChoice();
                RefreshQuery(true);
            });
            int column = filters.Count % 2;
            Top((RectTransform)filter.Button.transform, column * 0.5f, (column + 1) * 0.5f,
                column * 3, (1 - column) * 3, filters.Count / 2 * 29, 25);
            filter.Caption = filter.Button.GetComponentInChildren<Text>(true);
            filter.Caption.alignment = TextAnchor.MiddleLeft;
            SetupControls.Fill(filter.Caption.rectTransform, 9, 1, 4, 1);
            filter.ShowChoice();
            filters.Add(filter);
        }

        private void ResetFilters()
        {
            page.ResetQuery();
            Search.SetTextWithoutNotify("");
            foreach (FilterControl filter in filters)
            {
                filter.Index = 0;
                filter.ShowChoice();
            }
            RefreshQuery(true);
        }
    }
}
