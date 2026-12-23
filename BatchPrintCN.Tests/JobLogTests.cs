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
using BatchPrintCN;
using Xunit;

namespace BatchPrintCN.Tests
{
    /// <summary>
    /// JobLog 日志行唯一拼装处测试（45 号·改1/改2：纯函数、自检逐字段核对的同一口径）。
    /// 日志行是既有口径（一字不改的旧行 + 新增行），这里把关键措辞钉死，防止拼装处被无意改动。
    /// </summary>
    public sealed class JobLogTests
    {
        private static OverflowScan A4Scan(int pages)
        {
            return new OverflowScan { Scanned = true, PageCount = pages, WidthMm = 210, HeightMm = 297 };
        }

        // ===== ConversionDone =====

        [Fact]
        public void ConversionDone_NullScan_SaysSizeUnknown()
        {
            string s = JobLog.ConversionDone("a.docx", "WPS 文字", 1.53, null);
            Assert.Equal("转换完成：a.docx（引擎 WPS 文字，耗时 1.5 秒，页面尺寸未取到）", s);
        }

        [Fact]
        public void ConversionDone_FailedScan_SaysSizeUnknown()
        {
            string s = JobLog.ConversionDone("a.docx", "Microsoft Word", 2.0, OverflowScan.Fail("渲染失败"));
            Assert.EndsWith("，页面尺寸未取到）", s);
        }

        [Fact]
        public void ConversionDone_Scanned_IncludesPagesAndPaper()
        {
            string s = JobLog.ConversionDone("a.docx", "Microsoft Word", 2.04, A4Scan(3));
            Assert.Equal("转换完成：a.docx（引擎 Microsoft Word，耗时 2.0 秒，共 3 页，页面 A4 竖版（210.0×297.0mm））", s);
        }

        [Fact]
        public void ConversionDone_NegativeSeconds_ClampedToZero()
        {
            string s = JobLog.ConversionDone("a.docx", null, -3.0, null);
            Assert.Equal("转换完成：a.docx（引擎 未回报，耗时 0.0 秒，页面尺寸未取到）", s);
        }

        // ===== LayoutProbe =====

        [Fact]
        public void LayoutProbe_Scanned_Form()
        {
            string s = JobLog.LayoutProbe("x.pdf", A4Scan(2));
            Assert.Equal("版面体检：x.pdf（共 2 页，页面 A4 竖版（210.0×297.0mm））", s);
        }

        [Fact]
        public void LayoutProbe_Unscanned_SaysSizeUnknown()
        {
            Assert.Equal("版面体检：x.pdf（页面尺寸未取到）", JobLog.LayoutProbe("x.pdf", null));
            Assert.Equal("版面体检：x.pdf（页面尺寸未取到）", JobLog.LayoutProbe("x.pdf", OverflowScan.Fail("err")));
        }

        // ===== OverflowWarning =====

        [Fact]
        public void OverflowWarning_NullOrClean_ReturnsNull()
        {
            Assert.Null(JobLog.OverflowWarning(null));
            Assert.Null(JobLog.OverflowWarning(new PageBoundsReport { Page = 1 }));
        }

        [Fact]
        public void OverflowWarning_BeyondPage_ExactWording()
        {
            var p = new PageBoundsReport { Page = 2, OverRightMm = 18.04 };
            Assert.Equal("⚠ 第 2 页内容超出右缘约 18.0mm，打印将被裁切（源文档内容宽于页面）",
                JobLog.OverflowWarning(p));
        }

        [Fact]
        public void OverflowWarning_NearEdge_ExactWording()
        {
            var p = new PageBoundsReport
            {
                Page = 3,
                IntoRightMm = 4.8,
                GapRightMm = 0.2, GapLeftMm = 50, GapTopMm = 50, GapBottomMm = 50,
            };
            Assert.Equal("⚠ 第 3 页内容已进入右缘约 4.8mm（墨迹距页边 0.2mm，落在约 5.0mm 宽的不可打印带内），这一带多数打印机打不出来",
                JobLog.OverflowWarning(p));
        }

        [Fact]
        public void OverflowWarning_MultipleEdges_ListedBySeverity()
        {
            var p = new PageBoundsReport { Page = 1, OverLeftMm = 7, OverRightMm = 3 };
            Assert.Equal("⚠ 第 1 页内容超出左缘约 7.0mm、右缘约 3.0mm，打印将被裁切（源文档内容宽于页面）",
                JobLog.OverflowWarning(p));
        }

        // ===== OverflowWarnings / ScanFailedNote =====

