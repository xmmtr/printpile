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
using System.Linq;
using BatchPrintCN;
using Xunit;

namespace BatchPrintCN.Tests
{
    /// <summary>
    /// PageOverflow 纯数据模型测试（不触 pdfium）：分级判定、边排序、纸张识别容差、整档聚合口径。
    /// pdfium 扫描链路（Rasterize/PageSize/PageCount/Scan）依赖真实 PDF 与 DLL，属集成面，由应用内自检覆盖。
    /// </summary>
    public sealed class PageOverflowModelTests
    {
        // ===== PageBoundsReport 分级 =====

        [Fact]
        public void Kind_OverWins_ThenInto_ThenNone()
        {
            Assert.Equal(PageOverflowKind.BeyondPage,
                new PageBoundsReport { OverRightMm = 0.6, IntoLeftMm = 2 }.Kind);   // 真越界优先
            Assert.Equal(PageOverflowKind.NearEdge,
                new PageBoundsReport { IntoLeftMm = 0.4 }.Kind);
            Assert.Equal(PageOverflowKind.None, new PageBoundsReport().Kind);
        }

        [Fact]
        public void MaxMm_PrefersOverAmount()
        {
            var p = new PageBoundsReport { OverTopMm = 2, IntoRightMm = 4 };
            Assert.Equal(2, p.MaxMm);   // 有真越界时报越界量，不报进带深度
            Assert.Equal(4, p.MaxIntoMm);
            Assert.Equal(0, new PageBoundsReport().MaxMm);
        }

        [Fact]
        public void EdgesOver_FiltersZeroAndSortsDescending()
        {
            var p = new PageBoundsReport { OverLeftMm = 7, OverRightMm = 3, IntoBottomMm = 9 };
            var edges = p.EdgesOver();
            Assert.Equal(new[] { OverflowEdge.Bottom, OverflowEdge.Left, OverflowEdge.Right },
                edges.Select(e => e.Key).ToArray());
            Assert.Equal(9, edges[0].Value);
        }

        [Fact]
        public void WorstEdge_MatchesFirstEdgeInSortedOrder()
        {
            var p = new PageBoundsReport { OverLeftMm = 7, IntoBottomMm = 9 };
            Assert.Equal(OverflowEdge.Bottom, p.WorstEdge);
            Assert.Equal("下缘", p.WorstEdgeText);
        }

        [Theory]
        [InlineData(OverflowEdge.Right, "右缘")]
        [InlineData(OverflowEdge.Left, "左缘")]
        [InlineData(OverflowEdge.Top, "上缘")]
        [InlineData(OverflowEdge.Bottom, "下缘")]
        public void EdgeText_Mapping(OverflowEdge e, string text)
        {
            Assert.Equal(text, PageBoundsReport.EdgeText(e));
        }

        // ===== OverflowScan 聚合 =====

        [Fact]
        public void FailFactory_SetsUnscannedWithError()
        {
            var s = OverflowScan.Fail("打不开");
            Assert.False(s.Scanned);
            Assert.Equal("打不开", s.Error);
            // v1.2.2 修（2026-11-08 拍板）：NotScanned 静态别名属零引用死代码已删，等价改钉 Fail 工厂本体
            Assert.Equal("未扫描", OverflowScan.Fail("未扫描").Error);
            Assert.False(s.HasOverflow);
        }

        [Fact]
        public void BeyondPageCount_CountsOnlyTrueOverflows()
        {
            var s = new OverflowScan
            {
                Pages =
                {
                    new PageBoundsReport { Page = 1, OverRightMm = 1 },
                    new PageBoundsReport { Page = 2, IntoLeftMm = 1 },
                    new PageBoundsReport { Page = 3, OverTopMm = 2 },
                },
            };
            Assert.Equal(2, s.BeyondPageCount);
            Assert.Equal(3, s.OverflowPageCount);
        }

        // ===== PaperText（整档纸张口径） =====

        [Theory]
        [InlineData(210, 297, "A4 竖版（210.0×297.0mm）")]
        [InlineData(297, 210, "A4 横版（297.0×210.0mm）")]
        [InlineData(215.9, 279.4, "Letter 竖版（215.9×279.4mm）")]
        [InlineData(210, 210, "方形（210.0×210.0mm）")]       // 方形不带常见名前缀？见 CommonName：210×210 不在表内 → 自定义
        public void PaperText_KnownAndUnknown(double w, double h, string expectedTail)
        {
            var s = new OverflowScan { Scanned = true, WidthMm = w, HeightMm = h };
            // CommonName 命中时带名字前缀；未命中为"自定义"。210×210 不属常见纸 → 自定义 方形。
            string expected = expectedTail.StartsWith("方形") || expectedTail.StartsWith("自定义")
                ? "自定义 " + expectedTail
                : expectedTail;
            Assert.Equal(expected, s.PaperText);
        }

        [Fact]
        public void PaperText_Unscanned_MixedSizes()
        {
            Assert.Equal("未扫描", new OverflowScan().PaperText);
            var mixed = new OverflowScan { Scanned = true, WidthMm = 210, HeightMm = 297, MixedSizes = true };
            Assert.Equal("A4 竖版（210.0×297.0mm），页尺寸不一致", mixed.PaperText);
        }

        // ===== CommonName（±2mm 容差、方向无关） =====

        [Theory]
        [InlineData(210, 297, "A4")]
        [InlineData(297, 210, "A4")]          // 长短边互换
        [InlineData(212, 299, "A4")]          // 容差内
        [InlineData(215.9, 279.4, "Letter")]
        [InlineData(279.4, 215.9, "Letter")]
        [InlineData(297, 420, "A3")]
        [InlineData(100, 200, null)]          // 认不出
        [InlineData(0, 0, null)]
        public void CommonName_ToleranceAndOrientation(double w, double h, string expected)
        {
            Assert.Equal(expected, OverflowScan.CommonName(w, h));
        }
    }
}
