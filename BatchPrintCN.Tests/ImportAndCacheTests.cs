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
using System.Text;
using System.Threading;
using System.Windows.Input;
using BatchPrintCN;
using Xunit;

namespace BatchPrintCN.Tests
{
    /// <summary>
    /// G（V22–V24）回归：输入框粘贴不被全局拦截；文件夹拖入与按钮导入一致并计数；
    /// 缓存写入失败仍可预览、临时文件最后一个使用者关闭后清理；只改份数不重绘缩略图（缩略图签名）。合成样本，不启动真实打印。
    /// </summary>
    public sealed class ImportAndCacheTests : IDisposable
    {
        private readonly string _dir;

        public ImportAndCacheTests()
        {
            TestPaths.Init();
            _dir = Path.Combine(Path.GetTempPath(), "PrintPile-G-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            PreviewCache.ConvertOverride = null;
        }

        public void Dispose()
        {
            PreviewCache.ConvertOverride = null;
            try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
        }

        private static void WritePdf(string path, int pages)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string content = "BT /F1 12 Tf 72 760 Td (G test) Tj ET\n";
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

        // ===== V22: Ctrl+V 文本 vs 文件 =====

        [Fact]
        public void GlobalPasteShortcut_DoesNotInterceptTextEditingFocus_ButStillHandlesListPaste()
        {
            Assert.False(MainWindow.ShouldInterceptPaste(Key.V, ModifierKeys.Control, textEditingFocus: true));
            Assert.True(MainWindow.ShouldInterceptPaste(Key.V, ModifierKeys.Control, textEditingFocus: false));
            Assert.False(MainWindow.ShouldInterceptPaste(Key.C, ModifierKeys.Control, textEditingFocus: false));
            Assert.False(MainWindow.ShouldInterceptPaste(Key.V, ModifierKeys.None, textEditingFocus: false));
        }

        // ===== V22: 文件夹导入一致 + 计数 + 取消 =====

        [Fact]
        public void ImportPlanner_FolderAndExpandedFileList_SameResult_WithClearCounts()
        {
            string root = Path.Combine(_dir, "import");
            string sub = Path.Combine(root, "sub");
            Directory.CreateDirectory(sub);
            WritePdf(Path.Combine(root, "a.pdf"), 1);
            WritePdf(Path.Combine(sub, "b.pdf"), 2);
            File.WriteAllText(Path.Combine(root, "c.txt"), "synthetic text");
            File.WriteAllText(Path.Combine(root, "bad.xyz"), "unsupported");
            File.WriteAllText(Path.Combine(root, "fake.pdf"), "not a pdf magic");
            string missing = Path.Combine(root, "missing.pdf");

            var existing = new[] { Path.Combine(root, "a.pdf") };
            ImportSummary byFolder = FileImportPlanner.Plan(new[] { root }, existing);
            string[] expanded = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
            // 模拟“按钮选文件夹/展开后文件集合”两种入口：均应得到同一加入集合
            ImportSummary byFiles = FileImportPlanner.Plan(expanded, existing);

            Assert.Equal(byFolder.AddedPaths.OrderBy(x => x, StringComparer.OrdinalIgnoreCase),
                         byFiles.AddedPaths.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
            Assert.Equal(new[] { Path.Combine(sub, "b.pdf"), Path.Combine(root, "c.txt") }.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray(),
                         byFolder.AddedPaths.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray());
            Assert.Equal(1, byFolder.Duplicates);          // a.pdf 已存在
            Assert.Equal(2, byFolder.Unsupported);         // bad.xyz + fake.pdf
            Assert.Equal(0, byFolder.NoAccess);
            Assert.Equal(0, byFolder.Missing);

            ImportSummary withMissing = FileImportPlanner.Plan(new[] { root, missing }, existing);
            Assert.Equal(1, withMissing.Missing);
            Assert.Equal(2, withMissing.AddedPaths.Count);
        }

        [Fact]
        public void ImportPlanner_CountsDuplicatesWithinInput_AndLockedFileNoAccess()
        {
            string p = Path.Combine(_dir, "locked.pdf");
            WritePdf(p, 1);
            // 同一输入重复两次 → 第二次计重复
            ImportSummary dup = FileImportPlanner.Plan(new[] { p, p }, null);
            Assert.Single(dup.AddedPaths);
            Assert.Equal(1, dup.Duplicates);

            // 独占锁住文件（无法读取）→ 计入无权限/读不出，不加入
            using (var fs = new FileStream(p, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                ImportSummary locked = FileImportPlanner.Plan(new[] { p }, null);
                Assert.Empty(locked.AddedPaths);
                Assert.Equal(1, locked.NoAccess);
            }
        }

        [Fact]
        public void ImportPlanner_Cancellation_ReturnsNoAddedFiles()
        {
            string p = Path.Combine(_dir, "cancel.pdf");
            WritePdf(p, 1);
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                ImportSummary s = FileImportPlanner.Plan(new[] { p }, null, cts.Token);
                Assert.True(s.Cancelled);
                Assert.Empty(s.AddedPaths);
            }
        }

        // ===== V24: 缓存写入失败仍可预览、多窗口共享临时文件、最后关闭才清理 =====

        [Fact]
        public void CacheCopyFailure_TempFileSharedByTwoLeases_DeletedOnlyAfterLastClose_SourceIntact()
        {
            string source = Path.Combine(_dir, "source.docx");
            File.WriteAllBytes(source, new byte[] { 0x50, 0x4B, 0x03, 0x04, 1, 2, 3, 4 });
            byte[] original = File.ReadAllBytes(source);
            var job = new PrintJob { FilePath = source, Kind = DocKind.Word };
            string cached = Path.Combine(PreviewCache.Directory4Test, PreviewCache.KeyOf(job) + ".pdf");
            Directory.CreateDirectory(cached);   // 让 File.Copy(made, cached, true) 失败（目标是目录）
            string tempPdf = Path.Combine(_dir, "converted-temp.pdf");
            WritePdf(tempPdf, 2);
            int converts = 0;
            PreviewCache.ConvertOverride = (j, eng) => { converts++; return tempPdf; };
            try
            {
                bool fc1, fc2;
                string e1, e2;
                PreviewCache.Lease lease1 = PreviewCache.AcquirePdf(job, null, out fc1, out e1);
                Assert.NotNull(lease1);
                Assert.False(fc1);
                Assert.Equal(tempPdf, lease1.Path);
                Assert.True(File.Exists(lease1.Path));
                Assert.NotNull(e1);   // 如实回报缓存写入失败

                PreviewCache.Lease lease2 = PreviewCache.AcquirePdf(job, null, out fc2, out e2);
                Assert.NotNull(lease2);
                Assert.Equal(lease1.Path, lease2.Path);       // 同一次转换结果共享给第二个预览窗口
                Assert.Equal(1, converts);                    // 不重复转换

                lease1.Dispose();
                Assert.True(File.Exists(lease2.Path));        // 先关一个窗口：最后一个使用者仍可读
                Assert.True(new FileInfo(lease2.Path).Length > 0);

                lease2.Dispose();
                Assert.False(File.Exists(tempPdf));           // 最后一个窗口关闭后才清理临时文件
                Directory.Delete(cached, true);
                Assert.Equal(original, File.ReadAllBytes(source));   // 源文件完整
            }
            finally
            {
                PreviewCache.ConvertOverride = null;
                try { if (Directory.Exists(cached)) Directory.Delete(cached, true); } catch { }
            }
        }

        [Fact]
        public void CacheHit_ReusesConvertedPdf_WithoutCallingConversionAgain()
        {
            string source = Path.Combine(_dir, "cached.docx");
            File.WriteAllBytes(source, new byte[] { 0x50, 0x4B, 0x03, 0x04, 9, 9, 9, 9 });
            var job = new PrintJob { FilePath = source, Kind = DocKind.Word };
            string cached = Path.Combine(PreviewCache.Directory4Test, PreviewCache.KeyOf(job) + ".pdf");
            Directory.CreateDirectory(Path.GetDirectoryName(cached));
            WritePdf(cached, 1);
            int converts = 0;
            PreviewCache.ConvertOverride = (j, eng) => { converts++; return null; };
            try
            {
                bool fromCache; string err;
                PreviewCache.Lease lease = PreviewCache.AcquirePdf(job, null, out fromCache, out err);
                Assert.NotNull(lease);
                Assert.True(fromCache);
                Assert.Equal(cached, lease.Path);
                Assert.Equal(0, converts);
                Assert.Null(err);
            }
            finally
            {
                PreviewCache.ConvertOverride = null;
                try { File.Delete(cached); } catch { }
            }
        }

        // ===== V23: 只改份数不重绘缩略图（签名只由源与页序决定） =====

        [Fact]
        public void ThumbnailSignature_DependsOnlyOnSourceAndPageSequence_NotCopiesOrOtherOptions()
        {
            var pages = new[] { 0, 2, 3 };
            string sig = PreviewWindow.ThumbnailSignatureFor("doc.pdf", null, pages);
            // 份数/双面/方向等参数变化不会改变页序 → 签名相同（BuildThumbs 跳过重绘）
            string again = PreviewWindow.ThumbnailSignatureFor("doc.pdf", null, new List<int> { 0, 2, 3 });
            Assert.Equal(sig, again);
            // 页码范围变化 → 页序变化 → 签名变化（需要重绘）
            Assert.NotEqual(sig, PreviewWindow.ThumbnailSignatureFor("doc.pdf", null, new[] { 0, 2 }));
            // 源文件变化 → 签名变化
            Assert.NotEqual(sig, PreviewWindow.ThumbnailSignatureFor("other.pdf", null, pages));
        }
    }
}
