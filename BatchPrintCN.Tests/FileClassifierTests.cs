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
using System.IO;
using System.Text;
using BatchPrintCN;
using Xunit;

namespace BatchPrintCN.Tests
{
    /// <summary>
    /// FileClassifier 分类器集成式单元测试：真实落盘临时文件（扩展名 + 魔数双重校验）。
    /// 现状口径（钉住防漂移）：
    /// · 有签名格式（pdf/office/rtf/常见图片）扩展名与文件头必须同时匹配；
    /// · 无签名格式（txt/csv/odt/ods/odp/emf/wmf）按扩展名接受，但**文件必须可读且非 0 字节**；
    /// · 扩展名大小写不敏感；文件不可读/不存在 → 不支持。
    /// 临时文件写在测试程序集旁的 testwork 目录（与进程同完整性级别，绕开 %TEMP% 跨完整性写限制的旧坑）。
    /// </summary>
    public sealed class FileClassifierTests : IDisposable
    {
        private readonly string _workDir;

        public FileClassifierTests()
        {
            _workDir = Path.Combine(AppContext.BaseDirectory, "testwork", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_workDir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_workDir, true); } catch { /* 清理失败不判失败 */ }
        }

        private string Make(string name, byte[] content)
        {
            string p = Path.Combine(_workDir, name);
            File.WriteAllBytes(p, content ?? new byte[0]);
            return p;
        }

        private static byte[] Utf8(string s) { return Encoding.UTF8.GetBytes(s); }

        private static byte[] Header(params byte[] sig)
        {
            // 魔数 + 一段填充，保证文件长度 ≥ 8（ReadHead 读 8 字节）
            var b = new byte[Math.Max(sig.Length, 16)];
            Array.Copy(sig, b, sig.Length);
            return b;
        }

        // ===== PDF =====

        [Theory]
        [InlineData("a.pdf")]
        [InlineData("A.PDF")]        // 扩展名大小写不敏感
        [InlineData("报告.pdf")]     // 中文文件名
        public void GetKind_Pdf_WithMagic_ReturnsPdf(string name)
        {
            var p = Make(name, Header(0x25, 0x50, 0x44, 0x46, 0x2D));   // %PDF-
            Assert.Equal(DocKind.Pdf, FileClassifier.GetKind(p));
            Assert.True(FileClassifier.IsSupported(p));
        }

        [Fact]
        public void GetKind_PdfExt_WrongMagic_Rejected()
        {
            var p = Make("fake.pdf", Header(0x50, 0x4B, 0x03, 0x04));   // ZIP 头冒充 PDF
            Assert.Null(FileClassifier.GetKind(p));
            Assert.False(FileClassifier.IsSupported(p));
        }

        // ===== OOXML / OLE Office =====

        [Theory]
        [InlineData("d.docx", DocKind.Word)]
        [InlineData("d.xlsx", DocKind.Excel)]
        [InlineData("d.pptx", DocKind.Ppt)]
        public void GetKind_Ooxml_WithZipMagic(string name, DocKind kind)
        {
            var p = Make(name, Header(0x50, 0x4B, 0x03, 0x04));         // PK\x03\x04
            Assert.Equal(kind, FileClassifier.GetKind(p));
        }

        [Theory]
        [InlineData("d.doc", DocKind.Word)]
        [InlineData("d.xls", DocKind.Excel)]
        [InlineData("d.ppt", DocKind.Ppt)]
        public void GetKind_Ole_WithCompoundMagic(string name, DocKind kind)
        {
            var p = Make(name, Header(0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1));
            Assert.Equal(kind, FileClassifier.GetKind(p));
        }

        [Fact]
        public void GetKind_OoxmlExt_WrongMagic_Rejected()
        {
            var p = Make("fake.docx", Header(0x25, 0x50, 0x44, 0x46, 0x2D));
            Assert.Null(FileClassifier.GetKind(p));
        }

        // ===== RTF / 文本类（无签名，按扩展名） =====

        [Fact]
        public void GetKind_Rtf_WithMagic_ReturnsWord()
        {
            var p = Make("a.rtf", Utf8("{\\rtf1\\ansi}"));
            Assert.Equal(DocKind.Word, FileClassifier.GetKind(p));
        }

        [Fact]
        public void GetKind_RtfExt_WrongMagic_Rejected()
        {
            var p = Make("a.rtf", Utf8("not rtf at all"));
            Assert.Null(FileClassifier.GetKind(p));
        }

