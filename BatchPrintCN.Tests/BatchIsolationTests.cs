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
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BatchPrintCN;
using Xunit;

namespace BatchPrintCN.Tests
{
    /// <summary>
    /// C（V13）回归：手动确认期间保留执行权，监视候选不丢失；目标打印机/参数按批次固定；
    /// 确认、取消、修改设置后返回、异常退出四条交错路径都只产生一个活动批次并在退出时释放执行权。
    /// 全部为合成任务与模拟回调，不启动真实打印、不创建真实窗口。
    /// </summary>
    public sealed class BatchIsolationTests
    {
        private const string PrinterA = "Manual-Printer-A";
        private const string PrinterB = "Watch-Printer-B";

        private static PrintJob Job(string name)
        {
            return new PrintJob
            {
                FilePath = Path.Combine(Path.GetTempPath(), "PrintPile-V13-" + (name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? name : name + ".pdf")),
                Kind = DocKind.Pdf,
                Copies = 1,
                RangeText = ""
            };
        }

        private sealed class WatchHarness : IDisposable
        {
            private readonly Func<string> _oldStore;
            public readonly string Root;
            public readonly string Dir;
            public readonly WatchRule Rule;
            public readonly BatchCoordinator Coordinator;
            public DateTime Now = new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Local);
            public readonly List<WatchEngine.WatchTask> Offers = new List<WatchEngine.WatchTask>();
            public readonly List<WatchEngine.WatchTask> Accepted = new List<WatchEngine.WatchTask>();
            public readonly List<WatchEngine.WatchTask> Deferred = new List<WatchEngine.WatchTask>();
            public readonly List<WatchEngine.WatchTask> Rejected = new List<WatchEngine.WatchTask>();
            public readonly List<PrintBatch> WatchBatches = new List<PrintBatch>();

            public WatchHarness()
            {
                TestPaths.Init();
                Root = Path.Combine(Path.GetTempPath(), "PrintPile-V13-" + Guid.NewGuid().ToString("N"));
                Dir = Path.Combine(Root, "watch");
                Directory.CreateDirectory(Dir);
                _oldStore = WatchRuleStore.PathOverride;
                WatchEngine.ResetForTest();
                WatchEngine.WatchersDisabledForTest = true;
                WatchRuleStore.PathOverride = () => Path.Combine(Root, "watch-rules.json");
                Coordinator = new BatchCoordinator();

                Rule = WatchRule.New(Dir);
                Rule.Name = "V13 规则";
                Rule.Types = "*.txt";
                Rule.Printer = PrinterB;
                Rule.MoveAfterPrint = false;

                WatchEngine.Clock = () => Now;
                WatchEngine.Busy = () => Coordinator.IsBusy;
                WatchEngine.Fire = task => SimulateMainWindowWatchFire(task);
                WatchRuleStore.Save(new List<WatchRule> { Rule });
            }

            // 模拟 MainWindow.WatchFire：先探忙，再向同一协调器申请执行权；拿不到返回 Busy，引擎保留候选。
            private WatchEngine.WatchOfferResult SimulateMainWindowWatchFire(WatchEngine.WatchTask task)
            {
                Offers.Add(task);
                if (Coordinator.IsBusy) { Deferred.Add(task); return WatchEngine.WatchOfferResult.Busy; }
                PrintBatch b = Coordinator.TryReserve(task.Rule.Printer, true);
                if (b == null) { Deferred.Add(task); return WatchEngine.WatchOfferResult.Busy; }
                if (!Coordinator.TrySeal(b, new PrintOptions(), new[] { Job(Path.GetFileName(task.Path)) }))
                {
                    Coordinator.Release(b);
                    return WatchEngine.WatchOfferResult.Busy;
                }
                var list = new List<PrintJob> { Job(Path.GetFileName(task.Path)) };
                b = null;   // 保留租约，模拟运行中的监视批次（收尾时由协调器释放）
                // 重新取得当前活动批次记录（只用于断言）
                WatchBatches.Add(Coordinator.Active);
                Accepted.Add(task);
                return WatchEngine.WatchOfferResult.Accepted;
            }

            public string Write(string relative)
            {
                string p = Path.Combine(Dir, relative);
                File.WriteAllText(p, "synthetic V13 fixture");
                return p;
            }

            public void ScanAndPump()
            {
                WatchEngine.RescanNow();
                Now = Now.AddSeconds(1);
                WatchEngine.Pump();
            }

            public void Dispose()
            {
                WatchEngine.ResetForTest();
                WatchEngine.Stop();
                WatchRuleStore.PathOverride = _oldStore;
                try { if (Directory.Exists(Root)) Directory.Delete(Root, true); } catch { }
            }
        }

