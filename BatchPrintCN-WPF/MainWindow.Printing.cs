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
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Printing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

using System.Windows.Input;
using Microsoft.Win32;

namespace BatchPrintCN
{

    // V4.2.3 M4 拆分：打印机选择、开始/继续/停止/重试、任务规划衔接、队列轮询、完成统计与 CSV 导出（原样搬移）。
    public partial class MainWindow
    {
        private void OnRefresh(object sender, RoutedEventArgs e) { LoadPrinters(); }

        // F15（V4.3）：打印机选择持久化（设置页「打印机」分组与主页共用同一 settings 键，双向同步）
        private void OnPrinterChanged(object sender, SelectionChangedEventArgs e)
        {
            if (PrinterBox == null) return;
            string p = PrinterBox.SelectedItem as string;
            if (!string.IsNullOrWhiteSpace(p) && p != L("s.MsgNoPrinter")) SettingsService.SetLastPrinter(p);
        }

        /// <summary>F15：设置页改了打印机 → 主页下拉跟随（事件来自 SettingsService.LastPrinterChanged）。</summary>
        private void OnLastPrinterChanged()
        {
            string p = SettingsService.LastPrinter;
            if (string.IsNullOrEmpty(p) || PrinterBox == null) return;
            if (PrinterBox.Items.Contains(p) && PrinterBox.Text != p) PrinterBox.SelectedItem = p;
        }

        private async void OnPrintSetup(object sender, RoutedEventArgs e) { await OpenPrintSettingsAsync(); }

        /// <summary>V4.2：打开打印设置（U2-4 起为 ContentDialog，模板套用/保存也在弹窗内），确定后记录最近套用的模板名。
        /// F6（V4.3）：把当前所选打印机传入面板，用于枚举 PaperSources（纸盒下拉）。</summary>
        private async System.Threading.Tasks.Task OpenPrintSettingsAsync()
        {
            var (applied, templateName) = await PrintSettingsPanel.ShowAsync(_options, (PrinterBox.Text ?? "").Trim());
            if (!applied) return;
            _templateName = templateName;
            foreach (RowVm r in _rows) r.SetGlobalOptionsHint(_options);   // E：全局设置变化后列表页序提示同步
            UpdateStatus();
            AppendLog(L("s.PrintSettingsUpdated") + _options.Summary()
                + (string.IsNullOrEmpty(_templateName) ? "" : "（" + L("s.TemplateLabel") + _templateName + "）"));
        }

        // C（V13）：执行权租约与当前运行批次。同一时刻最多一个活动批次（含停在确认框的手动批次）。
        private readonly BatchCoordinator _batches = new BatchCoordinator();
        private PrintBatch _runningBatch;
        private volatile bool _stopRequested;
        private QueueCancelResult _queueCancellation;
        // D（V16）：暂停队列未清时点单项重试——记录原待办与进度，收尾时合并恢复，不能被单文件结果覆盖。
        private List<RowVm> _retrySavedRemaining;
        private RowVm _retryRow;
        private int _retrySavedProgressTotal;
        private int _retrySavedProgressBase;
        internal BatchCoordinator BatchesForTest { get { return _batches; } }

        /// <summary>C（V13）：创建本批次独立的参数快照（含运行时注入项），与之后共享的界面选择隔离。</summary>
        private PrintOptions SnapshotBatchOptions()
        {
            var clone = _options.Clone();
            clone.KeepConvertedPdf = SettingsService.KeepConvertedPdf;
            clone.ConvertOutputDirectory = SettingsService.ConvertOutputDirectory;
            clone.PrintoutDirectory = SettingsService.PrintoutDirectory;
            return clone;
        }

