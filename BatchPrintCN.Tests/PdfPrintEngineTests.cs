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
using BatchPrintCN;
using Xunit;

namespace BatchPrintCN.Tests
{
    /// <summary>
    /// v1.2.2 修（2026-11-08 拍板）：拼版网格白名单矩阵——ComputeGrid 改 internal 后直测
    ///（经 BatchPrintCN.Core 的 InternalsVisibleTo），连同同批新增的 PagesPerSheetSafe 防御一起钉死。
    /// 白名单 {1,2,4,6,9,16} 与打印设置面板 PagesValues 同一份名单。
    /// </summary>
    public sealed class PdfPrintEngineTests
    {
        [Theory]
        [InlineData(1, 1, 1, false)]    // 单版单页
        [InlineData(2, 2, 1, true)]     // 2 版横排
        [InlineData(4, 2, 2, false)]    // 4 版 2×2
        [InlineData(6, 3, 2, true)]     // 6 版 3×2 横
        [InlineData(9, 3, 3, false)]    // 9 版 3×3（F6）
        [InlineData(16, 4, 4, false)]   // 16 版 4×4（F6）
        public void ComputeGrid_Whitelist_Matrix(int n, int cols, int rows, bool landscape)
        {
            BatchPrinter.ComputeGrid(n, out int c, out int r, out bool l);
            Assert.Equal(cols, c);
            Assert.Equal(rows, r);
            Assert.Equal(landscape, l);
        }

        [Theory]
        [InlineData(0)]      // 0
        [InlineData(-1)]     // 负数
        [InlineData(3)]      // 名单外的"看起来合理"值（3 版没有对应网格，走 default 1×1）
        [InlineData(5)]
        [InlineData(8)]
        [InlineData(100)]
        public void ComputeGrid_OutsideWhitelist_FallsToSingleCell(int n)
        {
            BatchPrinter.ComputeGrid(n, out int c, out int r, out bool l);
            Assert.Equal(1, c);
            Assert.Equal(1, r);
            Assert.False(l);
        }

        [Theory]
        [InlineData(1, 1)]
        [InlineData(2, 2)]
        [InlineData(4, 4)]
        [InlineData(6, 6)]
        [InlineData(9, 9)]
        [InlineData(16, 16)]
        public void PagesPerSheetSafe_Whitelist_PassesThrough(int v, int expected)
        {
            Assert.Equal(expected, BatchPrinter.PagesPerSheetSafe(v));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-3)]
        [InlineData(3)]
        [InlineData(7)]
        [InlineData(25)]
        public void PagesPerSheetSafe_OutsideWhitelist_NormalizedToOne(int v)
        {
            // 防御口径：旧数据/手改模板带进来的非法值一律归 1（单版单页），不进拼版数学
            Assert.Equal(1, BatchPrinter.PagesPerSheetSafe(v));
        }
    }
}