        [Fact]
        public async Task Confirm_ManualSitsAtDialog_WatchGetsBusyAndStaysPending_ThenTargetsStaySeparate()
        {
            using (var wh = new WatchHarness())
            {
                wh.Write("manual-watch-target.txt");
                var manualJobs = new List<PrintJob> { Job("manual-a.pdf") };
                bool watchPendingAtConfirm = false;
                PrintBatch manual = null;

                manual = await ManualBatchFlow.ReserveAndConfirmAsync(
                    wh.Coordinator, PrinterA,
                    async () =>
                    {
                        // 手动批次停在确认框：此时目标为 B 的监视文件到达并尝试接单
                        wh.ScanAndPump();
                        watchPendingAtConfirm = wh.Accepted.Count == 0
                            && wh.Offers.Count == 0
                            && WatchEngine.PendingCount(wh.Rule.Id) == 1;
                        await Task.Yield();
                        return true;
                    },
                    () => new PrintOptions { Duplex = DuplexMode.LongEdge },
                    () => manualJobs);

                Assert.NotNull(manual);
                Assert.True(watchPendingAtConfirm, "确认期间监视必须拿到 Busy 且候选保留");
                Assert.Equal(PrinterA, manual.Printer);
                Assert.Equal(PrinterA, wh.Coordinator.Active.Printer);
                Assert.Single(manual.Jobs);
                Assert.EndsWith("manual-a.pdf", Path.GetFileName(manual.Jobs[0].FilePath), StringComparison.OrdinalIgnoreCase);

                // 确认后批次运行中：再次扫描仍不能并行启动第二个批次（监视入口只拿到忙，候选仍在）
                wh.ScanAndPump();
                Assert.Empty(wh.Accepted);
                Assert.Empty(wh.Offers);
                Assert.Equal(1, WatchEngine.PendingCount(wh.Rule.Id));

                // 手动批次收尾释放执行权：监视候选下一拍被接单，且目标固定为规则打印机 B
                Assert.True(wh.Coordinator.Release(manual));
                wh.ScanAndPump();
                Assert.Single(wh.Accepted);
                Assert.Equal(PrinterB, wh.Coordinator.Active.Printer);
                Assert.True(wh.Coordinator.Active.IsWatch);
                Assert.Equal(PrinterB, wh.WatchBatches.Single().Printer);
                Assert.Equal(0, WatchEngine.PendingCount(wh.Rule.Id));
            }
        }

        [Fact]
        public async Task Cancel_ReleasesExecution_ManualSubmitsZero_WatchCandidateContinues()
        {
            using (var wh = new WatchHarness())
            {
                wh.Write("after-cancel.txt");
                List<PrintJob> started = new List<PrintJob>();
                PrintBatch manual = await ManualBatchFlow.ReserveAndConfirmAsync(
                    wh.Coordinator, PrinterA,
                    async () =>
                    {
                        wh.ScanAndPump();
                        Assert.Equal(1, WatchEngine.PendingCount(wh.Rule.Id));
                        await Task.Yield();
                        return false;   // 用户在确认框点取消
                    },
                    () => new PrintOptions(),
                    () => new List<PrintJob> { Job("cancel-a.pdf") });

                Assert.Null(manual);
                Assert.False(wh.Coordinator.IsBusy);
                Assert.Empty(started);
                Assert.Empty(wh.Accepted);

                // 执行权已释放：监视候选下一拍可接单，目标为 B
                wh.ScanAndPump();
                Assert.Single(wh.Accepted);
                Assert.Equal(PrinterB, wh.Coordinator.Active.Printer);
                Assert.Equal(0, WatchEngine.PendingCount(wh.Rule.Id));
            }
        }

