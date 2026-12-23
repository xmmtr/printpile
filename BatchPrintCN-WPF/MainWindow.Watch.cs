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
using System.Windows;

namespace BatchPrintCN
{
    /// <summary>
    /// 72 号令（V1.1.0·F7）：监视引擎 ↔ 主窗口的<b>唯一接缝</b>。
    ///
    /// 设计要点：
    /// ① <b>不新建第二条打印通路</b>——命中文件由这里加进同一个 <c>_rows</c>、走同一套 <c>MergeOverrides → StartWorker</c>，
    ///    与手动"添加文件 + 开始打印"共用执行链路（PrintCore/PrintPlan/OfficeExport 一行未改）；
    /// ② 唯一差别＝<b>跳过 F3 任务规划确认框</b>（那是给人点的，自动任务没人点就会永远卡在确认上）；
    /// ③ 规则绑定的模板<b>落成该行自己的 <see cref="PerFileOverride"/></b>（每项都写值），所以既不碰全局 <c>_options</c>，
    ///    也不会被用户当时界面上的全局参数串改——生效解析仍走既有的 <c>EffectiveOptions.Resolve</c>；
    /// ④ 主窗正忙时由引擎把该文件留在候选表下一拍重试（这里只回 false），不并发第二条打印线程；
    /// ⑤ 打印日志与状态行标注来源＝监视（规则名），历史表结构在 Core 里冻结，本令不加列（来源落在日志与监视页读数）。
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>本轮/上一次由监视带进来的行（供监视页"最近触发"读数与日志对照，不参与打印决策）。</summary>
        private readonly List<string> _watchLog = new List<string>();

        /// <summary>当前由监视触发的批次快照（任务标识＋源文件版本）；只在提交成功后交引擎核对归档。</summary>
        private WatchEngine.WatchTask _watchActiveTask;

        /// <summary>引擎探针：主窗是否忙到不能开始新一轮（确认/运行中的批次、打印中或续打队列还没清空）。</summary>
        internal bool WatchBusyProbe()
        {
            return _batches.IsBusy || _printBusy || (_worker != null && _worker.IsAlive) || (_remaining != null && _remaining.Count > 0);
        }