        private async void OnStart(object sender, RoutedEventArgs e)
        {
            if (_worker != null && _worker.IsAlive) return;

            string printer = (PrinterBox.Text ?? "").Trim();
            if (printer == L("s.MsgNoPrinter") || printer.Length == 0) { MessageBox.Show(this, L("s.MsgNoPrinter"), L("s.Warning"), MessageBoxButton.OK, MessageBoxImage.Warning); return; }

            bool resume = _remaining != null && _remaining.Count > 0;
            List<PrintJob> preparedJobs = null;
            PrintBatch batch = null;
            try
            {
                // C（V13）：打开确认框前先保留执行权——确认期间到达的监视任务只能拿到 Busy，候选留在引擎里。
                batch = await ManualBatchFlow.ReserveAndConfirmAsync(
                    _batches, printer,
                    async () =>
                    {
                        _lastError = null;
                        if (resume)
                        {
                            // R2：继续打印剩余文件（跳过已完成，不重复）
                            // D（V16）：续打只按剩余行重新合并参数，目标打印机固定为本次选定值。
                            List<RowVm> resumeRows = new List<RowVm>(_remaining ?? new List<RowVm>());
                            TakeRemainingJobs();
                            if (_records == null) _records = new List<PrintRecord>();
                            preparedJobs = FilterPrintableRows(resumeRows);
                            if (preparedJobs.Count == 0)
                            {
                                AppendLog(L("s.LogNoPrintableAll"));
                                if (IsVisible) MessageBox.Show(this, L("s.MsgNoPrintable"), L("s.Hint"), MessageBoxButton.OK, MessageBoxImage.Information);
                                return false;
                            }
                            return true;
                        }
                        if (_rows.Count == 0) { MessageBox.Show(this, L("s.MsgNoFiles"), L("s.Hint"), MessageBoxButton.OK, MessageBoxImage.Information); return false; }
                        // F13：只处理勾选文件；未勾选行标「已跳过」并记日志
                        var checkedRows = _rows.Where(r => r.Checked).ToList();
                        var skippedRows = _rows.Where(r => !r.Checked).ToList();
                        foreach (RowVm r in skippedRows) r.SetStatus(L("s.StatusSkipped"), false);
                        if (checkedRows.Count == 0) { MessageBox.Show(this, L("s.MsgNoChecked"), L("s.Hint"), MessageBoxButton.OK, MessageBoxImage.Information); return false; }
                        if (skippedRows.Count > 0) AppendLog(L("s.LogSkipped").Replace("{0}", skippedRows.Count.ToString()));
                        MergeOverrides(checkedRows);
                        _records = new List<PrintRecord>();

                        // F5（V4.4）：日志留痕"这一批里几个文件用了自己的参数"
                        int customCount = checkedRows.Count(r => r.IsCustom);
                        if (customCount > 0) AppendLog(L("s.LogCustom").Replace("{0}", customCount.ToString()));

                        // 修整20（五批）：新开一轮 → 失败计数与耗时样本清零（停止→继续 走上面那条分支，样本要累计）
                        _progFailTotal = 0;
                        _fileSeconds.Clear();

                        // F3：任务规划确认（U2-6 起为 ContentDialog）；修整4：「修改设置」改完回到规划框，取消/确认才离开
                        // V4.7 拆分1：F7 监视自动开始已移出，开始打印一律走这张规划确认框——与 V4.4 行为一致。
                        if (!await ConfirmPlanAsync(checkedRows, printer)) return false;
                        // E（V17/V18）：确认后按最终参数再判一次；无可打印页的行明示原因并跳过，不提交该文件。
                        MergeOverrides(checkedRows);
                        preparedJobs = FilterPrintableRows(checkedRows);
                        if (preparedJobs.Count == 0)
                        {
                            AppendLog(L("s.LogNoPrintableAll"));
                            if (IsVisible) MessageBox.Show(this, L("s.MsgNoPrintable"), L("s.Hint"), MessageBoxButton.OK, MessageBoxImage.Information);
                            return false;
                        }
                        // 修整6（V4.4）：进度条分母 = 本批实际提交的文件数
                        _progressTotal = preparedJobs.Count;
                        _progressBase = 0;
                        return true;
                    },
                    SnapshotBatchOptions,
                    () => preparedJobs,
                    ex =>
                    {
                        AppendLog(L("s.Error") + ": " + ex.Message);
                        try { if (_printBusy) SetControlsBusy(false); } catch { }
                    });
                if (batch == null) return;
                _lastPrinter = printer;
                SetControlsBusy(true);
                Progress.Minimum = _progressBase;
                Progress.Maximum = _progressTotal;
                Progress.Value = _progressBase;
                _progDoneRun = 0; _curFileStart = null;   // 修整20：引擎的 done 每轮从 0 重数，分子靠 _progressBase 续
                UpdateProgressText();
                StatusText.Text = L("s.StatusPrinting").Replace("{0}", batch.Jobs.Count.ToString());
                if (!StartWorker(batch)) _batches.Release(batch);
                else if (resume) _remaining = null;   // 校验、保存位置及线程启动均成功后，续打任务才由工作线程接手。
            }
            catch (Exception ex)
            {
                if (batch != null) _batches.Release(batch);
                AppendLog(L("s.Error") + ": " + ex.Message);
                try { if (_printBusy) SetControlsBusy(false); } catch { }
            }
        }

        internal static PagePlanResult ImagePlan()
        {
            return new PagePlanResult
            {
                TotalPages = 1,
                Sequence = new[] { 0 },
                SourcePages = new[] { 0 },
                Status = PagePlanStatus.Ok,
                ParsedCount = 1,
                ValidCount = 1,
                PrintableCount = 1
            };
        }

        /// <summary>E（V17/V18）：判定该行当前参数是否有可打印页。总页数未知（Office 未转换）返回 true，由引擎转换后判定。</summary>
        internal static bool IsPrintableRow(RowVm r, PrintOptions global, out PagePlanResult plan)
        {
            plan = null;
            if (r == null || r.Job == null) return false;
            if (r.Job.Kind == DocKind.Image) { plan = ImagePlan(); return true; }   // 图片按单页逻辑直出
            if (r.PageTotal <= 0) return true;
            PrintOptions eff = EffectiveOptions.Resolve(global ?? new PrintOptions(), r.Override);
            plan = PrintPlan.Resolve(r.PageTotal, r.EffectiveRangeText, null, eff);
            return plan.Status == PagePlanStatus.Ok;
        }

        /// <summary>E：列表/预览/确认/执行共用的行级页序解析（总页数未知返回 null）。</summary>
        internal PagePlanResult RowPlanFor(RowVm r, PrintOptions global = null)
        {
            IsPrintableRow(r, global ?? _options, out PagePlanResult plan);
            return plan;
        }

        /// <summary>E（V17/V18）：过滤出可打印行；无有效页的行标黄并写明不会提交，留在列表等用户修正或跳过。</summary>
        internal List<PrintJob> FilterPrintableRows(List<RowVm> rows)
        {
            var jobs = new List<PrintJob>();
            foreach (RowVm r in rows)
            {
                if (IsPrintableRow(r, _options, out PagePlanResult plan)) { jobs.Add(r.Job); continue; }
                string reason = plan != null && plan.Status == PagePlanStatus.EmptyRangeInvalid
                    ? L("s.StatusNoPrintable") : L("s.StatusNoPrintableFiltered");
                r.SetStatus(reason, false, RowStatusKind.RangeInvalid);
                AppendLog(L("s.LogNoPrintable").Replace("{0}", r.Name));
            }
            return jobs;
        }

        /// <summary>F5（V4.4）+ 断言盲区①：把「列表列的份数/页码」与「该行逐文件覆盖」合并进 job。
        /// 开始打印 / 重试 / 续打三条路径共用这一段（唯一真相，B-2 口径：份数与页码只在列表列录入）。</summary>
        internal void MergeOverrides(List<RowVm> rows)
        {
            foreach (RowVm r in rows)
            {
                r.Job.Copies = r.EffectiveCopies;
                r.Job.RangeText = r.EffectiveRangeText;
                r.Job.PageIndexes = null;
                r.Job.Override = r.Override;
                r.SetStatus("", false);
            }
        }

        /// <summary>修整1/B-1（V4.4）：取出停止时剩余的行 → 按各行"当前"参数重新合并 → 续打任务列表。
        /// 修整6：同时把进度基线接回停止处的值。仅准备，尚未启动时保留原队列。</summary>
        internal List<PrintJob> TakeRemainingJobs()
        {
            var rows = _remaining ?? new List<RowVm>();
            MergeOverrides(rows);
            if (_progressTotal < rows.Count) { _progressTotal = rows.Count; _progressBase = 0; }
            else _progressBase = _progressTotal - rows.Count;
            return rows.Select(r => r.Job).ToList();
        }

