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
using System.Linq;

namespace BatchPrintCN
{
    /// <summary>
    /// C（V13）：一次打印批次的固定快照。目标打印机、任务列表和参数副本在批次开始前确定，
    /// 之后共享的界面选择/全局设置再变化也不会改变这一批的去向。
    /// </summary>
    public sealed class PrintBatch
    {
        public string BatchId { get; internal set; }
        /// <summary>写入队列文档名的短归属标识（同一批次的所有作业共用，用于停止时只撤回本批作业）。</summary>
        public string SpoolToken { get; internal set; }
        public string Printer { get; }
        public bool IsWatch { get; }
        public PrintOptions Options { get; private set; }
        public IReadOnlyList<PrintJob> Jobs { get; private set; }

        internal PrintBatch(string printer, bool isWatch)
        {
            BatchId = Guid.NewGuid().ToString("N");
            SpoolToken = BatchId.Substring(0, 12);
            Printer = (printer ?? "").Trim();
            IsWatch = isWatch;
        }

        internal void Seal(PrintOptions options, IEnumerable<PrintJob> jobs)
        {
            Options = options ?? new PrintOptions();
            Jobs = (jobs ?? Enumerable.Empty<PrintJob>()).ToList();
        }
    }

    /// <summary>
    /// C（V13）：执行权租约。同一时刻最多只有一个活动批次（含正在等待确认框的手动批次）。
    /// 手动批次在打开确认框前先占租约；确认后把最终参数与任务固定进批次；取消/异常/收尾都释放。
    /// 监视批次只有拿到租约才允许启动，否则返回 Busy 让候选留在监视引擎里下拍重试。
    /// </summary>
    public sealed class BatchCoordinator
    {
        private readonly object _sync = new object();
        private PrintBatch _active;

        public PrintBatch Active
        {
            get { lock (_sync) return _active; }
        }

        public bool IsBusy
        {
            get { lock (_sync) return _active != null; }
        }

        /// <summary>尝试保留执行权；已有活动批次或打印机为空时返回 null。</summary>
        public PrintBatch TryReserve(string printer, bool isWatch)
        {
            string p = (printer ?? "").Trim();
            if (p.Length == 0) return null;
            lock (_sync)
            {
                if (_active != null) return null;
                var b = new PrintBatch(p, isWatch);
                _active = b;
                return b;
            }
        }

        /// <summary>把最终参数副本与任务列表固定到本批次。租约不属于当前批次时返回 false。</summary>
        public bool TrySeal(PrintBatch batch, PrintOptions optionsSnapshot, IEnumerable<PrintJob> jobs)
        {
            if (batch == null) return false;
            lock (_sync)
            {
                if (!ReferenceEquals(_active, batch)) return false;
                batch.Seal(optionsSnapshot, jobs);
                return true;
            }
        }

        /// <summary>释放本批次的执行权（只有持有者能释放，重复释放安全）。</summary>
        public bool Release(PrintBatch batch)
        {
            if (batch == null) return false;
            lock (_sync)
            {
                if (!ReferenceEquals(_active, batch)) return false;
                _active = null;
                return true;
            }
        }
    }
}
