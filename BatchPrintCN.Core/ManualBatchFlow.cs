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
using System.Threading.Tasks;

namespace BatchPrintCN
{
    /// <summary>
    /// C（V13）：手动批次的准入流程——打开确认框前保留执行权；确认后固定目标打印机、任务和参数快照；
    /// 取消、异常都释放执行权。监视入口通过同一个 <see cref="BatchCoordinator"/> 判断忙闲，
    /// 因此在确认框停留期间拿不到执行权，候选留在监视引擎中下拍重试而不是丢失或并行启动。
    /// </summary>
    public static class ManualBatchFlow
    {
        /// <summary>
        /// 保留执行权并等待确认。返回已固定快照的批次；取消/校验未通过/异常/租约已被占用时返回 null（且不持有租约）。
        /// confirmAsync 内可包含“修改设置后再确认”的循环；参数快照在确认成功后读取，因此包含确认期间改过的值。
        /// </summary>
        public static async Task<PrintBatch> ReserveAndConfirmAsync(
            BatchCoordinator coordinator,
            string printer,
            Func<Task<bool>> confirmAsync,
            Func<PrintOptions> snapshotOptions,
            Func<IEnumerable<PrintJob>> jobsSnapshot,
            Action<Exception> onError = null)
        {
            if (coordinator == null) return null;
            PrintBatch batch = coordinator.TryReserve(printer, false);
            if (batch == null) return null;
            try
            {
                if (confirmAsync == null || !await confirmAsync()) { coordinator.Release(batch); return null; }
                PrintOptions options = snapshotOptions != null ? snapshotOptions() : new PrintOptions();
                IEnumerable<PrintJob> jobs = jobsSnapshot != null ? jobsSnapshot() : null;
                List<PrintJob> frozen = (jobs ?? Enumerable.Empty<PrintJob>()).ToList();
                if (!coordinator.TrySeal(batch, options, frozen)) { coordinator.Release(batch); return null; }
                return batch;
            }
            catch (Exception ex)
            {
                coordinator.Release(batch);
                if (onError != null) onError(ex);
                return null;
            }
        }
    }
}