        [Fact]
        public async Task ModifySettingsThenConfirm_PrinterStaysManualA_OptionsSnapshotIncludesEdits_NotLaterChanges()
        {
            using (var wh = new WatchHarness())
            {
                wh.Write("settings-watch.txt");
                var workingOptions = new PrintOptions { Duplex = DuplexMode.Simplex, PaperDisplayName = "A4" };
                var jobs = new List<PrintJob> { Job("settings-a.pdf") };
                int settingsOpens = 0;
                PrintBatch manual = await ManualBatchFlow.ReserveAndConfirmAsync(
                    wh.Coordinator, PrinterA,
                    async () =>
                    {
                        // 第一步：选择「修改设置」再返回，打印设置被改为双面 + Legal
                        wh.ScanAndPump();   // 监视候选在确认期间被 Busy 挡住
                        Assert.Empty(wh.Accepted);
                        settingsOpens++;
                        workingOptions.Duplex = DuplexMode.LongEdge;
                        workingOptions.PaperDisplayName = "Legal";
                        // 回到规划框：确认前再次尝试监视，仍然只能 Busy
                        wh.ScanAndPump();
                        Assert.Empty(wh.Accepted);
                        await Task.Yield();
                        return true;   // 最终确认
                    },
                    () => workingOptions.Clone(),
                    () => jobs);

                Assert.NotNull(manual);
                Assert.Equal(1, settingsOpens);
                Assert.Equal(PrinterA, manual.Printer);
                Assert.Equal(DuplexMode.LongEdge, manual.Options.Duplex);
                Assert.Equal("Legal", manual.Options.PaperDisplayName);

                // 确认后的全局设置再变化，不影响已固定批次
                workingOptions.Duplex = DuplexMode.ShortEdge;
                workingOptions.PaperDisplayName = "A5";
                Assert.Equal(DuplexMode.LongEdge, manual.Options.Duplex);
                Assert.Equal("Legal", manual.Options.PaperDisplayName);

                // 任务列表是快照副本：之后追加任务不改变本批
                jobs.Add(Job("late.pdf"));
                Assert.Single(manual.Jobs);

                wh.Coordinator.Release(manual);
                wh.ScanAndPump();
                Assert.Single(wh.Accepted);
                Assert.Equal(PrinterB, wh.Coordinator.Active.Printer);
            }
        }

        [Fact]
        public async Task ExceptionDuringConfirm_ReleasesExecution_NextManualAndWatchCanProceed()
        {
            using (var wh = new WatchHarness())
            {
                wh.Write("after-exception.txt");
                Exception captured = null;
                PrintBatch failed = await ManualBatchFlow.ReserveAndConfirmAsync(
                    wh.Coordinator, PrinterA,
                    async () =>
                    {
                        wh.ScanAndPump();
                        await Task.Yield();
                        throw new InvalidOperationException("模拟确认对话框异常");
                    },
                    () => new PrintOptions(),
                    () => new List<PrintJob> { Job("boom.pdf") },
                    ex => captured = ex);

                Assert.Null(failed);
                Assert.NotNull(captured);
                Assert.Contains("模拟确认对话框异常", captured.Message);
                Assert.False(wh.Coordinator.IsBusy);
                Assert.Empty(wh.Accepted);

                // 异常退出后监视候选可继续
                wh.ScanAndPump();
                Assert.Single(wh.Accepted);
                Assert.Equal(PrinterB, wh.Coordinator.Active.Printer);
                wh.Coordinator.Release(wh.Coordinator.Active);

                // 后续手动批次也能重新取得执行权
                PrintBatch next = await ManualBatchFlow.ReserveAndConfirmAsync(
                    wh.Coordinator, PrinterA,
                    () => Task.FromResult(true),
                    () => new PrintOptions(),
                    () => new List<PrintJob> { Job("next.pdf") });
                Assert.NotNull(next);
                Assert.Equal(PrinterA, next.Printer);
                Assert.True(wh.Coordinator.Release(next));
            }
        }

        [Fact]
        public void Coordinator_NeverAllowsTwoActiveBatches_AndOnlyOwnerReleases()
        {
            var c = new BatchCoordinator();
            PrintBatch first = c.TryReserve(PrinterA, false);
            Assert.NotNull(first);
            Assert.Null(c.TryReserve(PrinterB, true));
            Assert.Null(c.TryReserve(PrinterA, false));
            Assert.True(c.IsBusy);

            var foreign = new PrintBatch("X", false);
            Assert.False(c.Release(foreign));       // 非持有者不能释放
            Assert.True(c.IsBusy);
            Assert.True(c.TrySeal(first, new PrintOptions(), new[] { Job("one.pdf") }));
            Assert.True(c.Release(first));
            Assert.False(c.IsBusy);
            Assert.NotNull(c.TryReserve(PrinterB, true));
        }

        [Fact]
        public void WatchFirePath_BusyProbeIncludesConfirmReservation_NotJustWorkerAndPrintBusy()
        {
            // 主窗口 WatchBusyProbe 的口径：批次协调器忙（含确认框阶段）即视为忙，而不是只看 worker/打印锁。
            var c = new BatchCoordinator();
            Assert.False(c.IsBusy);
            PrintBatch reserved = c.TryReserve(PrinterA, false);
            Assert.True(c.IsBusy);
            // 模拟 WatchFire 的“拿不到租约 → Busy”
            Assert.Null(c.TryReserve(PrinterB, true));
            c.Release(reserved);
            Assert.False(c.IsBusy);
            Assert.NotNull(c.TryReserve(PrinterB, true));
        }
    }
}
