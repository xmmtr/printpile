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
    /// PrintPlan 页序计划测试：范围 → 小册子 → 奇偶的三段顺序（F6）。
    /// 小册子公式（需求方拍板）：k=0 对 (N,1)，k≥1 对 (2k, N+1-2k)；v1.2.2 修（2026-11-08 拍板）起按
    /// <b>选中页集</b>铺位——选中页升序视作小册子自己的 1..m 页、补 4 的倍数（不再按全文总页数），-1=空白补位页。
    /// </summary>
    public sealed class PrintPlanTests
    {
        // ===== PageSequence：三路取页 =====

        [Fact]
        public void PageSequence_ExplicitIndexes_WinOverRangeText()
        {
            // 指定页序优先：越界(99)滤除、重复(5,5)去重，保持输入顺序
            int[] r = PrintPlan.PageSequence(10, "1-3", new[] { 5, 5, 99, 2 }, null);
            Assert.Equal(new[] { 5, 2 }, r);
        }

        [Fact]
        public void PageSequence_RangeText_WhenNoIndexes()
        {
            int[] r = PrintPlan.PageSequence(10, "2-4", null, null);
            Assert.Equal(new[] { 1, 2, 3 }, r);   // 0 基
        }

        [Fact]
        public void PageSequence_NoRangeNoIndexes_AllPages()
        {
            Assert.Equal(new[] { 0, 1, 2 }, PrintPlan.PageSequence(3, null, null, null));
            Assert.Equal(new[] { 0, 1, 2 }, PrintPlan.PageSequence(3, "  ", null, null));
        }

        [Fact]
        public void PageSequence_RangeParsesToNothing_ThrowsRangeInvalid()
        {
            // v1.2.2 修（2026-11-08 拍板）：原"空集回退打印全部页"快照作废——范围全部超界/纯乱写＝用户笔误，
            // 不该等于整本打印；改断言必抛 RangeInvalidException 且携带范围原文，由引擎失败记账接住。
            var ex = Assert.Throws<RangeInvalidException>(() => PrintPlan.PageSequence(5, "9-9", null, null));
            Assert.Equal("9-9", ex.RangeText);
        }

        [Fact]
        public void PageSequence_BlankRangeText_StillAllPages()
        {
            // v1.2.2 修（2026-11-08 拍板）：空白/null 范围仍＝全部页，不得被"空集即失败"误伤（不填范围是正常路径）。
            Assert.Equal(new[] { 0, 1, 2 }, PrintPlan.PageSequence(3, null, null, null));
            Assert.Equal(new[] { 0, 1, 2 }, PrintPlan.PageSequence(3, "", null, null));
            Assert.Equal(new[] { 0, 1, 2 }, PrintPlan.PageSequence(3, "   ", null, null));
        }

        [Fact]
        public void PageSequence_PartialGarbage_ParsesValidPagesOnly_NoThrow()
        {
            // v1.2.2 修（2026-11-08 拍板）：\"1,abc\" 还能解析出 1 个有效页码 → 照常打第 1 页、不抛；
            // 只有解析结果为空（一个有效页码都没有）才按失败处理。
            Assert.Equal(new[] { 0 }, PrintPlan.PageSequence(5, "1,abc", null, null));
        }

        // ===== PageSequence：奇偶过滤（按 1 基原 PDF 页码） =====

        [Fact]
        public void PageSequence_OddParity_KeepsOneBasedOddPages()
        {
            int[] r = PrintPlan.PageSequence(4, null, null, new PrintOptions { PageParity = PageParityMode.Odd });
            Assert.Equal(new[] { 0, 2 }, r);   // 1 基第 1、3 页 = 0 基 0、2
        }

        [Fact]
        public void PageSequence_EvenParity_KeepsOneBasedEvenPages()
        {
            int[] r = PrintPlan.PageSequence(4, null, null, new PrintOptions { PageParity = PageParityMode.Even });
            Assert.Equal(new[] { 1, 3 }, r);
        }

        [Fact]
        public void PageSequence_Booklet_TakesPrecedenceOverParity()
        {
            // 小册子优先：开启时忽略奇偶页（F6 口径）
            int[] r = PrintPlan.PageSequence(4, null, null,
                new PrintOptions { Booklet = true, PageParity = PageParityMode.Even });
            Assert.Equal(new[] { 3, 0, 1, 2 }, r);
        }

        // ===== BookletSequence =====

        [Fact]
        public void BookletSequence_EightPages_MatchesSignedFormula()
        {
            // v1.2.2 修（2026-11-08 拍板）：全选时新口径（按选中页集铺位）与旧口径（按全文 N）逐字一致。
            // 文档化用例：8 页 → (8,1)(2,7)(4,5)(6,3) → 0 基 7,0,1,6,3,4,5,2
            int[] r = PrintPlan.BookletSequence(new[] { 0, 1, 2, 3, 4, 5, 6, 7 });
            Assert.Equal(new[] { 7, 0, 1, 6, 3, 4, 5, 2 }, r);
        }

        [Fact]
        public void BookletSequence_PadsToMultipleOfFourWithBlanks()
        {
            // 5 页全选：补到 M=8，小册子第 6/7/8 页没有对应实页 → -1 空白补位
            int[] r = PrintPlan.BookletSequence(new[] { 0, 1, 2, 3, 4 });
            Assert.Equal(new[] { -1, 0, 1, -1, 3, 4, -1, 2 }, r);
            Assert.Equal(8, r.Length);   // 输出长度恒为补 4 后的 N
        }

        [Fact]
        public void BookletSequence_NegativeBasePages_TreatedAsAbsent()
        {
            int[] r = PrintPlan.BookletSequence(new[] { -1, 0 });
            Assert.Equal(new[] { -1, 0, -1, -1 }, r);
        }

        [Fact]
        public void BookletSequence_RangeSubset_PadsBySelection_NotFullDoc()
        {
            // v1.2.2 修（2026-11-08 拍板）：旧"现状快照"作废——不再按全文 N 铺位（8 页文档选 1 页也铺 8 个位置
            // ＝4 面、3 面全白）；改按选中页集补 4：选 1 页 → M=4 → 2 面（双面打印即 1 张纸），空白只剩 3 个半位。
            int[] r = PrintPlan.BookletSequence(new[] { 0 });
            Assert.Equal(new[] { -1, 0, -1, -1 }, r);
        }

        [Fact]
        public void BookletSequence_RangeSubset_RenumbersSelectionAscending()
        {
            // v1.2.2 修（2026-11-08 拍板）：范围选中页按升序视作小册子自己的页——8 页文档选 5-8 页
            // （0 基 4,5,6,7）＝一本 4 页小册子：(4,1)(2,3) → 0 基 7,4,5,6，铺位不再被未选中的 1-4 页吃掉。
            int[] r = PrintPlan.BookletSequence(new[] { 4, 5, 6, 7 });
            Assert.Equal(new[] { 7, 4, 5, 6 }, r);
        }

        [Fact]
        public void BookletSequence_UnsortedInput_SortedAscending()
        {
            // 显式页序（乱序输入）也按升序重排：3 页选 {2,0} 升序成 {0,2}（第 1、3 页）→ M=4 → (4,1)(2,3)
            int[] r = PrintPlan.BookletSequence(new[] { 2, 0 });
            Assert.Equal(new[] { -1, 0, 2, -1 }, r);
        }

        // ===== OutputPageCount =====

        [Theory]
        [InlineData(1, 2)]     // 选中 1 页 → 补到 N=4 → 2 面（双面打印即 1 张纸）
        [InlineData(4, 2)]
        [InlineData(5, 4)]     // 补到 8 → 4 面
        [InlineData(8, 4)]
        [InlineData(9, 6)]     // 补到 12 → 6 面
        public void OutputPageCount_Booklet_HalfOfPaddedTotal(int selectedPageCount, int expected)
        {
            // v1.2.2 修（2026-11-08 拍板）：入参语义改为"选中页数"（与 BookletSequence 的选中页集口径一致）
            Assert.Equal(expected, PrintPlan.OutputPageCount(selectedPageCount, new PrintOptions { Booklet = true }));
        }

        [Theory]
        [InlineData(10, 1, 10)]
        [InlineData(10, 4, 3)]     // 10 页每页 4 版 → 3 张
        [InlineData(10, 3, 4)]     // 10 页每页 3 版 → 4 张（向上取整）
        [InlineData(1, 4, 1)]
        [InlineData(0, 1, 0)]
        public void OutputPageCount_PerSheet_Ceiling(int selectedPageCount, int perSheet, int expected)
        {
            Assert.Equal(expected, PrintPlan.OutputPageCount(selectedPageCount, new PrintOptions { PagesPerSheet = perSheet }));
        }

        [Fact]
        public void OutputPageCount_NullOptions_TreatedAsSinglePerSheet()
        {
            Assert.Equal(10, PrintPlan.OutputPageCount(10, null));
        }
    }
}