        internal enum PlanStep { Abort, Start, ShowSettingsThenPlan }

        internal static PlanStep NextPlanStep(TaskPlanOutcome outcome)
        {
            if (outcome == TaskPlanOutcome.Confirmed) return PlanStep.Start;
            if (outcome == TaskPlanOutcome.ModifySettings) return PlanStep.ShowSettingsThenPlan;
            return PlanStep.Abort;
        }

        /// <summary>
        /// 修整4（V4.4）：任务规划确认循环——「修改设置」→ 打印设置弹窗 → 关闭后**回到规划框**
        /// （设置没改＝原规划原样再显示；改了＝按新参数重新规划后显示）；只有用户在规划框点「取消」或「确认打印」才离开。
        /// showPlan / openSettings 可注入（自检用假实现走同一段控制流，真机用默认的真实弹窗）。
        /// </summary>
        internal async System.Threading.Tasks.Task<bool> ConfirmPlanAsync(List<RowVm> rows, string printer,
            System.Func<List<TaskPlanGroup>, System.Threading.Tasks.Task<TaskPlanOutcome>> showPlan = null,
            System.Func<System.Threading.Tasks.Task> openSettings = null)
        {
            if (showPlan == null)
            {
                showPlan = groups => TaskPlanPanel.ShowPlanAsync(this, groups, PlanSummary(rows, groups), _options.Summary(), _templateName);
            }
            if (openSettings == null) openSettings = OpenPrintSettingsAsync;

            for (; ; )
            {
                List<TaskPlanGroup> groups = BuildTaskPlan(rows, printer);
                var outcome = await showPlan(groups);
                switch (NextPlanStep(outcome))
                {
                    case PlanStep.Start: return true;
                    case PlanStep.ShowSettingsThenPlan: await openSettings(); break;   // 回到循环顶部 = 再次显示规划框
                    default: return false;   // 取消 / Esc：用户明确放弃，回主页
                }
            }
        }

        private string PlanSummary(List<RowVm> rows, List<TaskPlanGroup> groups)
        {
            string text = L("s.TaskPlanSummary").Replace("{0}", rows.Count.ToString()).Replace("{1}", groups.Count.ToString());
            int noPages = rows.Count(r =>
            {
                PagePlanResult p = RowPlanFor(r);
                return p != null && p.Status != PagePlanStatus.Ok;
            });
            if (noPages > 0) text += " " + L("s.PlanNoPrintableCountFmt").Replace("{0}", noPages.ToString());
            return text;
        }

        // F3：任务规划——参数（份数/页码范围/打印设置）相同的文件合并为同一任务，不同的拆分
        // F5（V4.4）：分组键改用「每个文件的生效参数」（全局打印设置 + 该行逐文件覆盖解析后的结果），
        //             自定义了不同参数的文件自动拆成不同任务；组头展示生效参数并标注自定义了哪些项。
        internal List<TaskPlanGroup> BuildTaskPlan(List<RowVm> rows, string printer)
        {
            var groups = new List<TaskPlanGroup>();
            var map = new Dictionary<string, TaskPlanGroup>();
            foreach (RowVm r in rows)
            {
                PrintOptions eff = EffectiveOptions.Resolve(_options, r.Override);
                string custom = CustomMark(r.Override);
                PagePlanResult rowPlan = RowPlanFor(r, _options);
                bool noPages = rowPlan != null && rowPlan.Status != PagePlanStatus.Ok;
                string key = r.Job.Copies + "|" + (r.Job.RangeText ?? "") + "|" + eff.Summary() + "|" + custom + "|" + (noPages ? "none" : "ok");
                if (!map.TryGetValue(key, out TaskPlanGroup g))
                {
                    g = new TaskPlanGroup
                    {
                        Key = key,
                        Header = printer + " · 份数 " + r.Job.Copies + " · " + eff.Summary()
                            + (string.IsNullOrEmpty(r.Job.RangeText) ? "" : " · 页码 " + r.Job.RangeText)
                            + (custom.Length == 0 ? "" : " · " + custom)
                            + (noPages ? " · ⚠ " + L("s.PlanNoPrintable") : "")
                    };
                    map[key] = g;
                    groups.Add(g);
                }
                g.Files.Add(r.Name + (noPages ? " ⚠" : ""));
                g.Jobs.Add(r.Job);
            }
            return groups;
        }

        /// <summary>F5（V4.4）：规划窗组头的"自定义"标注（字段名走资源键，中英都跟界面语言）。</summary>
        internal string CustomMark(PerFileOverride ov)
        {
            if (ov == null || !ov.HasAny) return "";
            return L("s.PlanCustomFields").Replace("{0}", string.Join(L("s.ListSep"), ov.CustomFields(L)));
        }

        private string _printoutDirThisRun;   // v1.2.2 功能（2026-11-13）：本批询问选定的保存目录（null=未询问/用默认）

        /// <summary>v1.2.2 功能（2026-11-13 老板需求）：打印到「Microsoft Print to PDF」前询问保存位置（每批一次）。
        /// 非虚拟打印机或设置页关了「打印前询问保存位置」时直接放行；返回 false＝用户取消（整批不打印）。
        /// 监视自动打印从后台线程进来，挂起等待用户选择（与"每次询问"语义一致）。</summary>
        private bool EnsurePrintoutLocation(string printer, out string printoutDirectory)
        {
            _printoutDirThisRun = null;
            printoutDirectory = SettingsService.PrintoutDirectory;
            if (string.IsNullOrEmpty(printer) || printer.IndexOf("Microsoft Print to PDF", StringComparison.OrdinalIgnoreCase) < 0) return true;
            if (!SettingsService.AskPrintoutEveryTime) return true;
            bool ok;
            if (!Dispatcher.CheckAccess())
            {
                ok = false;
                Dispatcher.Invoke(new Action(() => ok = AskPrintoutLocationNow()));
            }
            else ok = AskPrintoutLocationNow();
            if (!ok) return false;
            printoutDirectory = _printoutDirThisRun ?? SettingsService.PrintoutDirectory;
            return true;
        }