        /// <summary>
        /// 引擎交来一个稳定文件（<b>必须在 UI 线程上跑</b>——引擎的泵就是 DispatcherTimer，天然满足）。
        /// 返回 Accepted＝已接受并入队（等待打印收尾回调）；Busy＝主窗忙，候选保留下一拍重试；Rejected＝终态拒绝，不归档。
        /// </summary>
        internal WatchEngine.WatchOfferResult WatchFire(WatchEngine.WatchTask task)
        {
            if (task == null || task.Rule == null || string.IsNullOrWhiteSpace(task.Path)) return WatchEngine.WatchOfferResult.Rejected;
            if (WatchBusyProbe()) return WatchEngine.WatchOfferResult.Busy;
            WatchRule rule = task.Rule;
            string path = task.Path;
            PrintBatch batch = null;
            try
            {
                if (!File.Exists(path)) return WatchEngine.WatchOfferResult.Rejected;
                PrintJob job = FileClassifier.CreateJob(path);
                if (job == null) return WatchEngine.WatchOfferResult.Rejected;               // 应用不支持这一类（引擎那边已按类型过滤，这里再兜一次）

                string printer = ResolveWatchPrinter(rule);
                if (string.IsNullOrWhiteSpace(printer) || printer == L("s.MsgNoPrinter"))
                {
                    AppendLog(L("s.WatchNoPrinter") + "（" + WatchRules.DisplayNameOf(rule) + "）");
                    FileLogger.Write("监视：没有可用打印机，「" + Path.GetFileName(path) + "」未打印且未归档");
                    return WatchEngine.WatchOfferResult.Rejected;
                }

                // C（V13）：取得执行权（含确认中的手动批次在内，最多一个活动批次）；拿不到就把候选留给引擎下一拍。
                batch = _batches.TryReserve(printer, true);
                if (batch == null) return WatchEngine.WatchOfferResult.Busy;

                RowVm row = _rows.FirstOrDefault(r => string.Equals(r.Job.FilePath, path, StringComparison.OrdinalIgnoreCase));
                if (row == null) { row = new RowVm(job); row.SetGlobalOptionsHint(_options); _rows.Add(row); }
                else { row.SetStatus("", false); row.SetGlobalOptionsHint(_options); }                                    // 同一路径再次落盘（改名回来/重放）＝复用那一行，不叠第二行

                row.Checked = true;
                row.Override = WatchRules.TemplateToOverride(WatchTemplateOptions(rule));
                _lastError = null;

                MergeOverrides(new List<RowVm> { row });
                List<PrintJob> jobs = new List<PrintJob> { row.Job };
                _records = new List<PrintRecord>();
                _remaining = null;
                _progressTotal = 1; _progressBase = 0; _progDoneRun = 0; _curFileStart = null;
                _fileSeconds.Clear();

                if (!_batches.TrySeal(batch, SnapshotBatchOptions(), jobs))
                {
                    _batches.Release(batch);
                    return WatchEngine.WatchOfferResult.Busy;
                }

                SetControlsBusy(true);
                Progress.Minimum = 0; Progress.Maximum = 1; Progress.Value = 0;
                UpdateProgressText();
                StatusText.Text = L("s.StatusPrinting").Replace("{0}", "1");

                _watchActiveTask = task;
                if (!StartWorker(batch))
                {
                    // 保存位置对话框被取消等：任务没有启动，不记已提交、不归档；引擎按终态拒绝处理。
                    _watchActiveTask = null;
                    AppendLog(L("s.WatchFireFailed") + Path.GetFileName(path));
                    FileLogger.Write("监视：未开始打印（保存位置取消或其他启动前取消），不归档：" + Path.GetFileName(path));
                    return WatchEngine.WatchOfferResult.Rejected;
                }

                string line = L("s.WatchLogFired")
                    .Replace("{0}", Path.GetFileName(path))
                    .Replace("{1}", WatchRules.DisplayNameOf(rule))
                    .Replace("{2}", string.IsNullOrWhiteSpace(rule.TemplateName) ? L("s.WatchFollowGlobal") : rule.TemplateName)
                    .Replace("{3}", printer);
                AppendLog(line);
                FileLogger.Write("监视：接单（来源＝监视：" + WatchRules.DisplayNameOf(rule) + "）→ " + Path.GetFileName(path) + " → 提交到 " + printer);
                lock (_watchLog) { _watchLog.Add(line); if (_watchLog.Count > 200) _watchLog.RemoveAt(0); }

                batch = null;   // 已交给打印线程；收尾由 FinishPrint 释放执行权
                return WatchEngine.WatchOfferResult.Accepted;
            }
            catch (Exception ex)
            {
                _watchActiveTask = null;
                try { SetControlsBusy(false); } catch { }
                AppendLog(L("s.WatchFireFailed") + Path.GetFileName(path) + " → " + ex.Message);
                FileLogger.Write("监视：入队异常（不归档）：" + ex);
                return WatchEngine.WatchOfferResult.Rejected;
            }
            finally
            {
                if (batch != null) _batches.Release(batch);
            }
        }

        /// <summary>把打印收尾结果归类为监视任务结果：只有明确成功提交（无失败、无剩余、含成功记录）才返回 Submitted。</summary>
        internal static WatchEngine.WatchTaskOutcome ClassifyWatchOutcome(PrintRunResult result)
        {
            if (result == null) return WatchEngine.WatchTaskOutcome.Unknown;
            // D（V16）：可能已部分提交＝结果不明，不归档也不自动重打。
            if (result.PendingReview != null && result.PendingReview.Count > 0) return WatchEngine.WatchTaskOutcome.Unknown;
            bool submitted = result.Ok > 0 && result.Fail == 0
                && (result.Remaining == null || result.Remaining.Count == 0)
                && result.Records != null && result.Records.Any(r => r != null && r.Success);
            if (submitted) return WatchEngine.WatchTaskOutcome.Submitted;
            if (result.Fail > 0) return WatchEngine.WatchTaskOutcome.Failed;
            if (result.Remaining != null && result.Remaining.Count > 0)
                return result.Ok > 0 ? WatchEngine.WatchTaskOutcome.Unknown : WatchEngine.WatchTaskOutcome.Cancelled;
            return WatchEngine.WatchTaskOutcome.Unknown;
        }