        [Fact]
        public void OverflowWarnings_Truncated_AppendsNotice()
        {
            var scan = new OverflowScan
            {
                Scanned = true, Truncated = true, ScannedPages = 60, PageCount = 100,
                Pages = { new PageBoundsReport { Page = 1, OverRightMm = 2 } },
            };
            List<string> list = JobLog.OverflowWarnings(scan);
            Assert.Equal(2, list.Count);
            Assert.Contains("只扫了前 60 页", list[1]);
            Assert.Contains("全文 100 页", list[1]);
        }

        [Fact]
        public void OverflowWarnings_NullOrUnscanned_EmptyList()
        {
            Assert.Empty(JobLog.OverflowWarnings(null));
            Assert.Empty(JobLog.OverflowWarnings(OverflowScan.Fail("x")));
        }

        [Fact]
        public void ScanFailedNote_Forms()
        {
            Assert.Null(JobLog.ScanFailedNote("a.pdf", A4Scan(1)));   // 扫成功就没有这行
            Assert.Equal("版面体检未完成：a.pdf（无结果）——不代表没有超界", JobLog.ScanFailedNote("a.pdf", null));
            Assert.Equal("版面体检未完成：该文件（err）——不代表没有超界",
                JobLog.ScanFailedNote("", OverflowScan.Fail("err")));
        }

        // ===== Summary =====

        [Fact]
        public void Summary_FullForm_ExactWording()
        {
            string s = JobLog.Summary("表.docx", "Word", "WPS 文字 (Kwps)", 2,
                new PrintOptions(), 1, "Microsoft Print to PDF", null);
            Assert.Equal("完成：表.docx（Word，引擎 WPS 文字 (Kwps)，2 页 A4 方向自动，缩放 缩放到合适页面，彩色，1 份 → Microsoft Print to PDF）：成功", s);
        }

        [Fact]
        public void Summary_Fallbacks()
        {
            // 名字空→该文件；类型空→其他；引擎"-"→不涉及转换；份数<1→1；打印机空→系统默认；结果空→成功
            string s = JobLog.Summary(null, null, "-", 1, null, 0, "  ", "");
            Assert.Equal("完成：该文件（其他，引擎 不涉及转换，1 页 纸张未取到，缩放 未取到，彩色，1 份 → 系统默认打印机）：成功", s);
        }

        [Fact]
        public void Summary_CustomResultPreserved()
        {
            string s = JobLog.Summary("a.pdf", "PDF", "MiniPdf", 1, new PrintOptions(), 2, "P1", "跳过（缺页）");
            Assert.EndsWith("）：跳过（缺页）", s);
            Assert.Contains("，2 份 → P1", s);
        }

        // ===== PaperText / ColorText =====

        [Fact]
        public void PaperText_Forms()
        {
            Assert.Equal("纸张未取到", JobLog.PaperText(null));
            Assert.Equal("A4 竖版", JobLog.PaperText(new PrintOptions { Orientation = OrientationMode.Portrait }));
            Assert.Equal("A4 横版", JobLog.PaperText(new PrintOptions { Orientation = OrientationMode.Landscape }));
            Assert.Equal("A4 方向自动", JobLog.PaperText(new PrintOptions()));
            Assert.Equal("纸张 竖版", JobLog.PaperText(
                new PrintOptions { Orientation = OrientationMode.Portrait, PaperDisplayName = "" }));
        }

        [Fact]
        public void ColorText_Forms()
        {
            Assert.Equal("彩色", JobLog.ColorText(null));
            Assert.Equal("彩色", JobLog.ColorText(new PrintOptions()));
            Assert.Equal("黑白", JobLog.ColorText(new PrintOptions { Color = ColorMode.BlackWhite }));
        }

        // ===== PrintDiagnostics 聚合 =====

        [Fact]
        public void PrintDiagnostics_HasOverflow_AggregatesBothChannels()
        {
            var d = new PrintDiagnostics();
            Assert.False(d.HasOverflow);

            d.Overflow = new OverflowScan { Scanned = true, Pages = { new PageBoundsReport { Page = 1, OverRightMm = 1 } } };
            Assert.True(d.HasOverflow);
            Assert.Equal(1, d.OverflowPageCount);

            var onlySource = new PrintDiagnostics
            {
                SourceLayout = new SourceLayoutFinding { Checked = true, Found = true },
            };
            Assert.True(onlySource.HasOverflow);
            Assert.Equal(0, onlySource.OverflowPageCount);
        }
    }
}
