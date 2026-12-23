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
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace BatchPrintCN
{
    /// <summary>
    /// 45 号·改3 / G（V24）：预览用的转换产物缓存与临时产物生命周期。
    ///
    /// 口径：
    /// · 转换调用打印同一条入口 <see cref="OfficeComPrinter.ConvertToPdfForPreview"/>；
    /// · 正常产物按「源路径 + 最后写入时间 + 长度 + 类型 + 引擎偏好」缓存到 tmp\preview\；
    /// · G（V24）：缓存复制失败时，本次转换的临时产物登记为按需租约，返回给预览继续可读；
    ///   同一键的多个预览窗口共享同一临时文件（引用计数），最后一个窗口关闭后才删除临时文件，源文件永不改动；
    /// · 打印路径不读这里（打印行为不受影响）。
    /// </summary>
    internal static class PreviewCache
    {
        /// <summary>预览产物租约：释放时临时产物引用计数减一，归零后清理；缓存/源文件路径释放时不做删除。</summary>
        internal sealed class Lease : IDisposable
        {
            public string Path { get; }
            private Action _release;
            internal Lease(string path, Action release) { Path = path; _release = release; }
            public void Dispose()
            {
                Action r = Interlocked.Exchange(ref _release, null);
                if (r != null) r();
            }
        }

        private sealed class FallbackEntry
        {
            public string Path;
            public int Refs;
        }

        private static readonly object Sync = new object();
        private static readonly Dictionary<string, FallbackEntry> Fallbacks = new Dictionary<string, FallbackEntry>(StringComparer.Ordinal);

        /// <summary>G 测试注入点：非 null 时替代真实转换（返回一个临时 PDF 路径），不启动 Office/Worker。</summary>
        internal static Func<PrintJob, string, string> ConvertOverride;

        /// <summary>目录：tmp\preview\（启动清扫只删 tmp 根下的文件，不动这个子目录）。</summary>
        private static string Dir
        {
            get
            {
                string d = Path.Combine(AppPaths.TmpDir, "preview");
                try { Directory.CreateDirectory(d); } catch { }
                return d;
            }
        }

        /// <summary>与打印同一份引擎偏好口径（auto/com/minipdf）。</summary>
        public static string EnginePreference()
        {
            return SettingsService.ConverterEngine == ConverterEngine.MiniPdf ? "minipdf"
                : SettingsService.ConverterEngine == ConverterEngine.Com ? "com" : "auto";
        }

        /// <summary>兼容入口：取可预览 PDF 路径（缓存命中/源 PDF 永久路径；临时产物由调用方负责保留，不自动删除）。</summary>
        public static string EnsurePdf(PrintJob job, Action<string> log, out bool fromCache, out string error)
        {
            Lease lease = AcquirePdf(job, log, out fromCache, out error);
            return lease != null ? lease.Path : null;
        }

        /// <summary>
        /// G（V24）：取得该文件"可预览的 PDF"及租约。PDF 直入＝源文件本身；Office/文本＝转换并缓存；
        /// 缓存复制失败时返回登记了引用计数的临时文件（关闭预览后由最后一个租约释放清理）。
        /// </summary>
        public static Lease AcquirePdf(PrintJob job, Action<string> log, out bool fromCache, out string error)
        {
            fromCache = false;
            error = null;
            if (job == null || string.IsNullOrEmpty(job.FilePath) || !File.Exists(job.FilePath))
            {
                error = "文件已不在原位";
                return null;
            }
            if (job.Kind == DocKind.Pdf) return new Lease(job.FilePath, null);

            string key = KeyOf(job);
            string cached = Path.Combine(Dir, key + ".pdf");
            if (File.Exists(cached) && SafeLength(cached) > 0)
            {
                fromCache = true;
                return new Lease(cached, null);
            }
            lock (Sync)
            {
                FallbackEntry existing;
                if (Fallbacks.TryGetValue(key, out existing) && File.Exists(existing.Path) && SafeLength(existing.Path) > 0)
                {
                    existing.Refs++;
                    return new Lease(existing.Path, () => ReleaseFallback(key));
                }
            }

            if (log != null) log("预览：按打印同一条转换通道出 PDF…");
            string made = null;
            try
            {
                var ov = ConvertOverride;
                made = ov != null ? ov(job, EnginePreference())
                    : OfficeComPrinter.ConvertToPdfForPreview(job, EnginePreference(), m => { if (log != null) log(m); });
            }
            catch (Exception ex) { error = ex.Message; return null; }
            if (string.IsNullOrEmpty(made) || !File.Exists(made)) { error = "转换未产出 PDF"; return null; }
            try
            {
                File.Copy(made, cached, true);
                fromCache = false;
                try { if (made != cached && File.Exists(made)) File.Delete(made); } catch { }
                return new Lease(cached, null);
            }
            catch (Exception ex)
            {
                // G（V24）：缓存写不进去也必须能预览本次产物；临时文件登记引用计数，最后一个预览关闭后才删。
                error = ex.Message;
                lock (Sync)
                {
                    FallbackEntry existing;
                    if (Fallbacks.TryGetValue(key, out existing) && File.Exists(existing.Path) && SafeLength(existing.Path) > 0)
                    {
                        existing.Refs++;
                        try { if (made != existing.Path && File.Exists(made)) File.Delete(made); } catch { }
                        return new Lease(existing.Path, () => ReleaseFallback(key));
                    }
                    Fallbacks[key] = new FallbackEntry { Path = made, Refs = 1 };
                }
                return new Lease(made, () => ReleaseFallback(key));
            }
        }

        private static void ReleaseFallback(string key)
        {
            string toDelete = null;
            lock (Sync)
            {
                FallbackEntry e;
                if (!Fallbacks.TryGetValue(key, out e)) return;
                e.Refs--;
                if (e.Refs <= 0)
                {
                    Fallbacks.Remove(key);
                    toDelete = e.Path;
                }
            }
            if (toDelete != null)
            {
                try { if (File.Exists(toDelete)) File.Delete(toDelete); } catch { }
            }
        }

        private static long SafeLength(string p)
        {
            try { return new FileInfo(p).Length; } catch { return 0; }
        }

        /// <summary>键：源路径 + 最后写入时间 + 字节数 + 类型 + 引擎偏好（源文件一改就换键，不复用旧产物）。</summary>
        public static string KeyOf(PrintJob job)
        {
            long ticks = 0, len = 0;
            try
            {
                var fi = new FileInfo(job.FilePath);
                ticks = fi.LastWriteTimeUtc.Ticks;
                len = fi.Length;
            }
            catch { }
            string raw = job.FilePath.ToLowerInvariant() + "|" + ticks + "|" + len + "|" + job.Kind + "|" + EnginePreference();
            using (var sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
                var sb = new StringBuilder("pv-");
                for (int i = 0; i < 8; i++) sb.Append(h[i].ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>自检/清理用：缓存目录。</summary>
        public static string Directory4Test { get { return Dir; } }

        /// <summary>v1.2.2 修（2026-11-08 拍板）：预览缓存旧产物的年龄上限（天）。键里含源文件改动时间，
        /// 产物本身"过期"只意味着"对应的那一版源文件大概率早就不在了"，7 天足够宽。</summary>
        internal const int StaleDays = 7;

        /// <summary>清扫 tmp\preview 里 7 天前的旧产物（暂不清理仍被租约持有的临时产物）。</summary>
        public static void CleanStale()
        {
            try
            {
                string d = Dir;
                if (!Directory.Exists(d)) return;
                DateTime threshold = DateTime.UtcNow.AddDays(-StaleDays);
                foreach (string f in Directory.GetFiles(d))
                {
                    try { if (File.GetLastWriteTimeUtc(f) < threshold) File.Delete(f); } catch { }
                }
            }
            catch { }
        }
    }
}