        /// <summary>
        /// 打印收尾时把监视批次结果交回引擎：只有明确提交成功才允许进入归档核对；
        /// 失败、取消/停止、结果不明分别显示，均不归档。
        /// </summary>
        private void NotifyActiveWatchTask(PrintRunResult result)
        {
            WatchEngine.WatchTask task = _watchActiveTask;
            _watchActiveTask = null;
            if (task == null) return;
            WatchEngine.WatchTaskOutcome outcome = ClassifyWatchOutcome(result);
            string detail = outcome == WatchEngine.WatchTaskOutcome.Failed ? _lastError : null;
            try { WatchEngine.CompleteTask(task.TaskId, task.Identity, outcome, detail); }
            catch (Exception ex) { FileLogger.Write("监视：结果回调异常：" + ex.Message); }
            if (outcome == WatchEngine.WatchTaskOutcome.Failed)
                AppendLog(L("s.WatchPrintFailed").Replace("{0}", Path.GetFileName(task.Path)));
            else if (outcome == WatchEngine.WatchTaskOutcome.Cancelled)
                AppendLog(L("s.WatchPrintCancelled").Replace("{0}", Path.GetFileName(task.Path)));
            else if (outcome == WatchEngine.WatchTaskOutcome.Unknown)
                AppendLog(L("s.WatchPrintUnknown").Replace("{0}", Path.GetFileName(task.Path)));
        }

        /// <summary>规则的目标打印机：写了就用写的，没写就用当前界面选择（回落到上次选择/系统默认）。</summary>
        private string ResolveWatchPrinter(WatchRule rule)
        {
            if (rule != null && !string.IsNullOrWhiteSpace(rule.Printer)) return rule.Printer.Trim();
            string cur = (PrinterBox != null ? PrinterBox.Text : null) ?? "";
            cur = cur.Trim();
            if (cur.Length > 0 && cur != L("s.MsgNoPrinter")) return cur;
            return SettingsService.LastPrinter;
        }

        /// <summary>规则绑定的模板参数（按名从库里取；模板被删了或没绑＝返回 null，这一路就跟随全局，与手动行为一致）。</summary>
        private static PrintOptions WatchTemplateOptions(WatchRule rule)
        {
            if (rule == null || string.IsNullOrWhiteSpace(rule.TemplateName)) return null;
            try
            {
                var hit = SqliteStore.LoadTemplates().FirstOrDefault(t => string.Equals(t.Name, rule.TemplateName.Trim(), StringComparison.Ordinal));
                return hit.Name == null ? null : hit.Options;
            }
            catch { return null; }
        }

        /// <summary>规则集变了 ⇒ 重建监视（监视页的增删改与启停都走这一句）。</summary>
        internal void WatchReapply()
        {
            try { WatchEngine.Apply(WatchRuleStore.Load()); }
            catch (Exception ex) { FileLogger.Write("监视：重建监视失败：" + ex.Message); }
        }

        /// <summary>主窗口 Loaded 时恢复监视（复测点⑤）：把"忙不忙"与"交回队列"两个探针交给引擎，然后按规则集起观察者。
        /// 只在真界面起来；四项自检（App.GateMode）由 <see cref="WatchEngine.StartFromMain"/> 自己挡掉，自检直接调 Apply。</summary>
        private void StartWatchFromMain()
        {
            try
            {
                WatchEngine.StartFromMain(WatchBusyProbe, WatchFire);
                int n = WatchEngine.TrackedRuleCount;
                if (n > 0) AppendLog(L("s.WatchStarted").Replace("{0}", n.ToString()));
            }
            catch (Exception ex) { FileLogger.Write("监视：启动恢复失败：" + ex.Message); }
        }

        /// <summary>监视页删除规则后在主窗日志说一句（AppendLog 本体是私有的，这里给监视页开一个口子）。</summary>
        internal void AppendWatchLog(string line) { AppendLog(line); }


        /// <summary>监视页"最近触发"读数（最多回 20 条，新→旧）。</summary>
        internal List<string> WatchRecentForTest(int max = 20)
        {
            lock (_watchLog)
            {
                return _watchLog.Skip(Math.Max(0, _watchLog.Count - max)).Reverse().ToList();
            }
        }
    }
}
