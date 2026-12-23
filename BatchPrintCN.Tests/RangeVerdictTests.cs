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
using System.Collections.Generic;
using System.Linq;
using BatchPrintCN;
using Xunit;

namespace BatchPrintCN.Tests
{
    /// <summary>
    /// 页码范围解析链（BatchPrinter.ParsedPages / ParseRange / UsesFullWidthInput + RangeVerdict.Build / PageList）单元测试。
    /// 这是"屏上说的"与"实际打的"共用的一段代码（修整16 G2 口径），行为必须钉死：
    /// · 全角数字/减号归一化后才参与解析；全角逗号/分号本身就是合法分隔符；
    /// · 区间端点自动换序（5-3 = 3-5）、去重升序、下限钳 1、上限钳 ParsedPageCap；
    /// · 解析不了的片段（3- / -5 / abc / 1-2-3 / 0 / 超上限单页）静默丢弃——这是现状口径，
    ///   由 UnknownBad/Invalid 兜底提示，测试在此钉住现状，防止无意变更。
    /// </summary>
    public sealed class RangeVerdictTests
    {
        // ===== ParsedPages：基础解析 =====

        [Theory]
        [InlineData("", new int[0])]                       // 空串
        [InlineData("   ", new int[0])]                    // 纯空白
        [InlineData("3", new[] { 3 })]                     // 单页
        [InlineData("1,3,5", new[] { 1, 3, 5 })]           // 半角逗号
        [InlineData("1，3；5", new[] { 1, 3, 5 })]         // 全角逗号+分号
        [InlineData("1, 3 ,5", new[] { 1, 3, 5 })]        // 片段内空格 Trim
        [InlineData("1-3", new[] { 1, 2, 3 })]
        [InlineData("3-1", new[] { 1, 2, 3 })]             // 端点换序
        [InlineData("2,2,2", new[] { 2 })]                 // 去重
        [InlineData("5,1-3,2", new[] { 1, 2, 3, 5 })]      // 混合+排序
        [InlineData("1-3,4-5", new[] { 1, 2, 3, 4, 5 })]   // 相邻区间合并
        public void ParsedPages_Basics(string text, int[] expected)
        {
            Assert.Equal(expected.ToList(), BatchPrinter.ParsedPages(text));
        }

        [Fact]
        public void ParsedPages_Null_ReturnsEmpty()
        {
            Assert.Empty(BatchPrinter.ParsedPages(null));
        }

        // ===== ParsedPages：全角归一化 =====

        [Fact]
        public void ParsedPages_FullWidthDigitsAndMinus_Parsed()
        {
            Assert.Equal(new[] { 1, 2, 3 }, BatchPrinter.ParsedPages("１-３"));
            Assert.Equal(new[] { 7 }, BatchPrinter.ParsedPages("７"));
        }

        // ===== ParsedPages：静默丢弃的坏片段（现状口径，钉住防漂移） =====

        [Theory]
        [InlineData("abc")]
        [InlineData("3-")]              // 缺右端
        [InlineData("-5")]              // 缺左端
        [InlineData("1-2-3")]           // 多段区间
        [InlineData("a-b")]
        [InlineData("99999999999999999999")] // 超 int 范围
        public void ParsedPages_UnparsableParts_SilentlyDropped(string text)
        {
            Assert.Empty(BatchPrinter.ParsedPages(text));
        }

        [Fact]
        public void ParsedPages_MixedValidAndGarbage_KeepsValidOnly()
        {
            Assert.Equal(new[] { 1, 3 }, BatchPrinter.ParsedPages("1,abc,3"));
        }

        // ===== ParsedPages：钳制护栏 =====

        [Fact]
        public void ParsedPages_ZeroAndNegativePages_Dropped()
        {
            Assert.Empty(BatchPrinter.ParsedPages("0"));
            Assert.Empty(BatchPrinter.ParsedPages("-3"));
            Assert.Equal(new[] { 1, 2, 3, 4, 5 }, BatchPrinter.ParsedPages("0-5"));   // 下限钳 1
        }

        [Fact]
        public void ParsedPages_RangeClampedAtCap()
        {
            int cap = BatchPrinter.ParsedPageCap;   // 100000：护栏常量，区间上限截断而非丢弃
            Assert.Equal(new[] { cap - 1, cap }, BatchPrinter.ParsedPages((cap - 1) + "-" + (cap + 2)));
            Assert.Empty(BatchPrinter.ParsedPages((cap + 1).ToString()));   // 超上限单页丢弃
        }

        // ===== ParseRange：0 基索引 + 总页数过滤 =====

        [Fact]
        public void ParseRange_NullOrWhitespace_ReturnsNull()
        {
            Assert.Null(BatchPrinter.ParseRange(null, 10));
            Assert.Null(BatchPrinter.ParseRange("   ", 10));
        }

