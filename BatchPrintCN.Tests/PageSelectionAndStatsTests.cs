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
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Printing;
using System.IO;
using System.Linq;
using System.Text;
using BatchPrintCN;
using Microsoft.Data.Sqlite;
using Xunit;

namespace BatchPrintCN.Tests
{
    /// <summary>
    /// E（V17–V20）与 V25 回归：统一页序解析、列表/预览/参数卡一致的有效值、
    /// 小册子补白顺序、旧覆盖字段保留，以及历史/CSV 的源页/选中页/每面版数/份数/预计面数。
    /// 全部使用合成 PDF 与模拟打印控制器，不启动真实打印或上传。
    /// </summary>
    public sealed class PageSelectionAndStatsTests : IDisposable
    {
        public PageSelectionAndStatsTests()
        {
            TestPaths.Init();
            PrinterQueue.BackendOverride = null;
        }

        public void Dispose()
        {
            PrinterQueue.BackendOverride = null;
        }

        // ===== V17: 4 页填 99 / 单页只选偶数 / 4 页选 1,3 =====

        [Fact]
        public void Resolve_FourPages_Range99_HasNoPrintablePages_NotAllPages()
        {
            PagePlanResult r = PrintPlan.Resolve(4, "99", null, new PrintOptions());
            Assert.Equal(PagePlanStatus.EmptyRangeInvalid, r.Status);
            Assert.Equal(0, r.PrintableCount);
            Assert.False(r.HasPrintable);
            Assert.Empty(r.SourcePages);
            Assert.Equal(1, r.ParsedCount);
            Assert.Equal(1, r.IgnoredCount);
        }

        [Fact]
        public void Resolve_SinglePage_EvenParity_HasNoPrintablePages_NotAllPages()
        {
            PagePlanResult r = PrintPlan.Resolve(1, "", null, new PrintOptions { PageParity = PageParityMode.Even });
            Assert.Equal(PagePlanStatus.FilteredEmpty, r.Status);
            Assert.False(r.HasPrintable);
            Assert.Equal(0, r.PrintableCount);
            Assert.Empty(r.Sequence);
        }

        [Fact]
        public void Resolve_FourPages_Range13_BothPreviewAndPrintPlanUsePages1And3()
        {
            PagePlanResult r = PrintPlan.Resolve(4, "1,3", null, new PrintOptions());
            Assert.Equal(PagePlanStatus.Ok, r.Status);
            Assert.Equal(new[] { 0, 2 }, r.SourcePages);
            Assert.Equal(new[] { 0, 2 }, r.Sequence);
            Assert.Equal(r.Sequence, PrintPlan.PageSequence(4, "1,3", null, new PrintOptions()));
            List<int> preview = PreviewWindow.PagesToShow(4, "1,3", new PrintOptions());
            Assert.Equal(new[] { 0, 2 }, preview.ToArray());
        }

        [Fact]
        public void PagesToShow_NoLongerFallsBackToAllPages_WhenRangeInvalidOrFilteredEmpty()
        {
            Assert.Empty(PreviewWindow.PagesToShow(4, "99", new PrintOptions()));
            Assert.Empty(PreviewWindow.PagesToShow(1, "", new PrintOptions { PageParity = PageParityMode.Even }));
        }

        [Fact]
        public void Resolve_EmptyRange_RemainsDistinctFromInvalidRange()
        {
            PagePlanResult empty = PrintPlan.Resolve(3, "", null, new PrintOptions());
            Assert.Equal(PagePlanStatus.Ok, empty.Status);
            Assert.Equal(3, empty.PrintableCount);
            PagePlanResult invalid = PrintPlan.Resolve(3, "abc", null, new PrintOptions());
            Assert.Equal(PagePlanStatus.EmptyRangeInvalid, invalid.Status);
            Assert.NotEqual(empty.Status, invalid.Status);
        }

        // ===== V18/V20: 列表与参数卡的统一判定/字段保留 =====