        [Theory]
        [InlineData("a.txt", DocKind.Text)]
        [InlineData("a.csv", DocKind.Excel)]
        [InlineData("a.odt", DocKind.Word)]
        [InlineData("a.ods", DocKind.Excel)]
        [InlineData("a.odp", DocKind.Ppt)]
        public void GetKind_SignaturelessFormats_ByExtension(string name, DocKind kind)
        {
            var p = Make(name, Utf8("some textual content"));
            Assert.Equal(kind, FileClassifier.GetKind(p));
        }

        [Fact]
        public void GetKind_EmptyFile_Rejected_EvenForTextFormats()
        {
            // 现状口径：ReadHead 对 0 字节文件返回 null → 不支持（含按扩展名接受的 txt/csv）
            var p = Make("empty.txt", new byte[0]);
            Assert.Null(FileClassifier.GetKind(p));
            Assert.False(FileClassifier.IsSupported(p));
        }

        // ===== 图片（各自魔数） =====

        [Theory]
        [InlineData("a.png", new byte[] { 0x89, 0x50, 0x4E, 0x47 }, DocKind.Image)]
        [InlineData("a.jpg", new byte[] { 0xFF, 0xD8, 0xFF }, DocKind.Image)]
        [InlineData("a.jpeg", new byte[] { 0xFF, 0xD8, 0xFF }, DocKind.Image)]
        [InlineData("a.bmp", new byte[] { 0x42, 0x4D }, DocKind.Image)]
        [InlineData("a.gif", new byte[] { 0x47, 0x49, 0x46, 0x38 }, DocKind.Image)]
        [InlineData("a.tif", new byte[] { 0x49, 0x49, 0x2A, 0x00 }, DocKind.Image)]     // 小端
        [InlineData("a.tiff", new byte[] { 0x4D, 0x4D, 0x00, 0x2A }, DocKind.Image)]    // 大端
        public void GetKind_Images_WithMagic(string name, byte[] sig, DocKind kind)
        {
            var p = Make(name, Header(sig));
            Assert.Equal(kind, FileClassifier.GetKind(p));
        }

        [Fact]
        public void GetKind_Webp_RiffWebP_ReturnsImage()
        {
            var h = Header(0x52, 0x49, 0x46, 0x46, 0x00, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50);  // RIFF....WEBP
            var p = Make("a.webp", h);
            Assert.Equal(DocKind.Image, FileClassifier.GetKind(p));
        }

        [Fact]
        public void GetKind_Webp_RiffButNotWebP_Rejected()
        {
            var h = Header(0x52, 0x49, 0x46, 0x46, 0x00, 0x00, 0x00, 0x00, 0x57, 0x41, 0x56, 0x45);  // RIFF....WAVE
            var p = Make("a.webp", h);
            Assert.Null(FileClassifier.GetKind(p));
        }

        [Fact]
        public void GetKind_EmfWmf_ByExtension_AnyBytes()
        {
            Assert.Equal(DocKind.Image, FileClassifier.GetKind(Make("a.emf", Utf8("whatever"))));
            Assert.Equal(DocKind.Image, FileClassifier.GetKind(Make("a.wmf", Utf8("whatever"))));
        }

        [Fact]
        public void GetKind_PngExt_WrongMagic_Rejected()
        {
            Assert.Null(FileClassifier.GetKind(Make("a.png", Utf8("plain text"))));
        }

        // ===== 未知扩展名 / 不存在 =====

        [Fact]
        public void GetKind_UnknownExtension_Rejected()
        {
            Assert.Null(FileClassifier.GetKind(Make("a.zip", Header(0x50, 0x4B, 0x03, 0x04))));
            Assert.Null(FileClassifier.GetKind(Make("noext", Utf8("data"))));
        }

        [Fact]
        public void IsSupported_NonexistentFile_False()
        {
            Assert.False(FileClassifier.IsSupported(Path.Combine(_workDir, "不存在.pdf")));
        }

        // ===== CreateJob =====

        [Fact]
        public void CreateJob_ValidPdf_PopulatesJob()
        {
            var p = Make("job.pdf", Header(0x25, 0x50, 0x44, 0x46, 0x2D));
            var job = FileClassifier.CreateJob(p);
            Assert.NotNull(job);
            Assert.Equal(DocKind.Pdf, job.Kind);
            Assert.Equal(p, job.FilePath);
            Assert.True(job.Size >= 16);
        }

        [Fact]
        public void CreateJob_Unsupported_ReturnsNull()
        {
            var p = Make("bad.pdf", Utf8("nope"));
            Assert.Null(FileClassifier.CreateJob(p));
        }
    }
}
