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
using Xunit;

namespace BatchPrintCN.Tests
{
    /// <summary>
    /// D（V14–V16）回归：停止请求贯穿转换/分页渲染/提交；队列只撤回带本批次归属标识的作业；
    /// 部分提交单列待核对、确定未提交才进入续打；续打/重试不丢剩余队列。
    /// 全部使用合成 PDF、模拟队列后端与模拟打印控制器，不触碰真实打印队列或用户文件。
    /// </summary>
    public sealed class StopAndOwnershipTests : IDisposable
    {
        private sealed class FakeQueue : IPrintQueueBackend
        {
            public List<QueueJobInfo> Jobs = new List<QueueJobInfo>();
            public HashSet<uint> FailCancel = new HashSet<uint>();
            public List<uint> Cancelled = new List<uint>();
            public bool EnumerateFails;
            public bool ThrowOnEnumerate;

            public List<QueueJobInfo> Enumerate(string printerName)
            {
                if (ThrowOnEnumerate) throw new InvalidOperationException("模拟队列不可用");
                if (EnumerateFails) return null;
                return Jobs.Where(j => j.PrinterName == printerName).ToList();
            }

            public bool Cancel(string printerName, uint jobId)
            {
                if (FailCancel.Contains(jobId)) return false;
                Cancelled.Add(jobId);
                return true;
            }
        }

        public StopAndOwnershipTests()
        {
            TestPaths.Init();
            PrinterQueue.BackendOverride = null;
        }

        public void Dispose()
        {
            PrinterQueue.BackendOverride = null;
        }

        private static QueueJobInfo Q(uint id, string printer, string doc)
        {
            return new QueueJobInfo { JobId = id, PrinterName = printer, Document = doc, UserName = "same-user" };
        }

        [Fact]
        public void CancelOwnedJobs_OnlyCancelsMatchingBatchToken_LeavesSameNameOtherAppOtherBatchAndUnknown()
        {
            var fake = new FakeQueue { FailCancel = { 15 } };
            fake.Jobs.Add(Q(10, "P1", "报告.pdf [PP:batchA]"));
            fake.Jobs.Add(Q(11, "P1", "报告.pdf [PP:batchA]"));
            fake.Jobs.Add(Q(12, "P1", "报告.pdf"));                 // 同一个人其他应用的同名作业：无标识
            fake.Jobs.Add(Q(13, "P1", "报告.pdf [PP:batchB]"));     // 其他批次
            fake.Jobs.Add(Q(14, "P1", "其他.pdf"));                 // 无法定位归属
            fake.Jobs.Add(Q(15, "P1", "报告.pdf [PP:batchA]"));     // 本批次但撤回失败
            fake.Jobs.Add(Q(16, "P2", "报告.pdf [PP:batchA]"));     // 另一台打印机上的同名标识作业（不应触碰）
            PrinterQueue.BackendOverride = fake;

            QueueCancelResult r = PrinterQueue.CancelOwnedJobs("P1", "batchA");

            Assert.True(r.OwnershipReliable);
            Assert.Equal(new uint[] { 10, 11 }, r.CancelledIds.OrderBy(x => x).ToArray());
            Assert.Equal(new uint[] { 10, 11 }, fake.Cancelled.OrderBy(x => x).ToArray());
            Assert.Contains(12u, r.KeptUnknownIds);   // 无标识保留
            Assert.Contains(14u, r.KeptUnknownIds);
            Assert.Contains(15u, r.KeptUnknownIds);   // 撤回失败也如实记入保留
            Assert.Contains(13u, r.KeptOtherOwnerIds);
            Assert.DoesNotContain(12u, r.CancelledIds);
            Assert.DoesNotContain(13u, r.CancelledIds);
            Assert.DoesNotContain(14u, r.CancelledIds);
            Assert.DoesNotContain(16u, fake.Cancelled);
            Assert.Contains("其他作业均保留", r.Note);
        }

