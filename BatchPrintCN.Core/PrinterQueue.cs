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
using System.Runtime.InteropServices;

namespace BatchPrintCN
{
    /// <summary>打印队列里的一条作业（脱敏只读视图，供归属核对与模拟测试）。</summary>
    public sealed class QueueJobInfo
    {
        public uint JobId;
        public string PrinterName;
        public string Document;
        public string UserName;
        public string MachineName;
    }

    /// <summary>D（V15）：按批次归属撤回队列作业的结果。</summary>
    public sealed class QueueCancelResult
    {
        /// <summary>是否能可靠判断本批次归属（缺少批次标识或队列枚举失败时为 false）。</summary>
        public bool OwnershipReliable = true;
        public List<uint> CancelledIds = new List<uint>();
        /// <summary>属于本批次标识但撤回失败，或归属无法判断而保留下来的作业。</summary>
        public List<uint> KeptUnknownIds = new List<uint>();
        /// <summary>明确属于其他批次（不同归属标识）而保留的作业。</summary>
        public List<uint> KeptOtherOwnerIds = new List<uint>();
        public string Note;

        public int CancelledCount { get { return CancelledIds.Count; } }
    }

    internal interface IPrintQueueBackend
    {
        /// <summary>枚举打印机队列；失败返回 null（区别于“队列为空”）。</summary>
        List<QueueJobInfo> Enumerate(string printerName);
        bool Cancel(string printerName, uint jobId);
    }

    /// <summary>
    /// D（V14–V16）：打印机队列操作。
    ///
    /// 红线：不再提供“按打印机清空整队列”的入口。只有文档名带有本批次唯一归属标识
    /// （<see cref="AttachOwnerToken"/> 写入的 [PP:…] 标记）且作业 ID 可定位时才请求撤回；
    /// 同名但无标记、属于其他批次或其他应用的作业一律保留，并把无法判断归属的情况如实回报，
    /// 由界面提示用户人工核对。
    /// </summary>
    public static class PrinterQueue
    {
        private const uint JOB_CONTROL_CANCEL = 3;
        private const uint JOB_CONTROL_DELETE = 5;
        private const uint MAX_JOBS = 999;
        private const string TokenOpen = " [PP:";
        private const string TokenClose = "]";

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool OpenPrinter(string pPrinterName, out IntPtr phPrinter, IntPtr pDefault);

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool EnumJobs(IntPtr hPrinter, uint firstJob, uint noJobs, uint level,
            IntPtr pJob, uint cbBuf, out uint pcbNeeded, out uint pcReturned);

        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool SetJob(IntPtr hPrinter, uint jobId, uint level, IntPtr pJob, uint command);

        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool ClosePrinter(IntPtr hPrinter);

        /// <summary>测试注入点：非 null 时替代真实 winspool 队列（不接触任何真实打印队列）。</summary>
        internal static IPrintQueueBackend BackendOverride;

        /// <summary>给文档名附上本批次唯一归属标识；无标识时原样返回。</summary>
        public static string AttachOwnerToken(string documentName, string batchToken)
        {
            string name = documentName ?? "";
            if (string.IsNullOrWhiteSpace(batchToken)) return name;
            return name + TokenOpen + batchToken.Trim() + TokenClose;
        }

        /// <summary>从文档名中取归属标识；没有或格式不完整返回 null。</summary>
        public static string ExtractOwnerToken(string documentName)
        {
            if (string.IsNullOrEmpty(documentName)) return null;
            int i = documentName.LastIndexOf(TokenOpen, StringComparison.Ordinal);
            if (i < 0) return null;
            int start = i + TokenOpen.Length;
            int end = documentName.IndexOf(']', start);
            if (end <= start) return null;
            string token = documentName.Substring(start, end - start).Trim();
            return token.Length == 0 ? null : token;
        }