        private bool AskPrintoutLocationNow()
        {
            var dlg = new SaveLocationDialog(L("s.SaveLocTitle"), SettingsService.PrintoutDirectory,
                L("s.SaveLocBrowse"), L("s.SaveLocDontAsk"), L("s.SaveLocNote")) { Owner = this };
            if (dlg.ShowDialog() != true)
            {
                AppendLog(L("s.SaveLocCancelled"));
                return false;
            }
            _printoutDirThisRun = dlg.SelectedPath;
            if (dlg.DontAskAgain)
            {
                // 勾「每次不询问」：记住默认目录＋关掉询问（与设置页开关同一份持久化键）
                SettingsService.SetAskPrintoutEveryTime(false);
                SettingsService.SetPrintoutDirectory(dlg.SelectedPath);
            }
            return true;
        }

        /// <summary>C（V13）：只接受已固定打印机、任务和参数快照的批次；线程内不再读取共享的 _lastPrinter/_options。</summary>
        internal bool StartWorker(PrintBatch batch)
        {
            if (batch == null || batch.Options == null || batch.Jobs == null) return false;
            string printer = batch.Printer;
            if (string.IsNullOrWhiteSpace(printer))
            {
                SetControlsBusy(false);
                return false;
            }
            // v1.2.2 功能（2026-11-13）：虚拟打印机保存位置询问放在开线程前（UI 线程/监视线程经 Dispatcher 归位）。
            // 取消＝整批不打印：撤忙碌态、状态回就绪，并记日志。
            string printoutDir;
            if (!EnsurePrintoutLocation(printer, out printoutDir))
            {
                SetControlsBusy(false);
                StatusText.Text = L("s.StatusReady").Replace("{0}", _rows.Count.ToString());
                return false;
            }
            // 本批固定参数快照：落盘目录只改这份副本，不回写共享 _options。
            batch.Options.PrintoutDirectory = printoutDir;
            PrintOptions options = batch.Options;
            List<PrintJob> jobs = batch.Jobs.ToList();
            _lastPrinter = printer;   // 仅用于队列轮询显示；本批实际目标始终走局部 printer
            _runningBatch = batch;
            _stopRequested = false;
            _queueCancellation = null;
            _worker = new Thread(() =>
            {
                // M5：加密 PDF 需要密码时，回 UI 线程弹窗输入（Dispatcher.Invoke 阻塞等待用户输入）
                Func<string, string> askPwd = file =>
                {
                    string result = null;
                    try
                    {
                        Dispatcher.Invoke(new Action(() =>
                        {
                            var win = new PdfPasswordWindow(Path.GetFileName(file), L("s.PdfPasswordHint"));
                            win.Owner = this;
                            result = win.ShowDialog() == true ? win.Password : null;
                        }));
                    }
                    catch { }
                    return result;
                };

                var printerObj = new BatchPrinter(printer, options, line => AppendLog(line), done =>
                    // 修整6（V4.4）：整个打印项目一条进度——分子 = 停止前已完成(_progressBase) + 本轮已完成
                    // 修整20（五批）：同一个 done 值也喂给进度文本（条与「第 X / N 个」永远同一个分子）
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _progDoneRun = done;
                        Progress.Value = Math.Min(_progressBase + done, Progress.Maximum);
                        UpdateProgressText();
                    })), askPwd);
                printerObj.ConverterEngine = SettingsService.ConverterEngine == ConverterEngine.MiniPdf ? "minipdf"
                    : SettingsService.ConverterEngine == ConverterEngine.Com ? "com" : "auto";   // F1 引擎偏好（auto 自动检测）
                printerObj.BatchToken = batch.SpoolToken;   // D（V15）：队列作业归属标识，停止时只撤回本批次作业
                printerObj.CancelProbe = () => _stopRequested;   // 线程刚启动，尚未绑定 _activePrinter 时也能收到停止。
                printerObj.Progress = OnPrintProgress;   // V4.2.3 G2：结构化进度回调（行状态/重试/失败原因）
                _activePrinter = printerObj;
                // 修整19（V4.4 五批）：Run 抛异常也必须走收尾——否则打印中的锁定态（SetControlsBusy(true)）
                // 永远不恢复，等于整条 UI 被永久锁死（M1 全局兜底只接崩溃、不管控件状态）。
                // 兜底口径＝"本轮未打的文件全部留在续打队列"，用户点「继续打印」可接着打，不丢任务。
                PrintRunResult result = null;
                try
                {
                    result = printerObj.Run(jobs);
                }
                catch (Exception ex)
                {
                    AppendLog(L("s.Error") + ": " + ex.Message);
                }
                finally
                {
                    var final = result ?? new PrintRunResult { Ok = 0, Fail = 0, Remaining = new List<PrintJob>(jobs) };
                    Dispatcher.BeginInvoke(new Action(() => FinishPrint(final)));
                }
            });
            _worker.SetApartmentState(ApartmentState.STA);
            _worker.IsBackground = true;
            try { _worker.Start(); }
            catch { _runningBatch = null; throw; }
            StartQueuePolling();   // F4：worker 运行期间轮询打印机队列实时状态
            return true;
        }

        // F4：队列实时状态轮询（每 2 秒查当前打印任务的队列状态，补充失败/阻塞原因）
        private System.Windows.Threading.DispatcherTimer _queueTimer;

        private void StartQueuePolling()
        {
            try
            {
                _queueTimer?.Stop();
                _queueTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                _queueTimer.Tick += (s, e) =>
                {
                    if (_currentRow == null || string.IsNullOrWhiteSpace(_lastPrinter)) return;
                    QueueStatus q = QueueMonitor.PollJobStatus(_lastPrinter, _currentRow.Name);
                    if (q != null && q.State == QueueState.Failed)
                        // 修整16（四批）口径：队列阻塞原因虽由失败触发，文字色维持现状（不上红），故显式给 Plain
                        _currentRow.SetStatus(L("s.StatusFailedRow") + "：" + QueueReasonText(q.Reason), true, RowStatusKind.Plain);   // 卡纸/缺纸/离线等阻塞原因实时上屏
                };
                _queueTimer.Start();
            }
            catch { }
        }

        private void StopQueuePolling()
        {
            try { _queueTimer?.Stop(); _queueTimer = null; } catch { }
        }

        // F4：失败行重试（只重试该文件）
        private void OnRetryClicked(object sender, RoutedEventArgs e)
        {
            if (_worker != null && _worker.IsAlive) return;
            var btn = sender as Button;
            var row = btn?.Tag as RowVm;
            if (row == null) return;
            string printer = (PrinterBox.Text ?? "").Trim();
            if (printer.Length == 0 || printer == L("s.MsgNoPrinter")) { MessageBox.Show(this, L("s.MsgNoPrinter"), L("s.Warning"), MessageBoxButton.OK, MessageBoxImage.Warning); return; }
            PrintBatch batch = _batches.TryReserve(printer, false);
            if (batch == null) return;
            bool handedOff = false;
            try
            {
                _lastError = null;
                // D（V16）：保存暂停中的待办与进度基线，重试收尾时恢复；单项结果不覆盖剩余队列。
                bool hasPaused = _remaining != null && _remaining.Count > 0;
                _retrySavedRemaining = hasPaused ? new List<RowVm>(_remaining) : null;
                _retryRow = row;
                _retrySavedProgressTotal = _progressTotal;
                _retrySavedProgressBase = _progressBase;
                MergeOverrides(new List<RowVm> { row });   // 断言盲区①：重试与开始/续打共用同一段合并（唯一真相）
                if (!IsPrintableRow(row, _options, out PagePlanResult retryPlan))
                {
                    string reason = retryPlan != null && retryPlan.Status == PagePlanStatus.EmptyRangeInvalid
                        ? L("s.StatusNoPrintable") : L("s.StatusNoPrintableFiltered");
                    row.SetStatus(reason, false, RowStatusKind.RangeInvalid);
                    AppendLog(L("s.LogNoPrintable").Replace("{0}", row.Name));
                    return;
                }
                var jobs = new List<PrintJob> { row.Job };
                if (!_batches.TrySeal(batch, SnapshotBatchOptions(), jobs)) return;
                _lastPrinter = printer;
                _records = _records ?? new List<PrintRecord>();
                SetControlsBusy(true);
                Progress.Minimum = 0;
                Progress.Maximum = 1;
                Progress.Value = 0;
                // 修整20：重试＝单文件的一轮（N=1），耗时样本沿用（不清零，预估才有底子）
                _progressTotal = 1; _progressBase = 0; _progDoneRun = 0; _curFileStart = null;
                UpdateProgressText();
                StatusText.Text = L("s.StatusPrinting").Replace("{0}", "1");
                handedOff = StartWorker(batch);
            }
            catch (Exception ex)
            {
                AppendLog(L("s.Error") + ": " + ex.Message);
                try { if (_printBusy) SetControlsBusy(false); } catch { }
            }
            finally
            {
                if (!handedOff)
                {
                    _batches.Release(batch);
                    _retrySavedRemaining = null;
                    _retryRow = null;
                }
            }
        }

        private void OnStop(object sender, RoutedEventArgs e)
        {
            // 卫生项③停止竞态：仅当 worker 仍在运行才执行取消（防任务已结束的残留点击）
            if (_worker == null || !_worker.IsAlive) return;
            _stopRequested = true;
            if (_activePrinter != null) _activePrinter.CancelRequested = true;
            // D（V14/V15）：停止请求贯穿转换/分页渲染/提交；队列侧只撤回带本批次归属标识的作业，
            // 其他批次、其他应用同名作业和无标识作业一律保留，归属不可靠时如实提示人工核对。
            PrintBatch batch = _runningBatch;
            if (batch == null)
            {
                AppendLog(L("s.LogStopQueueUnconfirmed"));
                BtnStop.IsEnabled = false;
                StatusText.Text = L("s.StatusStopping");
                return;
            }
            try
            {
                QueueCancelResult cr = PrinterQueue.CancelOwnedJobs(batch.Printer, batch.SpoolToken);
                _queueCancellation = cr;
                if (cr.CancelledCount > 0)
                    AppendLog(L("s.LogQueueCancelledOwned").Replace("{0}", cr.CancelledCount.ToString()));
                bool uncertain = !cr.OwnershipReliable || cr.KeptUnknownIds.Count > 0;
                if (uncertain)
                {
                    AppendLog(L("s.LogStopQueueUnconfirmed")
                        + (string.IsNullOrWhiteSpace(cr.Note) ? "" : "（" + cr.Note + "）"));
                }
            }
            catch (Exception ex)
            {
                AppendLog(L("s.LogStopQueueUnconfirmed") + "：" + ex.Message);
            }
            BtnStop.IsEnabled = false;
            StatusText.Text = L("s.StatusStopping");
        }

        /// <summary>撤回可能晚于最后一次分页回调，结果写入历史和监视归档前再核对一次。</summary>
        internal static void ReviewStoppedBatch(PrintBatch batch, PrintRunResult result, QueueCancelResult cancellation)
        {
            if (batch == null || result == null || result.Ok == 0) return;
            // 监视任务停止后不再移动原件。手动批次只有在明确没有撤回或不明作业时才保留此前的成功状态。
            if (!batch.IsWatch && cancellation != null && cancellation.OwnershipReliable
                && cancellation.CancelledCount == 0 && cancellation.KeptUnknownIds.Count == 0) return;
            // 队列标识只能定位到批次。Run 按原顺序为每个已处理的文件追加一条记录，不能用同名文件猜归属。
            for (int i = 0; i < result.Records.Count && i < batch.Jobs.Count; i++)
            {
                PrintRecord record = result.Records[i];
                if (!record.Success) continue;
                record.Success = false;
                record.Outcome = PrintRecordOutcome.Partial;
                result.Ok--;
                result.PendingReview.Add(batch.Jobs[i]);
            }
        }

        private void FinishPrint(PrintRunResult result)
        {
            StopQueuePolling();   // F4：停止队列轮询
            _activePrinter = null;
            PrintBatch finished = _runningBatch;
            _runningBatch = null;
            if (_stopRequested) ReviewStoppedBatch(finished, result, _queueCancellation);
            if (_records == null) _records = new List<PrintRecord>();
            _records.AddRange(result.Records);
            NotifyActiveWatchTask(result);   // 监视批次：仅明确提交成功才允许归档；失败/取消/不明分别显示且不归档
            _batches.Release(finished);      // C（V13）：本批收尾（含暂停）释放执行权，后续手动/监视批次可重新获取

            // D（V16）：可能已部分提交的当前文件单列「待核对」，不进入 _remaining，自动续打不会整份重打。
            var pending = new HashSet<PrintJob>(result.PendingReview ?? new List<PrintJob>());
            foreach (RowVm r in _rows)
            {
                if (!pending.Contains(r.Job)) continue;
                r.SetStatus(L("s.StatusPendingReview"), true, RowStatusKind.PendingReview);
                AppendLog(L("s.LogPendingReview").Replace("{0}", r.Name));
            }

            // 修整1/B-1（V4.4）：剩余任务改存"行"（job 只是那一刻的快照），续打时按各行当前参数重新合并
            var rem = new HashSet<PrintJob>(result.Remaining ?? new List<PrintJob>());
            List<RowVm> newRemaining = _rows.Where(r => rem.Contains(r.Job)).ToList();

            // D（V16）：单项重试不覆盖暂停中的剩余队列——恢复原待办，并合并本次重试仍未提交的行。
            if (_retryRow != null)
            {
                RowVm target = _retryRow;
                _retryRow = null;
                var saved = _retrySavedRemaining;
                int savedTotal = _retrySavedProgressTotal;
                int savedBase = _retrySavedProgressBase;
                _retrySavedRemaining = null;
                if (saved != null)
                {
                    _remaining = MergeRetryRemaining(saved, target, newRemaining);
                    _progressTotal = savedTotal;
                    _progressBase = savedBase;
                }
                else _remaining = newRemaining;
            }
            else _remaining = newRemaining;

            // F2：历史入库（SQLite，循环写入每条记录）
            try { foreach (PrintRecord r in result.Records) SqliteStore.InsertHistory(r); }
            catch { }

            if (_remaining.Count > 0)
            {
                // R2：被停止，剩余任务保留，按钮变"继续打印"
                SetControlsBusy(false);
                BtnStart.Content = L("s.ContinuePrint");
                StatusText.Text = L("s.StatusPaused").Replace("{0}", _remaining.Count.ToString());
                AppendLog(L("s.LogPaused").Replace("{0}", _remaining.Count.ToString()));
                _curFileStart = null;
                UpdateProgressText();   // 修整20：暂停态继续显示「第 X / N 个」（X 停在已完成数，续打时按新基线接着走）
                return;
            }

            // 全部完成
            SetControlsBusy(false);
            _progressTotal = 0;   // 修整6（V4.4）：一轮打印结束，进度基线复位（下一次「开始打印」重新按勾选总数计）
            _progressBase = 0;
            _progDoneRun = 0; _curFileStart = null;
            UpdateProgressText();   // 修整20：N 归零 → 计数文本清空（完成/失败数由 StatusText 与 Toast 承担）
            BtnStart.Content = L("s.StartPrint");
            StatusText.Text = L("s.StatusDone").Replace("{0}", result.Ok.ToString()).Replace("{1}", result.Fail.ToString());
            AppendLog(L("s.LogEnd").Replace("{0}", result.Ok.ToString()).Replace("{1}", result.Fail.ToString()));

            // R3：打印完成后输出统计表格（设置开关，默认关）
            if (SettingsService.PrintReport) ExportReport(_records);

            if (result.Fail > 0)
            {
                string msg = L("s.ToastFail") + " " + L("s.ToastFailCount").Replace("{0}", result.Fail.ToString());
                if (!string.IsNullOrWhiteSpace(_lastError)) msg += "\n" + _lastError;
                ToastAlert.ShowError(msg, this);
            }
            else if (pending.Count > 0)
            {
                ToastAlert.ShowError(L("s.ToastPendingReview").Replace("{0}", pending.Count.ToString()), this);
            }
            else
            {
                ToastAlert.ShowSuccess(L("s.ToastSuccess") + " " + L("s.ToastSuccessCount").Replace("{0}", result.Ok.ToString()), this);
            }
        }

        /// <summary>D（V16）：单项重试收尾时合并剩余队列——保留原待办（去掉本次重试目标），再并入本次仍未提交的行，去重且保序。</summary>
        internal static List<RowVm> MergeRetryRemaining(List<RowVm> saved, RowVm retryTarget, List<RowVm> newRemaining)
        {
            var merged = new List<RowVm>();
            if (saved != null)
            {
                foreach (RowVm r in saved)
                    if (r != null && !ReferenceEquals(r, retryTarget) && !merged.Contains(r)) merged.Add(r);
            }
            if (newRemaining != null)
            {
                foreach (RowVm r in newRemaining)
                    if (r != null && !merged.Contains(r)) merged.Add(r);
            }
            return merged;
        }

        private void ExportReport(List<PrintRecord> records)
        {
            try
            {
                string dir = SettingsService.ReportDirectory;
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "打印统计-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".csv");
                var sb = new StringBuilder();
                sb.AppendLine("文件名,后缀,源页数,选中页数,每面版数,份数,预计每份面数,预计总面数(估算),状态,时间,打印机,引擎");
                foreach (var r in records)
                {
                    int src = r.SourcePages > 0 ? r.SourcePages : r.Pages;
                    string state = r.Outcome == PrintRecordOutcome.Partial ? "部分提交待核对"
                        : r.Outcome == PrintRecordOutcome.Cancelled ? "已停止未提交"
                        : (r.Success ? "成功" : "失败");
                    sb.AppendLine(string.Join(",",
                        EscapeCsv(r.Name), EscapeCsv(r.Ext), src.ToString(),
                        r.SelectedPages > 0 ? r.SelectedPages.ToString() : "",
                        r.PagesPerSheet > 0 ? r.PagesPerSheet.ToString() : "",
                        r.Copies.ToString(),
                        r.EstimatedSidesPerCopy > 0 ? r.EstimatedSidesPerCopy.ToString() : "",
                        r.EstimatedTotalSides > 0 ? r.EstimatedTotalSides.ToString() : "",
                        state, r.Time.ToString("yyyy-MM-dd HH:mm:ss"), EscapeCsv(r.Printer), EscapeCsv(r.Engine ?? "-")));
                }
                File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));
                AppendLog(L("s.LogReportSaved") + file);
                ToastAlert.ShowSuccess(L("s.ToastReportSaved") + " " + file, this);
            }
            catch (Exception ex) { AppendLog(L("s.LogReportFailed") + ex.Message); }
        }

        private static string EscapeCsv(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0)
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }

        private bool _printBusy;

        // ===== 修整19/20（V4.4 五批）自检钩子：走真实方法本体，不复制逻辑（防"测的与跑的不是同一段"） =====
        internal void SetControlsBusyForTest(bool busy) { SetControlsBusy(busy); }
        internal void FinishPrintForTest(PrintRunResult r) { FinishPrint(r); }
        internal void PrintProgressForTest(PrintProgress p) { OnPrintProgress(p); }
        internal void SetProgressForTest(int total, int doneBase, int doneRun)
        {
            _progressTotal = total; _progressBase = doneBase; _progDoneRun = doneRun;
            UpdateProgressText();
        }
        internal void AddFileSampleForTest(double seconds) { _fileSeconds.Add(seconds); UpdateProgressText(); }
        internal void ResetFileSamplesForTest() { _fileSeconds.Clear(); }
        internal string ProgressTextForTest { get { return ProgressText == null ? null : ProgressText.Text; } }
        /// <summary>修整20 断言用：失败数那一段 Run 的实际字色（未上色返回 null）。</summary>
        internal System.Windows.Media.Color? ProgressFailColorForTest
        {
            get
            {
                var sb = _failRun == null ? null : _failRun.Foreground as System.Windows.Media.SolidColorBrush;
                return sb == null ? (System.Windows.Media.Color?)null : sb.Color;
            }
        }

        // ===== 修整20（V4.4 五批）：文件级计数与剩余时间预估 =====
        // 计时全在 UI 侧（Started→Completed/Failed 两个结构化回调之间取时间差），引擎一行没改。
        private int _progDoneRun;                                        // 本轮已完成文件数（引擎 done 回调口径，含失败）
        private int _progFailTotal;                                      // 累计失败（含重试前，只增不减）
        private System.DateTime? _curFileStart;                          // 当前文件的开始时刻（UTC）
        private readonly List<double> _fileSeconds = new List<double>(); // 单文件耗时样本（秒，最多留 40 个）
        private const int EtaSampleWindow = 5;                           // 滑动平均窗口
        private const long EtaMaxSeconds = 6 * 3600;                     // 预估超过 6 小时＝不可信，不显示

        /// <summary>修整20：底栏进度文本「第 X / N 个 · 预计剩余 ≈ … · 失败 Z」。
        /// X 口径与修整6 的整项目进度一致（分子含停止前已完成 + 当前这个）；N=0（一轮结束/空闲）即清空。</summary>
        private void UpdateProgressText()
        {
            if (ProgressText == null) return;
            ProgressText.Inlines.Clear();
            _failRun = null;
            if (_progressTotal <= 0) return;
            int doneIdx = Math.Min(_progressBase + _progDoneRun, _progressTotal);
            int x = Math.Min(doneIdx + 1, _progressTotal);
            AddProgressRun(L("s.ProgCount").Replace("{0}", x.ToString()).Replace("{1}", _progressTotal.ToString()), null);
            string eta = EtaText(doneIdx);
            if (eta != null) AddProgressRun(" · " + L("s.ProgEta").Replace("{0}", eta), null);
            if (_progFailTotal > 0) AddProgressRun(" · " + L("s.ProgFail").Replace("{0}", _progFailTotal.ToString()), "StatusFailTextBrush");
        }

        /// <summary>修整20：失败数用修整16 的状态红键，且把颜色落在 Run 自身（隐式 TextBlock 样式会压过继承＝缺陷B 教训）。</summary>
        private System.Windows.Documents.Run _failRun;
        private void AddProgressRun(string text, string brushKey)
        {
            var r = new System.Windows.Documents.Run(text);
            if (brushKey != null)
            {
                r.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, brushKey);
                _failRun = r;
            }
            ProgressText.Inlines.Add(r);
        }

        /// <summary>修整20：剩余时间预估＝最近 5 个文件耗时的滑动平均 × 剩余个数。
        /// 宁缺勿错：样本 <2、平均过小、方差过大（标准差/均值 >1）、或预估 >6 小时 → 返回 null（不显示）。</summary>
        private string EtaText(int doneIdx)
        {
            int remain = _progressTotal - doneIdx;
            if (remain <= 0 || _fileSeconds.Count < 2) return null;
            var win = _fileSeconds.Skip(Math.Max(0, _fileSeconds.Count - EtaSampleWindow)).ToList();
            double avg = win.Average();
            if (avg <= 0.2) return null;
            double variance = win.Sum(v => (v - avg) * (v - avg)) / win.Count;
            if (Math.Sqrt(variance) / avg > 0.8) return null;   // 方差过大＝这台机器上每个文件差太多，估了也不准，宁缺勿错
            long secs = (long)Math.Round(avg * remain);
            if (secs > EtaMaxSeconds) return null;
            if (secs < 60) return L("s.ProgEtaSec").Replace("{0}", secs.ToString());
            if (secs < 3600) return L("s.ProgEtaMS").Replace("{0}", (secs / 60).ToString()).Replace("{1}", (secs % 60).ToString());
            return L("s.ProgEtaHS").Replace("{0}", (secs / 3600).ToString()).Replace("{1}", ((secs % 3600) / 60).ToString());
        }

        /// <summary>修整20：给当前文件记一个耗时样本（成功与失败都消耗时间，都算样本）。</summary>
        private void CloseFileSample()
        {
            if (_curFileStart == null) return;
            _fileSeconds.Add(Math.Max(0.2, (System.DateTime.UtcNow - _curFileStart.Value).TotalSeconds));
            if (_fileSeconds.Count > 40) _fileSeconds.RemoveAt(0);
            _curFileStart = null;
        }

        /// <summary>修整19（V4.4 五批）：当前是否处于"打印中锁定"态（自检断言用）。</summary>
        internal bool PrintBusyForTest { get { return _printBusy; } }

        /// <summary>
        /// 修整19（V4.4 五批，需求方 2026-09-22 真机反馈）：打印途中不得改动任务清单与打印参数——
        /// 一个方法管全部入口（逐个点名，防漏防散），停止/完成/异常都从这里恢复。
        /// 需求方点名四项：打印机下拉、打印设置、清空列表、移除选中；
        /// 同类入口（同一原则）：添加文件/添加文件夹、拖拽导入、Ctrl+V、刷新打印机列表；
        /// 行内份数/页码输入、行勾选框、表头全选、参数「修改」与「重试」都在主列表里 → 整表 IsEnabled=false 一起锁；
        /// 设置页 F15 的打印机下拉与「打开打印机属性」是同一 LastPrinter 的另一端，只堵主页等于没堵 → 一并锁。
        /// 禁用观感走各控件既有禁用态（BtnBase 的 50% 透明口径），不新造样式。
        /// </summary>
        private void SetControlsBusy(bool busy)
        {
            _printBusy = busy;
            BtnStart.IsEnabled = !busy;
            BtnStop.IsEnabled = busy;
            // V4.5-3（决9a）：这里原来是 Grid.IsEnabled = !busy —— 整表禁用会沿可视树传染给内部 ScrollViewer，
            // 打印中连进度都滑不动看不了（需求方真机反馈）。改为"锁交互不锁滚动"：表格本体始终可用，
            // 行内四类控件（勾选框、份数/页码输入、参数「修改」、失败「重试」）绑 PrintLock.Idle 各自置灰。
            PrintLock.Instance.Set(busy);
            PrinterBox.IsEnabled = !busy;
            BtnPrintSetup.IsEnabled = !busy;
            BtnClear.IsEnabled = !busy;
            BtnRemove.IsEnabled = !busy;
            BtnAddFiles.IsEnabled = !busy;
            BtnAddFolder.IsEnabled = !busy;
            BtnRefresh.IsEnabled = !busy;
            AllowDrop = !busy;                       // 拖拽导入：光标/放置反馈与事件守卫两头都挡（守卫见 OnDragOver/OnDrop）
            if (PageSettings != null) PageSettings.SetPrintBusy(!busy);   // F15 设置页两处入口同步
        }

        /// <summary>
        /// V4.9-1：点 ✕ 的三种行为在这里分流（CloseBehavior = ask / minimize / exit，默认 ask）。
        /// V4.9 版本内修整第二批·修A：minimize 的语义升级为**最小化到系统托盘**——用 Hide() 而不是只置
        /// WindowState.Minimized：任务栏按钮随窗口消失，入口只剩托盘图标（恢复＝Show + 取焦点 + 置前，见 TrayIcon.Restore）。
        /// 既有清理流程（退订事件 + 进行中任务请求取消）语义不变，只是挪到"真的要退出"这条路上执行——
        /// 原来是先退订再判取消，用户选「最小化」或对旧确认框答"否"之后窗口还活着，却已经收不到语言/打印机变更事件；
        /// 同样地，CancelRequested 也改到确认之后才置位（原来答"否"也会把在跑的任务取消掉）。
        /// </summary>
        private bool _exitRequested;    // 修A：托盘菜单「退出」＝不再弹关闭行为提示，但打印中的确认与清理照旧

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            bool busy = _worker != null && _worker.IsAlive;
            bool warnedAlready = false;   // 提示窗里已经警告过"任务将中断"→ 不再弹第二套确认

            if (!_exitRequested)
            {
                switch (SettingsService.CloseBehavior)
                {
                    case CloseBehavior.Minimize:
                        e.Cancel = true; TrayIcon.HideToTray(this); return;   // 进托盘：窗口隐藏、图标在场
                    case CloseBehavior.Exit:
                        break;
                    default:   // Ask
                        var res = ClosePromptWindow.Show(this, busy);
                        if (res.Cancelled) { e.Cancel = true; return; }                  // 关掉提示窗＝本次不关主窗口
                        if (res.Remember) SettingsService.SetCloseBehavior(res.Choice);   // 勾选"不再提示"→ 按本次选择记忆
                        if (res.Choice == CloseBehavior.Minimize) { e.Cancel = true; TrayIcon.HideToTray(this); return; }
                        warnedAlready = busy;
                        break;
                }
            }

            if (busy)
            {
                if (!warnedAlready)
                {
                    var r = MessageBox.Show(this, L("s.MsgExitConfirm"), L("s.ExitTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (r != MessageBoxResult.Yes) { _exitRequested = false; e.Cancel = true; return; }
                }
                if (_activePrinter != null) _activePrinter.CancelRequested = true;
            }
            SettingsService.LanguageChanged -= OnLanguageChanged;
            SettingsService.LastPrinterChanged -= OnLastPrinterChanged;   // F15
            UpdateState.Changed -= OnUpdateStateChanged;   // v1.2.2（审计 P2）：静态事件漏退订——自检门一轮构造多个 MainWindow 时处理器越攒越多
            if (ReferenceEquals(TrayIcon.ExitRequested, (Action)RequestExitFromTray)) TrayIcon.ExitRequested = null;
            TrayIcon.Dispose();      // 修A：真退出必须释放托盘图标（不 Dispose 会在托盘上留一个死图标）
            base.OnClosing(e);
        }

        /// <summary>修A：托盘右键菜单「退出」→ 与 ✕→「退出程序」走完全同一条清理路径，只是不再弹第二次关闭行为提示；
        /// 任务仍在跑时那条"退出会中断任务"的确认照旧（答"否"就留在托盘里，_exitRequested 复位）。</summary>
        private void RequestExitFromTray() { _exitRequested = true; Close(); }
    }
}