        [Fact]
        public void CancelOwnedJobs_MissingToken_IsUnreliable_AndCancelsNothing()
        {
            var fake = new FakeQueue();
            fake.Jobs.Add(Q(1, "P1", "a.pdf [PP:x]"));
            fake.Jobs.Add(Q(2, "P1", "a.pdf"));
            PrinterQueue.BackendOverride = fake;

            QueueCancelResult r = PrinterQueue.CancelOwnedJobs("P1", "");
            Assert.False(r.OwnershipReliable);
            Assert.Empty(r.CancelledIds);
            Assert.Equal(2, r.KeptUnknownIds.Count);
            Assert.Empty(fake.Cancelled);
            Assert.Contains("缺少本批次归属标识", r.Note);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void CancelOwnedJobs_QueueEnumerationFailure_IsUnreliable_AndCancelsNothing(bool throwInstead)
        {
            var fake = new FakeQueue { EnumerateFails = !throwInstead, ThrowOnEnumerate = throwInstead };
            fake.Jobs.Add(Q(1, "P1", "a.pdf [PP:x]"));
            PrinterQueue.BackendOverride = fake;
            QueueCancelResult r = PrinterQueue.CancelOwnedJobs("P1", "x");
            Assert.False(r.OwnershipReliable);
            Assert.Empty(r.CancelledIds);
            Assert.Empty(fake.Cancelled);
            Assert.False(string.IsNullOrWhiteSpace(r.Note));
        }

        [Fact]
        public void OwnerToken_RoundTrips_AndOnlyRoundTripsCompleteMarkers()
        {
            string doc = PrinterQueue.AttachOwnerToken("合同 (1).pdf", "abc123def456");
            Assert.Equal("合同 (1).pdf [PP:abc123def456]", doc);
            Assert.Equal("abc123def456", PrinterQueue.ExtractOwnerToken(doc));
            Assert.Null(PrinterQueue.ExtractOwnerToken("合同.pdf"));
            Assert.Null(PrinterQueue.ExtractOwnerToken("合同.pdf [PP:]"));
            Assert.Null(PrinterQueue.ExtractOwnerToken("合同.pdf [PP:abc"));
            Assert.Equal("a.pdf", PrinterQueue.AttachOwnerToken("a.pdf", null));
            Assert.Equal("a.pdf", PrinterQueue.AttachOwnerToken("a.pdf", "  "));
        }

        [Fact]
        public void BatchPrinter_PreCancelled_RunSendsNothing_RemainsAllJobs()
        {
            string dir = Path.Combine(Path.GetTempPath(), "PrintPile-D-precancel-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string pdf = Path.Combine(dir, "a.pdf");
                BuildPdf(pdf, 3);
                var jobs = new List<PrintJob>
                {
                    new PrintJob { FilePath = pdf, Kind = DocKind.Pdf, Copies = 1 },
                    new PrintJob { FilePath = pdf, Kind = DocKind.Pdf, Copies = 1 },
                    new PrintJob { FilePath = pdf, Kind = DocKind.Pdf, Copies = 1 },
                };
                int controllersCreated = 0;
                var bp = new BatchPrinter("", new PrintOptions(), l => { }, null, null)
                {
                    CancelRequested = true,
                    ControllerFactory = () => { controllersCreated++; return new FakeController(); }
                };
                PrintRunResult r = bp.Run(jobs);
                Assert.Equal(0, r.Ok);
                Assert.Equal(0, r.Fail);
                Assert.Empty(r.Records);
                Assert.Empty(r.PendingReview);
                Assert.Equal(3, r.Remaining.Count);
                Assert.Equal(0, controllersCreated);   // 未进入任何渲染/提交
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        [Fact]
        public void StopDuringRendering_ACompleted_BPartial_CNotStarted_OnlyCResumes_BPendingReview()
        {
            string dir = Path.Combine(Path.GetTempPath(), "PrintPile-D-stop-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string a = Path.Combine(dir, "A.pdf");
                string b = Path.Combine(dir, "B.pdf");
                string c = Path.Combine(dir, "C.pdf");
                BuildPdf(a, 2);
                BuildPdf(b, 5);
                BuildPdf(c, 2);
                var jobs = new List<PrintJob>
                {
                    new PrintJob { FilePath = a, Kind = DocKind.Pdf, Copies = 1 },
                    new PrintJob { FilePath = b, Kind = DocKind.Pdf, Copies = 1 },
                    new PrintJob { FilePath = c, Kind = DocKind.Pdf, Copies = 1 },
                };
                BatchPrinter bp = null;
                int docIndex = -1;
                var fake = new FakeController();
                fake.OnDocumentStart = () => { docIndex++; };
                fake.CancelOnPage = (pageNo) =>
                {
                    // 第 1 个文件（A）正常完成；第 2 个文件（B）第 2 页开始前触发停止；第 3 个文件不得开始
                    if (docIndex == 1 && pageNo == 2) bp.CancelRequested = true;
                };
                bp = new BatchPrinter("", new PrintOptions(), l => { }, null, null)
                {
                    BatchToken = "batchD",
                    ControllerFactory = () => { fake.ResetPerDocument(); return fake; }
                };

                PrintRunResult r = bp.Run(jobs);

                Assert.Equal(1, r.Ok);                       // A 成功
                Assert.Equal(0, r.Fail);                     // 停止不是失败
                Assert.Single(r.PendingReview);              // B 部分提交待核对
                Assert.Equal("B.pdf", r.PendingReview[0].Name);
                Assert.Single(r.Remaining);                  // 只自动续打 C
                Assert.Equal("C.pdf", r.Remaining[0].Name);
                Assert.Equal(2, r.Records.Count);            // C 未开始，不产生记录
                Assert.Equal(PrintRecordOutcome.Submitted, r.Records[0].Outcome);
                Assert.Equal(PrintRecordOutcome.Partial, r.Records[1].Outcome);
                Assert.False(r.Records[1].Success);
                Assert.Equal(2, fake.DocumentStarts);        // A、B 各启动一次；C 从未开始
                Assert.Equal(2, fake.PagesRenderedForLastDocument);   // B 页码循环到第 2 页前停下
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        [Fact]
        public void StopAfterSubmit_MarksPartial_NotRemaining()
        {
            string dir = Path.Combine(Path.GetTempPath(), "PrintPile-D-after-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string a = Path.Combine(dir, "only.pdf");
                BuildPdf(a, 3);
                BatchPrinter bp = null;
                var fake = new FakeController();
                fake.CancelOnPage = pageNo => { if (pageNo == 2) bp.CancelRequested = true; };
                bp = new BatchPrinter("", new PrintOptions(), l => { }, null, null)
                {
                    BatchToken = "batchE",
                    ControllerFactory = () => { fake.ResetPerDocument(); return fake; }
                };
                PrintRunResult r = bp.Run(new List<PrintJob> { new PrintJob { FilePath = a, Kind = DocKind.Pdf, Copies = 1 } });
                Assert.Equal(0, r.Ok);
                Assert.Single(r.PendingReview);
                Assert.Empty(r.Remaining);
                Assert.Single(r.Records);
                Assert.Equal(PrintRecordOutcome.Partial, r.Records[0].Outcome);
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void StopAtEndPrint_WithOrWithoutControllerError_RequiresReview(bool controllerError)
        {
            string path = Path.Combine(Path.GetTempPath(), "PrintPile-stop-" + Guid.NewGuid().ToString("N") + ".pdf");
            try
            {
                BuildPdf(path, 1);
                var fake = new FakeController();
                var bp = new BatchPrinter("", new PrintOptions(), null, null) { ControllerFactory = () => fake };
                fake.OnDocumentEnd = () =>
                {
                    bp.CancelRequested = true;
                    if (controllerError) throw new InvalidOperationException("模拟撤回后驱动报错");
                };
                var job = new PrintJob { FilePath = path, Kind = DocKind.Pdf, Copies = 1 };
                var result = bp.Run(new[] { job });
                Assert.Equal(1, fake.DocumentStarts);
                Assert.Equal(WatchEngine.WatchTaskOutcome.Unknown, MainWindow.ClassifyWatchOutcome(result));
                Assert.Same(job, Assert.Single(result.PendingReview));
                Assert.Equal(PrintRecordOutcome.Partial, Assert.Single(result.Records).Outcome);
                Assert.Empty(result.Remaining);
                Assert.Equal(0, result.Ok);
                Assert.Equal(0, result.Fail);
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void WithdrawnSubmission_RequiresReview_WithoutReplayingOrChangingOtherRows()
        {
            var coordinator = new BatchCoordinator();
            var batch = coordinator.TryReserve("fake", false);
            var jobs = new[] { new PrintJob(), new PrintJob(), new PrintJob() };
            Assert.True(coordinator.TrySeal(batch, new PrintOptions(), jobs));
            PrinterQueue.BackendOverride = new FakeQueue
            {
                Jobs = { Q(7, "fake", PrinterQueue.AttachOwnerToken("sample.pdf", batch.SpoolToken)) }
            };
            var result = new PrintRunResult
            {
                Ok = 1, Fail = 1, Remaining = { jobs[2] },
                Records = { new PrintRecord { Outcome = PrintRecordOutcome.Failed }, new PrintRecord { Success = true } }
            };
            MainWindow.ReviewStoppedBatch(batch, result, new QueueCancelResult());
            Assert.Equal(1, result.Ok);
            var withdrawn = PrinterQueue.CancelOwnedJobs(batch.Printer, batch.SpoolToken);
            MainWindow.ReviewStoppedBatch(batch, result, withdrawn);
            Assert.Equal(0, result.Ok);
            Assert.Equal(1, result.Fail);
            Assert.Equal(PrintRecordOutcome.Failed, result.Records[0].Outcome);
            Assert.Equal(PrintRecordOutcome.Partial, result.Records[1].Outcome);
            Assert.False(result.Records[1].Success);
            Assert.Same(jobs[1], Assert.Single(result.PendingReview));
            Assert.Same(jobs[2], Assert.Single(result.Remaining));
        }

        [Fact]
        public void Resume_PreparingWithoutStarting_DoesNotLosePausedRows()
        {
            // 只用队列字段和参数合并函数，跳过窗口构造，避免初始化真实打印机与用户设置。
            var window = (MainWindow)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
            var job = new PrintJob { FilePath = "paused.pdf", Kind = DocKind.Pdf, Copies = 1 };
            var paused = new RowVm(job) { RangeText = "5" };
            paused.SetTotalPages(2);
            window.SetRemainingForTest(new List<RowVm> { paused });
            Assert.Same(job, Assert.Single(window.TakeRemainingJobs()));
            Assert.False(MainWindow.IsPrintableRow(paused, new PrintOptions(), out _));
            paused.RangeText = "2";
            Assert.Same(job, Assert.Single(window.TakeRemainingJobs()));
            Assert.True(MainWindow.IsPrintableRow(paused, new PrintOptions(), out _));
            // 保存位置取消，第三次准备仍然只能拿到暂停的那一项。
            Assert.Same(job, Assert.Single(window.TakeRemainingJobs()));
            Assert.Equal("2", job.RangeText);
        }

        [Fact]
        public void RetryMerge_PreservesPausedQueue_RemovesRetryTarget_DeduplicatesInOrder()
        {
            string dir = Path.Combine(Path.GetTempPath(), "PrintPile-D-retry-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string f = Path.Combine(dir, "sample.pdf");
                BuildPdf(f, 1);
                RowVm Make(string name) { var j = new PrintJob { FilePath = Path.Combine(dir, name), Kind = DocKind.Pdf }; return new RowVm(j); }
                RowVm a = Make("A.pdf"), b = Make("B.pdf"), c = Make("C.pdf"), d = Make("D.pdf");
                Assert.Equal(new[] { b, c }, MainWindow.MergeRetryRemaining(new List<RowVm> { b, c }, a, new List<RowVm>()));
                Assert.Equal(new[] { c }, MainWindow.MergeRetryRemaining(new List<RowVm> { b, c }, b, new List<RowVm>()));
                Assert.Equal(new[] { b, c, d }, MainWindow.MergeRetryRemaining(new List<RowVm> { b, c }, a, new List<RowVm> { d, c }));
                Assert.Equal(new[] { a }, MainWindow.MergeRetryRemaining(null, a, new List<RowVm> { a }));
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        [Fact]
        public void WatchOutcome_PendingReviewIsUnknown_NotSubmitted_AndCancelledIsCancelled()
        {
            var job = new PrintJob { FilePath = "x.pdf", Kind = DocKind.Pdf };
            Assert.Equal(WatchEngine.WatchTaskOutcome.Unknown,
                MainWindow.ClassifyWatchOutcome(new PrintRunResult
                {
                    PendingReview = new List<PrintJob> { job },
                    Records = new List<PrintRecord> { new PrintRecord { Name = "x.pdf", Success = false, Outcome = PrintRecordOutcome.Partial } }
                }));
            Assert.Equal(WatchEngine.WatchTaskOutcome.Cancelled,
                MainWindow.ClassifyWatchOutcome(new PrintRunResult
                {
                    Remaining = new List<PrintJob> { job }
                }));
            Assert.Equal(WatchEngine.WatchTaskOutcome.Submitted,
                MainWindow.ClassifyWatchOutcome(new PrintRunResult
                {
                    Ok = 1,
                    Records = new List<PrintRecord> { new PrintRecord { Name = "x.pdf", Success = true, Outcome = PrintRecordOutcome.Submitted } }
                }));
        }

        // ===== 合成 PDF 与模拟 PrintController =====

        private sealed class FakeController : PrintController
        {
            public Action OnDocumentStart;
            public Action OnDocumentEnd;
            public Action<int> CancelOnPage;
            public int DocumentStarts;
            public int PagesRenderedForLastDocument;
            private int _pagesThisDoc;
            private Bitmap _bmp;
            private Graphics _g;

            public void ResetPerDocument() { _pagesThisDoc = 0; }

            public override void OnStartPrint(PrintDocument document, PrintEventArgs e)
            {
                DocumentStarts++;
                _pagesThisDoc = 0;
                OnDocumentStart?.Invoke();
            }

            public override Graphics OnStartPage(PrintDocument document, PrintPageEventArgs e)
            {
                _pagesThisDoc++;
                PagesRenderedForLastDocument = _pagesThisDoc;
                CancelOnPage?.Invoke(_pagesThisDoc);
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

            public override void OnEndPrint(PrintDocument document, PrintEventArgs e) { OnDocumentEnd?.Invoke(); }
        }

        private static void BuildPdf(string path, int pages)
        {
            string content = "BT /F1 12 Tf 72 760 Td (D test) Tj ET\n";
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