        /// <summary>
        /// D（V15）：只撤回文档名归属标识与本批次一致、且作业 ID 可可靠定位的队列作业。
        /// 其他批次、同名但无标识、其他应用的作业全部保留；缺少批次标识或枚举失败时不撤回并回报不可靠。
        /// </summary>
        public static QueueCancelResult CancelOwnedJobs(string printerName, string batchToken)
        {
            var result = new QueueCancelResult();
            if (string.IsNullOrWhiteSpace(printerName))
            {
                result.OwnershipReliable = false;
                result.Note = "未指定打印机，未尝试撤回队列作业";
                return result;
            }
            var backend = BackendOverride ?? new WinSpoolBackend();
            List<QueueJobInfo> jobs;
            try { jobs = backend.Enumerate(printerName); }
            catch (Exception ex)
            {
                result.OwnershipReliable = false;
                result.Note = "无法枚举打印队列，未撤回任何作业：" + ex.Message;
                return result;
            }
            if (jobs == null)
            {
                result.OwnershipReliable = false;
                result.Note = "无法枚举打印队列，未撤回任何作业";
                return result;
            }
            string token = string.IsNullOrWhiteSpace(batchToken) ? null : batchToken.Trim();
            if (token == null)
            {
                result.OwnershipReliable = false;
                foreach (QueueJobInfo j in jobs) result.KeptUnknownIds.Add(j.JobId);
                result.Note = "缺少本批次归属标识，未撤回任何队列作业，请人工核对";
                return result;
            }
            foreach (QueueJobInfo job in jobs)
            {
                if (job == null) continue;
                string owner = ExtractOwnerToken(job.Document);
                if (owner == null)
                {
                    result.KeptUnknownIds.Add(job.JobId);       // 无归属标识：无法证明属于本批，保留
                    continue;
                }
                if (!string.Equals(owner, token, StringComparison.Ordinal))
                {
                    result.KeptOtherOwnerIds.Add(job.JobId);    // 其他批次：保留
                    continue;
                }
                bool ok = false;
                try { ok = backend.Cancel(printerName, job.JobId); } catch { ok = false; }
                if (ok) result.CancelledIds.Add(job.JobId);
                else result.KeptUnknownIds.Add(job.JobId);
            }
            if (result.CancelledIds.Count > 0) result.Note = "已撤回本批次队列作业 " + result.CancelledIds.Count + " 个；其他作业均保留";
            else result.Note = "未发现可撤回的本批次队列作业；其他作业均保留";
            return result;
        }

        private sealed class WinSpoolBackend : IPrintQueueBackend
        {
            public List<QueueJobInfo> Enumerate(string printerName)
            {
                if (string.IsNullOrWhiteSpace(printerName)) return null;
                if (!OpenPrinter(printerName, out IntPtr h, IntPtr.Zero)) return null;
                try
                {
                    bool first = EnumJobs(h, 0, MAX_JOBS, 1, IntPtr.Zero, 0, out uint needed, out _);
                    if (!first && needed == 0) return new List<QueueJobInfo>();
                    if (needed == 0) return new List<QueueJobInfo>();
                    IntPtr buf = Marshal.AllocHGlobal((int)needed);
                    try
                    {
                        if (!EnumJobs(h, 0, MAX_JOBS, 1, buf, needed, out needed, out uint returned)) return null;
                        var list = new List<QueueJobInfo>((int)returned);
                        int jobInfoSize = Marshal.SizeOf(typeof(JobInfo1));
                        for (uint i = 0; i < returned; i++)
                        {
                            IntPtr p = IntPtr.Add(buf, (int)(i * jobInfoSize));
                            var job = (JobInfo1)Marshal.PtrToStructure(p, typeof(JobInfo1));
                            list.Add(new QueueJobInfo
                            {
                                JobId = job.JobId,
                                PrinterName = job.pPrinterName,
                                Document = job.pDocument,
                                UserName = job.pUserName,
                                MachineName = job.pMachineName
                            });
                        }
                        return list;
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
                finally { ClosePrinter(h); }
            }

            public bool Cancel(string printerName, uint jobId)
            {
                if (string.IsNullOrWhiteSpace(printerName) || jobId == 0) return false;
                if (!OpenPrinter(printerName, out IntPtr h, IntPtr.Zero)) return false;
                try
                {
                    return SetJob(h, jobId, 0, IntPtr.Zero, JOB_CONTROL_CANCEL)
                        || SetJob(h, jobId, 0, IntPtr.Zero, JOB_CONTROL_DELETE);
                }
                finally { ClosePrinter(h); }
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct JobInfo1
        {
            public uint JobId;
            [MarshalAs(UnmanagedType.LPWStr)] public string pPrinterName;
            [MarshalAs(UnmanagedType.LPWStr)] public string pMachineName;
            [MarshalAs(UnmanagedType.LPWStr)] public string pUserName;
            [MarshalAs(UnmanagedType.LPWStr)] public string pDocument;
            [MarshalAs(UnmanagedType.LPWStr)] public string pDatatype;
            [MarshalAs(UnmanagedType.LPWStr)] public string pStatus;
            public uint Status;
            public uint Priority;
            public uint Position;
            public uint TotalPages;
            public uint PagesPrinted;
            public SystemTime Submitted;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SystemTime
        {
            public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds;
        }
    }
}
