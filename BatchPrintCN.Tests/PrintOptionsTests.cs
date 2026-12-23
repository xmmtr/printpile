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
using System.Drawing.Printing;
using BatchPrintCN;
using Xunit;

namespace BatchPrintCN.Tests
{
    /// <summary>
    /// PrintOptions 纯逻辑测试：
    /// · EffectiveScale 的旧模板反推口径（Scale 为 null 时按 FitToPage 推，保证旧模板行为不变）；
    /// · ScalingText 五分支（45 号·改2：与抽出前逐字一致，此处钉死措辞）；
    /// · Clone 的浅拷贝语义；Summary 的关键分片。
    /// </summary>
    public sealed class PrintOptionsTests
    {
        [Fact]
        public void EffectiveScale_NullScale_InfersFromFitToPage()
        {
            // 旧模板 JSON 无 Scale 字段 → 反推：FitToPage=true→FitPage；false→Custom
            var legacyFit = new PrintOptions { Scale = null, FitToPage = true };
            Assert.Equal(ScaleMode.FitPage, legacyFit.EffectiveScale);
            var legacyCustom = new PrintOptions { Scale = null, FitToPage = false, ScalePercent = 80 };
            Assert.Equal(ScaleMode.Custom, legacyCustom.EffectiveScale);
        }

        [Fact]
        public void EffectiveScale_ExplicitScale_Wins()
        {
            var o = new PrintOptions { Scale = ScaleMode.ShrinkOnly, FitToPage = true };   // 显式值优先于反推
            Assert.Equal(ScaleMode.ShrinkOnly, o.EffectiveScale);
        }

        [Theory]
        [InlineData(ScaleMode.FitPage, true, "缩放到合适页面")]
        [InlineData(ScaleMode.None, false, "不缩放")]
        [InlineData(ScaleMode.ShrinkOnly, false, "缩小适配")]
        [InlineData(ScaleMode.StretchFill, false, "拉伸适配")]
        public void ScalingText_FourNamedModes_ExactWording(ScaleMode mode, bool fitToPage, string expected)
        {
            var o = new PrintOptions { Scale = mode, FitToPage = fitToPage };
            Assert.Equal(expected, o.ScalingText());
        }

        [Fact]
        public void ScalingText_Custom_UsesPercent()
        {
            var o = new PrintOptions { Scale = ScaleMode.Custom, ScalePercent = 66 };
            Assert.Equal("66%", o.ScalingText());
        }

        [Fact]
        public void ScalingText_LegacyNullScale_FollowsInference()
        {
            var o = new PrintOptions { Scale = null, FitToPage = false, ScalePercent = 120 };
            Assert.Equal("120%", o.ScalingText());
        }

        [Fact]
        public void Clone_IsShallowCopy_IndependentScalars()
        {
            var o = new PrintOptions { Duplex = DuplexMode.LongEdge, ScalePercent = 55 };
            var c = o.Clone();
            c.Duplex = DuplexMode.Simplex;
            c.ScalePercent = 100;
            Assert.Equal(DuplexMode.LongEdge, o.Duplex);   // 原实例不被改
            Assert.Equal(55, o.ScalePercent);
        }

        [Fact]
        public void Summary_Defaults_ContainCoreSegments()
        {
            var s = new PrintOptions().Summary();
            Assert.Contains("单面", s);
            Assert.Contains("自动", s);
            Assert.Contains("彩色", s);
            Assert.Contains("A4", s);
            Assert.Contains("缩放到合适页面", s);
        }

        [Fact]
        public void Summary_BookletAndParityAndSource_Appended()
        {
            var s = new PrintOptions { Booklet = true, PageParity = PageParityMode.Odd, PaperSourceName = "上层纸盒" }.Summary();
            Assert.Contains("小册子", s);
            Assert.Contains("仅奇数页", s);
            Assert.Contains("纸盒:上层纸盒", s);
        }

        [Fact]
        public void Summary_PagesPerSheet_OnlyWhenGreaterThanOne()
        {
            Assert.DoesNotContain("每页", new PrintOptions { PagesPerSheet = 1 }.Summary());
            Assert.Contains("每页2版", new PrintOptions { PagesPerSheet = 2 }.Summary());
        }
    }
}