        [Theory]
        [InlineData("1-3", 10, new[] { 0, 1, 2 })]
        [InlineData("8-12", 10, new[] { 7, 8, 9 })]      // 超总页数的部分被滤掉
        [InlineData("20", 10, new int[0])]               // 全超 → 空数组（非 null）
        [InlineData("10", 10, new[] { 9 })]              // 最后一页边界
        public void ParseRange_FiltersByTotalAndConvertsToZeroBased(string text, int total, int[] expected)
        {
            Assert.Equal(expected, BatchPrinter.ParseRange(text, total));
        }

        // ===== UsesFullWidthInput =====

        [Theory]
        [InlineData(null, false)]
        [InlineData("", false)]
        [InlineData("1-3", false)]
        [InlineData("１-３", true)]     // 全角数字
        [InlineData("1－3", true)]      // 全角减号
        [InlineData("１", true)]
        public void UsesFullWidthInput_DetectsNormalization(string text, bool expected)
        {
            Assert.Equal(expected, BatchPrinter.UsesFullWidthInput(text));
        }

        // ===== RangeVerdict.Build =====

        [Fact]
        public void Build_EmptyText_MarkEmpty_ValidEqualsTotal()
        {
            var v = RangeVerdict.Build("", 10);
            Assert.Equal(RangeMark.Empty, v.Mark);
            Assert.Equal(10, v.Valid);
            Assert.Empty(v.Pages);
            Assert.True(v.TotalKnown);
        }

        [Fact]
        public void Build_EmptyText_UnknownTotal_ValidZero()
        {
            var v = RangeVerdict.Build("  ", 0);
            Assert.Equal(RangeMark.Empty, v.Mark);
            Assert.Equal(0, v.Valid);
            Assert.False(v.TotalKnown);
        }

        [Theory]
        [InlineData("1-3", 0, RangeMark.UnknownOk, 3)]     // 总页数未知：能解析
        [InlineData("abc", 0, RangeMark.UnknownBad, 0)]    // 总页数未知：解析不出
        [InlineData("3-", 0, RangeMark.UnknownBad, 0)]     // 坏片段＝一个页码都出不来
        public void Build_UnknownTotal_TwoStateMarks(string text, int total, RangeMark mark, int valid)
        {
            var v = RangeVerdict.Build(text, total);
            Assert.Equal(mark, v.Mark);
            Assert.Equal(valid, v.Valid);
        }

        [Theory]
        [InlineData("1-3", 5, RangeMark.Ok, 3, 0)]
        [InlineData("3-9", 5, RangeMark.Partial, 3, 4)]    // 6-9 超界被忽略 4 页
        [InlineData("6-9", 5, RangeMark.Invalid, 0, 4)]    // 全超界
        [InlineData("5", 5, RangeMark.Ok, 1, 0)]           // 尾页边界
        [InlineData("5,9", 5, RangeMark.Partial, 1, 1)]    // 部分超界
        public void Build_KnownTotal_OkPartialInvalid(string text, int total, RangeMark mark, int valid, int ignored)
        {
            var v = RangeVerdict.Build(text, total);
            Assert.Equal(mark, v.Mark);
            Assert.Equal(valid, v.Valid);
            Assert.Equal(ignored, v.Ignored);
        }

        [Fact]
        public void Build_FullWidthInput_Flagged()
        {
            var v = RangeVerdict.Build("１-３", 5);
            Assert.Equal(RangeMark.Ok, v.Mark);
            Assert.True(v.FullWidth);
            Assert.Equal(new List<int> { 1, 2, 3 }, v.Pages);
        }

        [Fact]
        public void Build_PagesAreAscendingDeduped()
        {
            var v = RangeVerdict.Build("5,1-3,2,3", 10);
            Assert.Equal(new List<int> { 1, 2, 3, 5 }, v.Pages);
        }

        // ===== RangeVerdict.PageList：区间压缩 =====

        [Fact]
        public void PageList_CompressesRuns()
        {
            Assert.Equal("3-5", RangeVerdict.PageList(new List<int> { 3, 4, 5 }, ",", 10));
            Assert.Equal("1,3,5,7", RangeVerdict.PageList(new List<int> { 1, 3, 5, 7 }, ",", 10));
        }

        [Fact]
        public void PageList_TruncatesWithEllipsisBeyondMax()
        {
            Assert.Equal("1-2,4-5,…", RangeVerdict.PageList(new List<int> { 1, 2, 4, 5, 7 }, ",", 2));
        }

        [Fact]
        public void PageList_Empty_ReturnsEmptyString()
        {
            Assert.Equal("", RangeVerdict.PageList(new List<int>(), ",", 10));
        }

        [Fact]
        public void PageList_CustomSeparator()
        {
            Assert.Equal("1-2、4", RangeVerdict.PageList(new List<int> { 1, 2, 4 }, "、", 10));
        }
    }
}
