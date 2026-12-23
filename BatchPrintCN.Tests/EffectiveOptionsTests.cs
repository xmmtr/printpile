// This file is part of PrintPile (https://printpile.cn).
//
// Copyright (C) 2026 the PrintPile developers
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.
using System;
using System.Drawing.Printing;
using BatchPrintCN;
using Xunit;

namespace BatchPrintCN.Tests
{
    /// <summary>
    /// EffectiveOptions / PerFileOverride（F5 逐文件参数覆盖）单元测试。
    /// 覆盖口径（与 EffectiveOptions.cs 注释逐条对应）：
    /// · 零覆盖（null 或全空）返回全局实例本身（引用相同）——A/B 对照断言依赖这一点；
    /// · 有覆盖时走 Clone，改结果不回写全局；
    /// · Copies 的 &lt;1 兜底、RangeText 的空白兜底、PaperSourceOverride 的空串=跟随全局（B-3）。
    /// </summary>
    public sealed class EffectiveOptionsTests
    {
        // ===== Resolve：引用语义 =====

        [Fact]
        public void Resolve_NullOverride_ReturnsGlobalInstanceItself()
        {
            var global = new PrintOptions();
            Assert.Same(global, EffectiveOptions.Resolve(global, null));
        }

        [Fact]
        public void Resolve_EmptyOverride_ReturnsGlobalInstanceItself()
        {
            var global = new PrintOptions();
            var ov = new PerFileOverride();   // 全字段默认（全 null/空）
            Assert.False(ov.HasAny);
            Assert.Same(global, EffectiveOptions.Resolve(global, ov));
        }

        [Fact]
        public void Resolve_WhitespaceOnlyRangeAndEmptySource_DoNotCountAsOverride()
        {
            // B-3 / 空白口径：PageRange="  "、PaperSourceOverride="" 都不算改过任何一项
            var ov = new PerFileOverride { PageRange = "   ", PaperSourceOverride = "" };
            Assert.False(ov.HasAny);
        }

        [Fact]
        public void Resolve_NullGlobal_FallsBackToDefaults()
        {
            var e = EffectiveOptions.Resolve(null, new PerFileOverride { Duplex = DuplexMode.LongEdge });
            Assert.Equal(DuplexMode.LongEdge, e.Duplex);
            // 全局兜底默认值与 PrintOptions 字段初始化一致
            Assert.Equal(PaperKind.A4, e.Paper);
            Assert.Equal("A4", e.PaperDisplayName);
        }

        [Fact]
        public void Resolve_WithAnyOverride_ClonesNotMutatesGlobal()
        {
            var global = new PrintOptions();
            var e = EffectiveOptions.Resolve(global, new PerFileOverride { Duplex = DuplexMode.ShortEdge });
            Assert.NotSame(global, e);
            Assert.Equal(DuplexMode.ShortEdge, e.Duplex);
            Assert.Equal(DuplexMode.Simplex, global.Duplex);   // 全局不被改
        }

        // ===== Resolve：逐字段生效规则 =====

        [Theory]
        [InlineData(DuplexMode.Simplex)]
        [InlineData(DuplexMode.LongEdge)]
        [InlineData(DuplexMode.ShortEdge)]
        public void Resolve_Duplex_Overrides(DuplexMode mode)
        {
            var e = EffectiveOptions.Resolve(new PrintOptions(), new PerFileOverride { Duplex = mode });
            Assert.Equal(mode, e.Duplex);
        }

