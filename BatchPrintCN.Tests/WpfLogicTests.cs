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
using BatchPrintCN;
using Xunit;

namespace BatchPrintCN.Tests
{
    /// <summary>
    /// WPF 侧可脱离 UI 线程的纯逻辑：AutoUpdate.Due 24 小时闸门 + 历史页搜索匹配/档位换算（internal 经 InternalsVisibleTo）。
    /// </summary>
    public sealed class WpfLogicTests
    {
        // ===== AutoUpdate.Due（49 号·版2：每 24 小时一次） =====

        [Fact]
        public void Due_DisabledNeverDue()
        {
            Assert.False(AutoUpdate.Due(false, null, DateTime.UtcNow));
            Assert.False(AutoUpdate.Due(false, DateTime.UtcNow.AddDays(-3), DateTime.UtcNow));
        }

        [Fact]
        public void Due_NeverChecked_IsDue()
        {
            Assert.True(AutoUpdate.Due(true, null, DateTime.UtcNow));
        }

        [Fact]
        public void Due_TwentyFourHourGate()
        {
            DateTime now = new DateTime(2026, 11, 8, 12, 0, 0, DateTimeKind.Utc);
            Assert.False(AutoUpdate.Due(true, now - TimeSpan.FromHours(23), now));      // 未满 24h
            Assert.True(AutoUpdate.Due(true, now - TimeSpan.FromHours(25), now));       // 超 24h
            Assert.True(AutoUpdate.Due(true, now - AutoUpdate.Interval, now));          // 恰满 24h（>= 含等号）
        }

        // ===== HistoryPage.SearchMatch（V4.2 搜索：文件名 + 所在文件夹） =====

        private static SqliteStore.HistoryRow Row(string name, string folder)
        {
            return new SqliteStore.HistoryRow { Name = name, Folder = folder };
        }

        [Theory]
        [InlineData("", true)]          // 空关键字全命中
        [InlineData(null, true)]
        [InlineData("   ", true)]       // 纯空白等同空
        [InlineData("报告", true)]       // 文件名命中
        [InlineData("归档", true)]       // 文件夹命中
        [InlineData("报告 归档", false)] // 现状口径：单列子串匹配，跨列组合关键字不命中（钉住防漂移）
        [InlineData("zzz", false)]       // 不命中
        [InlineData("PDF", true)]        // 大小写不敏感
        public void SearchMatch_NameAndFolderColumns(string keyword, bool expected)
        {
            var row = Row("2026秋季报告.pdf", @"D:\打印输出\归档");
            Assert.Equal(expected, HistoryPage.SearchMatch(row, keyword));
        }

        [Fact]
        public void SearchMatch_NullRowMatches()
        {
            Assert.True(HistoryPage.SearchMatch(null, "anything"));
        }

        // ===== HistoryPage.LimitRows（73 号令：五档全放开） =====

        [Theory]
        [InlineData(HistoryLimit.R200, 200)]
        [InlineData(HistoryLimit.R100, 100)]
        [InlineData(HistoryLimit.TenDays, 0)]        // 0＝不按条数截断，由时间范围决定
        [InlineData(HistoryLimit.Unlimited, 0)]
        [InlineData(HistoryLimit.Hidden, 200)]       // Hidden 不走这里（Refresh 提前返回），给了也按默认 200
        public void LimitRows_Mapping(HistoryLimit limit, int expected)
        {
            Assert.Equal(expected, HistoryPage.LimitRows(limit));
        }
    }
}