        [Fact]
        public void RowLevel_Validation_MatchesUnifiedPlan_CoversInvalidParityImageAndOdd()
        {
            string dir = Path.Combine(Path.GetTempPath(), "PrintPile-E-row-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string four = Path.Combine(dir, "four.pdf");
                string one = Path.Combine(dir, "one.pdf");
                string png = Path.Combine(dir, "one.png");
                BuildPdf(four, 4);
                BuildPdf(one, 1);
                File.WriteAllBytes(png, new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 });

                var row4 = new RowVm(new PrintJob { FilePath = four, Kind = DocKind.Pdf });
                row4.RangeText = "99";
                Assert.False(MainWindow.IsPrintableRow(row4, new PrintOptions(), out PagePlanResult p99));
                Assert.Equal(PagePlanStatus.EmptyRangeInvalid, p99.Status);
                row4.RangeText = "1,3";
                Assert.True(MainWindow.IsPrintableRow(row4, new PrintOptions(), out PagePlanResult p13));
                Assert.Equal(new[] { 0, 2 }, p13.SourcePages);

                var row1 = new RowVm(new PrintJob { FilePath = one, Kind = DocKind.Pdf });
                Assert.False(MainWindow.IsPrintableRow(row1, new PrintOptions { PageParity = PageParityMode.Even }, out PagePlanResult peven));
                Assert.Equal(PagePlanStatus.FilteredEmpty, peven.Status);
                Assert.True(MainWindow.IsPrintableRow(row1, new PrintOptions { PageParity = PageParityMode.Odd }, out PagePlanResult podd));
                Assert.Equal(new[] { 0 }, podd.SourcePages);

                var rowImg = new RowVm(new PrintJob { FilePath = png, Kind = DocKind.Image });
                Assert.True(MainWindow.IsPrintableRow(rowImg, new PrintOptions { PageParity = PageParityMode.Even }, out PagePlanResult pimg));
                Assert.Equal(1, pimg.PrintableCount);

                // 列表页序提示使用同一口径：单页只选偶数→无有效页（不再说“打印全部”）
                row1.SetGlobalOptionsHint(new PrintOptions { PageParity = PageParityMode.Even });
                Assert.Equal(RangeMark.Invalid, row1.RangeState);
                Assert.True(row1.IsRangeInvalid);
                Assert.Equal("s.RangeTipFilteredFmt", row1.RangeHint);
                Assert.DoesNotContain("将打印全部", row1.RangeHint);
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        [Fact]
        public void PreviewEditedCopiesAndRange_SyncListColumns_LatestListEditWins_EffectiveValuesConsistent()
        {
            string dir = Path.Combine(Path.GetTempPath(), "PrintPile-E-eff-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string four = Path.Combine(dir, "four.pdf");
                BuildPdf(four, 4);
                var row = new RowVm(new PrintJob { FilePath = four, Kind = DocKind.Pdf });
                // 模拟预览改写：横向 + 3 份 + 2-3 页（份数/页码落到列表列，覆盖字段不压列）
                row.Override = new PerFileOverride { Orientation = OrientationMode.Landscape, Duplex = DuplexMode.LongEdge };
                row.Copies = "3";
                row.RangeText = "2-3";
                Assert.Equal(3, row.EffectiveCopies);
                Assert.Equal("2-3", row.EffectiveRangeText);
                Assert.Equal(OrientationMode.Landscape, EffectiveOptions.Resolve(new PrintOptions(), row.Override).Orientation);

                // 随后列表改为 2 份、第 4 页：覆盖对象里即便留有旧值也以最新列为准
                row.Copies = "2";
                row.RangeText = "4";
                Assert.Equal(2, row.EffectiveCopies);
                Assert.Equal("4", row.EffectiveRangeText);
                Assert.True(MainWindow.IsPrintableRow(row, new PrintOptions(), out PagePlanResult p));
                Assert.Equal(new[] { 3 }, p.SourcePages);

                // 旧覆盖字段被列编辑清掉，不会压住最新值
                row.Override = new PerFileOverride { Copies = 9, PageRange = "1" };
                row.Copies = "2";
                row.RangeText = "4";
                Assert.True(row.Override == null || row.Override.Copies == null);
                Assert.True(row.Override == null || string.IsNullOrEmpty(row.Override.PageRange));
                Assert.Equal(2, row.EffectiveCopies);
                Assert.Equal("4", row.EffectiveRangeText);
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        [Fact]
        public void RowParamsDraft_PreservesUnexposedOrientationCopiesAndRange_WhenOnlyDuplexChanges()
        {
            var prev = new PerFileOverride
            {
                Orientation = OrientationMode.Landscape,
                Copies = 3,
                PageRange = "2-3",
                Paper = PaperKind.A4
            };
            var draft = new PerFileOverride { Duplex = DuplexMode.LongEdge };
            PerFileOverride merged = RowParamsPanel.CarryUnexposedFields(draft, prev);
            Assert.Equal(DuplexMode.LongEdge, merged.Duplex);
            Assert.Equal(OrientationMode.Landscape, merged.Orientation);
            Assert.Equal(3, merged.Copies);
            Assert.Equal("2-3", merged.PageRange);
            Assert.Null(merged.Paper);   // 参数卡自己的字段仍按草稿走（未选=跟随全局）

            // 参数卡重置只清自己的字段，不暴露的三项仍保留
            PerFileOverride reset = RowParamsPanel.CarryUnexposedFields(new PerFileOverride(), prev);
            Assert.Null(reset.Duplex);
            Assert.Equal(OrientationMode.Landscape, reset.Orientation);
            Assert.Equal(3, reset.Copies);
            Assert.Equal("2-3", reset.PageRange);
        }

        // ===== V18: 小册子补白与纸面顺序 =====

        [Fact]
        public void BookletResolve_KeepsSheetOrderAndBlankPadding_SeparateFromSourcePages()
        {
            PrintOptions opt = new PrintOptions { Booklet = true };
            PagePlanResult r = PrintPlan.Resolve(5, "", null, opt);
            Assert.Equal(PagePlanStatus.Ok, r.Status);
            Assert.Equal(new[] { -1, 0, 1, -1, 3, 4, -1, 2 }, r.Sequence);
            Assert.Equal(new[] { 0, 1, 2, 3, 4 }, r.SourcePages);
            Assert.Equal(5, r.PrintableCount);          // 选中 5 页，补到 8 个版位（3 个空白）
            Assert.Equal(3, r.Sequence.Count(i => i < 0));
            Assert.Equal(4, PrintPlan.OutputPageCount(r.PrintableCount, opt));   // 双面 2 张纸＝4 面

            PagePlanResult range = PrintPlan.Resolve(8, "5-8", null, opt);
            Assert.Equal(new[] { 7, 4, 5, 6 }, range.Sequence);   // 选中页升序重排为 1..4，再套骑马订
            Assert.Equal(new[] { 4, 5, 6, 7 }, range.SourcePages);
        }

        // ===== V25: 10 页选 2-5，每面 2 版，2 份 → 预计 4 面 =====

        [Fact]
        public void RecordStats_TenPagesRange2to5_TwoUpTwoCopies_CountsSource10Selected4Sides4()
        {
            string dir = Path.Combine(Path.GetTempPath(), "PrintPile-V25-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string pdf = Path.Combine(dir, "ten.pdf");
                BuildPdf(pdf, 10);
                var job = new PrintJob { FilePath = pdf, Kind = DocKind.Pdf, Copies = 2, RangeText = "2-5" };
                var opt = new PrintOptions { PagesPerSheet = 2, Paper = PaperKind.A4, PaperDisplayName = "A4" };
                // 自定义控制器避免真实打印队列；2-up 时 PrintDocument 每面调用一次 OnStartPage
                var fake = new TestController();
                var bp = new BatchPrinter("", opt, l => { }, null, null) { ControllerFactory = () => fake };
                PrintRunResult run = bp.Run(new List<PrintJob> { job });
                Assert.Equal(1, run.Ok);
                Assert.Single(run.Records);
                PrintRecord rec = run.Records[0];
                Assert.Equal(10, rec.SourcePages);
                Assert.Equal(4, rec.SelectedPages);
                Assert.Equal(2, rec.PagesPerSheet);
                Assert.Equal(2, rec.Copies);
                Assert.Equal(2, rec.EstimatedSidesPerCopy);
                Assert.Equal(4, rec.EstimatedTotalSides);
                Assert.Equal(10, rec.Pages);   // 兼容旧字段：Pages 仍为源页数
                Assert.Equal(PrintRecordOutcome.Submitted, rec.Outcome);
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        [Fact]
        public void SqliteRoundTrip_PersistsV25Stats_AndOldRowsStayUnknownWithoutFabrication()
        {
            SqliteStore.EnsureDb();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            string printer = "V25-" + Guid.NewGuid().ToString("N");
            SqliteStore.InsertHistory(new PrintRecord
            {
                Name = "ten.pdf", Ext = ".pdf", Copies = 2, Pages = 10, Success = true,
                Time = DateTime.Now, Printer = printer, Engine = "-", SourceFolder = "",
                SourcePages = 10, SelectedPages = 4, PagesPerSheet = 2,
                EstimatedSidesPerCopy = 2, EstimatedTotalSides = 4
            });
            SqliteStore.InsertHistory(new PrintRecord
            {
                Name = "old.pdf", Ext = ".pdf", Copies = 1, Pages = 7, Success = true,
                Time = DateTime.Now, Printer = printer, Engine = "-", SourceFolder = ""
            });
            var rows = SqliteStore.QueryHistory(printer);
            Assert.Equal(2, rows.Count);
            var ten = rows.First(r => r.Name == "ten.pdf");
            Assert.Equal(10, ten.SourcePages);
            Assert.Equal(4, ten.SelectedPages);
            Assert.Equal(2, ten.PagesPerSheet);
            Assert.Equal(2, ten.EstimatedSidesPerCopy);
            Assert.Equal(4, ten.EstimatedTotalSides);
            Assert.Equal("10/4", ten.PagesDetailText);
            Assert.Contains("4", ten.EstimateText);

            var old = rows.First(r => r.Name == "old.pdf");
            Assert.Equal(0, old.SelectedPages);          // 旧记录不伪造选中页数
            Assert.Equal(0, old.EstimatedTotalSides);
            Assert.Equal(7, old.EffectiveSourcePages);
            Assert.Equal("7/—", old.PagesDetailText);
            Assert.Equal("—", old.EstimateText);

            // CSV 导出：字段齐全、预计值明确标注估算
            string csv = Path.Combine(Path.GetTempPath(), "PrintPile-V25-" + Guid.NewGuid().ToString("N") + ".csv");
            try
            {
                HistoryPage.WriteCsv(csv, rows);
                string text = File.ReadAllText(csv);
                Assert.Contains("源页数,选中页数,每面版数,份数,预计每份面数,预计总面数(估算)", text);
                Assert.Contains("ten.pdf", text);
                Assert.Contains(",10,4,2,2,2,4,", text);
            }
            finally { try { File.Delete(csv); } catch { } }
        }

        [Fact]
        public void OldDatabase_GetsNewColumnsViaMigration_WithoutDroppingExistingRows()
        {
            string path = Path.Combine(Path.GetTempPath(), "PrintPile-old-" + Guid.NewGuid().ToString("N") + ".db");
            try
            {
                using (var conn = new SqliteConnection("Data Source=" + path))
                {
                    conn.Open();
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = @"
CREATE TABLE print_history (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT NOT NULL, ext TEXT NOT NULL DEFAULT '', copies INTEGER NOT NULL DEFAULT 1,
    pages INTEGER NOT NULL DEFAULT 0, success INTEGER NOT NULL DEFAULT 0, time TEXT NOT NULL,
    printer TEXT NOT NULL DEFAULT '', engine TEXT NOT NULL DEFAULT '', folder TEXT NOT NULL DEFAULT ''
);
CREATE TABLE print_templates (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL UNIQUE, options_json TEXT NOT NULL, created_at TEXT NOT NULL);
CREATE TABLE app_meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
INSERT INTO print_history(name,ext,copies,pages,success,time,printer,engine,folder) VALUES('legacy.pdf','.pdf',2,9,1,'2026-01-01 10:00:00','P','-','');";
                        cmd.ExecuteNonQuery();
                    }
                    SqliteStore.EnsureSchema(conn);
                    foreach (string col in new[] { "source_pages", "selected_pages", "pages_per_sheet", "est_sides_per_copy", "est_total_sides" })
                        Assert.True(SqliteStore.HasColumn(conn, "print_history", col), "migration missing " + col);
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = "SELECT name,pages,source_pages,selected_pages,est_total_sides FROM print_history WHERE name='legacy.pdf'";
                        using (var rd = cmd.ExecuteReader())
                        {
                            Assert.True(rd.Read());
                            Assert.Equal("legacy.pdf", rd.GetString(0));
                            Assert.Equal(9, rd.GetInt32(1));
                            Assert.Equal(0, rd.GetInt32(2));
                            Assert.Equal(0, rd.GetInt32(3));
                            Assert.Equal(0, rd.GetInt32(4));
                        }
                    }
                }
            }
            finally { try { File.Delete(path); } catch { } }
        }

        // ===== 合成 PDF 与模拟 PrintController =====

        private sealed class TestController : PrintController
        {
            private Bitmap _bmp;
            private Graphics _g;
            public override void OnStartPrint(PrintDocument document, PrintEventArgs e) { }
            public override Graphics OnStartPage(PrintDocument document, PrintPageEventArgs e)
            {
                _bmp = new Bitmap(64, 64);
                _g = Graphics.FromImage(_bmp);
                return _g;
            }
            public override void OnEndPage(PrintDocument document, PrintPageEventArgs e)
            {
                try { _g?.Dispose(); } catch { }
                try { _bmp?.Dispose(); } catch { }
                _g = null;
                _bmp = null;
            }
            public override void OnEndPrint(PrintDocument document, PrintEventArgs e) { }
        }

        private static void BuildPdf(string path, int pages)
        {
            string content = "BT /F1 12 Tf 72 760 Td (E test) Tj ET\n";
            var objs = new List<string>
            {
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Kids [" + string.Join(" ", Enumerable.Range(0, pages).Select(i => (3 + i * 2) + " 0 R").ToArray()) + "] /Count " + pages + " >>"
            };
            int fontObj = 3 + pages * 2;
            for (int i = 0; i < pages; i++)
            {
                objs.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595.3 841.9] /Resources << /Font << /F1 " + fontObj
                    + " 0 R >> >> /Contents " + (4 + i * 2) + " 0 R >>");
                objs.Add("<< /Length " + Encoding.ASCII.GetByteCount(content) + " >>\nstream\n" + content + "endstream");
            }
            objs.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
            var sb = new StringBuilder("%PDF-1.4\n");
            long pos = Encoding.ASCII.GetByteCount(sb.ToString());
            var offsets = new List<long>();
            for (int i = 0; i < objs.Count; i++)
            {
                offsets.Add(pos);
                string s = (i + 1) + " 0 obj\n" + objs[i] + "\nendobj\n";
                sb.Append(s);
                pos += Encoding.ASCII.GetByteCount(s);
            }
            long xref = pos;
            sb.Append("xref\n0 " + (objs.Count + 1) + "\n0000000000 65535 f \n");
            foreach (long o in offsets) sb.Append(o.ToString("0000000000") + " 00000 n \n");
            sb.Append("trailer\n<< /Size " + (objs.Count + 1) + " /Root 1 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }
    }
}