        [Fact]
        public void Resolve_Paper_WithDisplayName_UsesDisplayName()
        {
            var e = EffectiveOptions.Resolve(new PrintOptions(),
                new PerFileOverride { Paper = PaperKind.A3, PaperDisplayName = "A3 纵向专用" });
            Assert.Equal(PaperKind.A3, e.Paper);
            Assert.Equal("A3 纵向专用", e.PaperDisplayName);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void Resolve_Paper_WithoutUsableDisplayName_FallsBackToEnumName(string displayName)
        {
            var e = EffectiveOptions.Resolve(new PrintOptions(),
                new PerFileOverride { Paper = PaperKind.Letter, PaperDisplayName = displayName });
            Assert.Equal(PaperKind.Letter, e.Paper);
            Assert.Equal("Letter", e.PaperDisplayName);
        }

        [Theory]
        [InlineData(ScaleMode.FitPage, true)]
        [InlineData(ScaleMode.None, false)]
        [InlineData(ScaleMode.ShrinkOnly, false)]
        [InlineData(ScaleMode.Custom, false)]
        public void Resolve_Scale_SyncsFitToPageWithFitPageOnly(ScaleMode mode, bool expectedFit)
        {
            // 与全局弹窗同一口径：FitToPage 只在 Scale==FitPage 时为真
            var e = EffectiveOptions.Resolve(new PrintOptions(), new PerFileOverride { Scale = mode });
            Assert.Equal(mode, e.Scale);
            Assert.Equal(expectedFit, e.FitToPage);
        }

        [Fact]
        public void Resolve_ScaleOnly_DoesNotTouchScalePercent()
        {
            var global = new PrintOptions { ScalePercent = 87 };
            var e = EffectiveOptions.Resolve(global, new PerFileOverride { Scale = ScaleMode.None });
            Assert.Equal(87, e.ScalePercent);   // Scale 覆盖不连带改百分比
        }

        [Theory]
        [InlineData(1)]
        [InlineData(4)]
        [InlineData(int.MaxValue)]
        public void Resolve_ScalarFields_Override(int pagesPerSheet)
        {
            var e = EffectiveOptions.Resolve(new PrintOptions(),
                new PerFileOverride { PagesPerSheet = pagesPerSheet, Booklet = true, PageParity = PageParityMode.Odd });
            Assert.Equal(pagesPerSheet, e.PagesPerSheet);
            Assert.True(e.Booklet);
            Assert.Equal(PageParityMode.Odd, e.PageParity);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void Resolve_PaperSource_EmptyOrNull_FollowsGlobal(string source)
        {
            var global = new PrintOptions { PaperSourceName = "上层纸盒" };
            var e = EffectiveOptions.Resolve(global, new PerFileOverride { PaperSourceOverride = source });
            Assert.Equal("上层纸盒", e.PaperSourceName);   // 空串不覆盖（B-3：显式自动档已废）
        }

        [Fact]
        public void Resolve_PaperSource_NonEmpty_Overrides()
        {
            var global = new PrintOptions { PaperSourceName = "上层纸盒" };
            var e = EffectiveOptions.Resolve(global, new PerFileOverride { PaperSourceOverride = "手动进纸" });
            Assert.Equal("手动进纸", e.PaperSourceName);
        }

        // ===== HasAny / CustomFields =====

        [Fact]
        public void HasAny_EachSingleField_Covered()
        {
            Assert.True(new PerFileOverride { Duplex = DuplexMode.Simplex }.HasAny);
            Assert.True(new PerFileOverride { Color = ColorMode.BlackWhite }.HasAny);
            Assert.True(new PerFileOverride { Paper = PaperKind.A5 }.HasAny);
            Assert.True(new PerFileOverride { Orientation = OrientationMode.Landscape }.HasAny);
            Assert.True(new PerFileOverride { Scale = ScaleMode.None }.HasAny);
            Assert.True(new PerFileOverride { ScalePercent = 50 }.HasAny);
            Assert.True(new PerFileOverride { PagesPerSheet = 2 }.HasAny);
            Assert.True(new PerFileOverride { Booklet = false }.HasAny);   // 显式 false 也算改过
            Assert.True(new PerFileOverride { PageParity = PageParityMode.All }.HasAny);
            Assert.True(new PerFileOverride { PaperSourceOverride = "任意" }.HasAny);
            Assert.True(new PerFileOverride { Copies = 1 }.HasAny);
            Assert.True(new PerFileOverride { PageRange = "1-3" }.HasAny);
        }

        [Fact]
        public void CustomFields_ReportsOnlyTouchedFieldsInUiOrder()
        {
            var ov = new PerFileOverride { Duplex = DuplexMode.Simplex, Copies = 2, PageRange = "2-" };
            var fields = ov.CustomFields(key => key);   // 本地化函数直通键名，便于断言
            Assert.Equal(new[] { "s.PsDuplex", "s.ColCopies", "s.ColRange" }, fields);
        }

        // ===== Copies / RangeText：行兜底规则 =====

        [Theory]
        [InlineData(null, 3, 3)]        // 无覆盖 → 行值
        [InlineData(0, 3, 3)]           // 0 → 无效，兜行值
        [InlineData(-5, 3, 3)]          // 负数 → 无效，兜行值
        [InlineData(7, 3, 7)]           // 正常覆盖
        [InlineData(1, 99, 1)]          // 最小合法值
        public void Copies_OverrideGuardedByAtLeastOne(int? overrideValue, int columnValue, int expected)
        {
            var ov = overrideValue.HasValue ? new PerFileOverride { Copies = overrideValue } : null;
            Assert.Equal(expected, EffectiveOptions.Copies(ov, columnValue));
        }

        [Theory]
        [InlineData(null, "1-5", "1-5")]
        [InlineData("", "1-5", "1-5")]
        [InlineData("   ", "1-5", "1-5")]
        [InlineData("2,4-", "1-5", "2,4-")]
        public void RangeText_WhitespaceFallsBackToColumn(string overrideText, string columnText, string expected)
        {
            var ov = overrideText == null ? null : new PerFileOverride { PageRange = overrideText };
            Assert.Equal(expected, EffectiveOptions.RangeText(ov, columnText));
        }

        [Fact]
        public void RangeText_NullOverride_DoesNotThrow()
        {
            Assert.Equal("all", EffectiveOptions.RangeText(null, "all"));
            Assert.Equal(2, EffectiveOptions.Copies(null, 2));
        }
    }
}
