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
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using BatchPrintCN;
using Xunit;

namespace BatchPrintCN.Tests
{
    /// <summary>
    /// F（V21）回归：反馈默认只打开网页；日志需脱敏、预览、本次明确确认后才发送一次；
    /// 覆盖新配置、旧配置、取消、确认、上传失败；全程使用合成日志与模拟上传端，不接触真实日志或网络。
    /// </summary>
    public sealed class FeedbackPrivacyTests : IDisposable
    {
        private readonly string _dir;
        private string _oldSettings;
        private bool _hadSettings;

        public FeedbackPrivacyTests()
        {
            TestPaths.Init();
            _dir = Path.Combine(Path.GetTempPath(), "PrintPile-F-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            string sp = AppPaths.SettingsPath;
            _hadSettings = File.Exists(sp);
            _oldSettings = _hadSettings ? File.ReadAllText(sp) : null;
        }

        public void Dispose()
        {
            FeedbackSite.OpenOverride = null;
            LogPackager.UploadOverride = null;
            LogPackager.DirectoryOverride = null;
            try
            {
                string sp = AppPaths.SettingsPath;
                if (_hadSettings) File.WriteAllText(sp, _oldSettings);
                else if (File.Exists(sp)) File.Delete(sp);
                SettingsService.Load();
            }
            catch { }
            try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
        }

        private string MakeLogs()
        {
            Directory.CreateDirectory(_dir);
            File.WriteAllText(Path.Combine(_dir, "app-20261223.log"),
                "[2026-12-23 10:00:00] 正在打印：客户甲-保密合同.pdf（PDF，份数 1）\n"
                + "[2026-12-23 10:00:01] 失败：C:\\Users\\Alice\\Documents\\客户清单.xlsx → 找不到打印机\n"
                + "[2026-12-23 10:00:02] 反馈日志包：已上传 key=feedback-logs/2026/secret-abc\n"
                + "[2026-12-23 10:00:03] URL https://example.test/feedback.html?logpkg=secretkey123&v=1.2.2\n");
            File.WriteAllText(Path.Combine(_dir, "app-20261222.log"),
                "[2026-12-22 09:00:00] 监视：来源＝监视（规则）→ 客户乙-内部报价.docx → 提交到 打印机\n");
            File.WriteAllText(Path.Combine(_dir, "notes.txt"), "无关文本文件：客户丙-备忘录.txt 不应进入日志包\n");
            return _dir;
        }

        [Fact]
        public void Sanitize_HidesPathsFileNamesAndUploadIdentifiers()
        {
            string raw = "失败：C:\\Users\\Alice\\Documents\\客户清单.xlsx → 找不到打印机\n"
                + "正在打印：客户甲-保密合同.pdf\n"
                + "已上传 key=feedback-logs/2026/secret-abc\n"
                + "URL https://example.test/feedback.html?logpkg=secretkey123&v=1.2.2\n";
            string clean = LogPackager.SanitizeText(raw);
            Assert.DoesNotContain("Alice", clean);
            Assert.DoesNotContain("客户清单", clean);
            Assert.DoesNotContain("客户甲", clean);
            Assert.DoesNotContain("secret-abc", clean);
            Assert.DoesNotContain("secretkey123", clean);
            Assert.Contains("<user-path>", clean);
            Assert.Contains("<redacted>", clean);
            Assert.Contains("<file>.pdf", clean);
        }

        [Fact]
        public void Sanitize_RedactsSpacedLocalAndNetworkPathsAndFileNames()
        {
            string text = LogPackager.SanitizeText(
                @"失败：C:\Users\开发 测试\内部 文档\竞价 合同.pdf" + "\n"
                + @"共享：\\server\报价 草稿\参数 清单.xlsx" + "\n"
                + @"预览：D:/临时 目录/内部 对照表.docx" + "\n"
                + "正在打印：投标 资料.pdf（份数 1）\n"
                + "已上传 key=feedback-logs/2026/opaque%2Bidentifier+part=\n"
                + "后续事件");
            foreach (string part in new[] { "开发", "测试", "内部", "竞价", "server", "报价", "参数", "临时", "投标", "资料", "opaque", "identifier", "part=" })
                Assert.DoesNotContain(part, text);
            Assert.Contains("后续事件", text);
        }

        [Fact]
        public async Task Confirmation_SendsOnlyThePreviewedSnapshot_AndDoesNotLogUploadKey()
        {
            string file = Path.Combine(_dir, "app-20261223.log");
            File.WriteAllText(file, "before-confirmation");
            byte[] uploaded = null;
            string marker = Guid.NewGuid().ToString("N");
            FeedbackSite.OpenOverride = u => true;
            LogPackager.DirectoryOverride = () => _dir;
            LogPackager.UploadOverride = z => { uploaded = z; return "feedback-logs/" + marker; };
            LogPackager.Preview preview = null;
            var jump = await FeedbackSite.OpenAsync(true, p =>
            {
                preview = p;
                File.AppendAllText(file, "\nappended-after-preview");
                File.WriteAllText(Path.Combine(_dir, "app-20261224.log"), "created-after-preview");
                return Task.FromResult(true);
            });
            Assert.Null(jump.UploadError);
            Assert.NotNull(uploaded);
            Assert.Equal(preview.Attachment.Size, uploaded.LongLength);
            Assert.Same(preview.Attachment.Zip, uploaded);
            Assert.Equal("before-confirmation", preview.SampleText);
            using var zip = new ZipArchive(new MemoryStream(uploaded), ZipArchiveMode.Read);
            Assert.Equal(preview.Files, zip.Entries.Select(e => e.Name));
            using var sr = new StreamReader(Assert.Single(zip.Entries).Open(), Encoding.UTF8);
            Assert.Equal("before-confirmation", sr.ReadToEnd());
            Assert.Equal(TestPaths.Root, AppPaths.Root);
            FileLogger.Shutdown();
            foreach (string path in Directory.GetFiles(AppPaths.LogsDir, "app-*.log"))
                Assert.DoesNotContain(marker, File.ReadAllText(path));
        }

        [Fact]
        public void Preview_IgnoresUnrelatedFilesAndLimitsTheDisplayedSelection()
        {
            File.WriteAllText(Path.Combine(_dir, "app-private notes.log"), "unrelated");
            for (int day = 1; day <= 31; day++)
                File.WriteAllText(Path.Combine(_dir, $"app-202612{day:00}.log"), "event");
            var preview = LogPackager.BuildPreview(_dir);
            Assert.True(preview.Ok);
            Assert.DoesNotContain("app-private notes.log", preview.Files);
            Assert.Equal(30, preview.FileCount);
            Assert.Equal(preview.FileCount, preview.Files.Count);
        }

        [Fact]
        public void Preview_OnlyIncludesAppLogs_RedactsSamples_AndDoesNotUpload()
        {
            MakeLogs();
            LogPackager.Preview p = LogPackager.BuildPreview(_dir);
            Assert.True(p.Ok);
            Assert.Equal(2, p.FileCount);
            Assert.Equal(new[] { "app-20261222.log", "app-20261223.log" }, p.Files.OrderBy(x => x).ToArray());
            Assert.DoesNotContain("notes.txt", p.Files);
            Assert.DoesNotContain("Alice", p.SampleText);
            Assert.DoesNotContain("客户甲", p.SampleText);
            Assert.DoesNotContain("客户乙", p.SampleText);
            Assert.DoesNotContain("secret-abc", p.SampleText);
            Assert.DoesNotContain("secretkey123", p.SampleText);
            Assert.DoesNotContain("客户丙", p.SampleText);   // 无关 txt 完全不进入预览
            Assert.False(string.IsNullOrWhiteSpace(p.SampleText));
        }

        [Fact]
        public void Build_ZipContainsOnlyRedactedAppLogs_NeverUnrelatedTextFiles()
        {
            MakeLogs();
            LogPackager.Package pkg = LogPackager.BuildPreview(_dir).Attachment;
            Assert.True(pkg.Ok);
            Assert.Equal(2, pkg.FileCount);
            using (var zip = new ZipArchive(new MemoryStream(pkg.Zip), ZipArchiveMode.Read))
            {
                Assert.Equal(2, zip.Entries.Count);
                Assert.All(zip.Entries, e => Assert.StartsWith("app-", e.Name));
                Assert.DoesNotContain(zip.Entries, e => e.Name == "notes.txt");
                var texts = new List<string>();
                foreach (ZipArchiveEntry e in zip.Entries)
                using (var sr = new StreamReader(e.Open(), Encoding.UTF8))
                    texts.Add(sr.ReadToEnd());
                string all = string.Join("\n", texts);
                Assert.DoesNotContain("Alice", all);
                Assert.DoesNotContain("客户甲", all);
                Assert.DoesNotContain("客户乙", all);
                Assert.DoesNotContain("secret-abc", all);
                Assert.DoesNotContain("secretkey123", all);
                Assert.Contains("<redacted>", all);
                Assert.Contains("<file>.pdf", all);
            }
        }

        [Fact]
        public void DefaultConfig_OpensWebpageOnly_ZeroUpload()
        {
            MakeLogs();
            // 新配置/缺键：默认 false（只打开反馈页）
            File.WriteAllText(AppPaths.SettingsPath, "{}");
            SettingsService.Load();
            Assert.False(SettingsService.FeedbackAutoLogs);

            string seenUrl = null;
            int uploads = 0;
            FeedbackSite.OpenOverride = u => { seenUrl = u; return true; };
            LogPackager.DirectoryOverride = () => _dir;
            LogPackager.UploadOverride = z => { uploads++; return "feedback-logs/selftest/key"; };

            FeedbackSite.Jump j = FeedbackSite.Open();
            Assert.True(j.BrowserLaunched);
            Assert.Equal(FeedbackSite.Url(), seenUrl);
            Assert.Equal(0, uploads);
            Assert.False(j.LogAttachmentRequested);
            Assert.Null(j.LogPackageKey);
            Assert.DoesNotContain("logpkg=", j.Url);
        }

        [Fact]
        public async Task OldConfigWithAutoLogsTrue_StillZeroUploadWithoutExplicitConfirmation()
        {
            MakeLogs();
            File.WriteAllText(AppPaths.SettingsPath, "{\"FeedbackAutoLogs\":true}");
            SettingsService.Load();
            Assert.True(SettingsService.FeedbackAutoLogs);   // 旧配置值可读为勾选态

            int uploads = 0;
            string seenUrl = null;
            FeedbackSite.OpenOverride = u => { seenUrl = u; return true; };
            LogPackager.DirectoryOverride = () => _dir;
            LogPackager.UploadOverride = z => { uploads++; return "feedback-logs/selftest/key"; };
            LogPackager.Preview p = LogPackager.BuildPreview(_dir);

            // 即使旧配置开启过自动上传，本次没有明确确认（无回调 / 取消）都零上传
            FeedbackSite.Jump noConfirm = await FeedbackSite.OpenAsync(true);
            Assert.True(noConfirm.ConfirmationRequired);
            Assert.True(noConfirm.LogPreviewShown);
            Assert.Equal(0, uploads);
            Assert.Null(noConfirm.LogPackageKey);
            Assert.DoesNotContain("logpkg=", seenUrl);

            bool previewSeen = false;
            FeedbackSite.Jump cancelled = await FeedbackSite.OpenAsync(true, pr =>
            {
                previewSeen = pr != null && pr.Ok && pr.FileCount == 2;
                return Task.FromResult(false);
            });
            Assert.True(previewSeen);
            Assert.True(cancelled.LogUploadCancelled);
            Assert.Equal(0, uploads);
            Assert.True(cancelled.BrowserLaunched);
            Assert.DoesNotContain("logpkg=", cancelled.Url);
            Assert.Equal(0, uploads);
        }

        [Fact]
        public async Task ConfirmedOnce_SendsExactlyOneSanitizedPackage_AndNeverRetries()
        {
            MakeLogs();
            int uploads = 0;
            byte[] got = null;
            string key = "feedback-logs/2026/ok-key";
            string seenUrl = null;
            FeedbackSite.OpenOverride = u => { seenUrl = u; return true; };
            LogPackager.DirectoryOverride = () => _dir;
            LogPackager.UploadOverride = z => { uploads++; got = z; return key; };
            int confirms = 0;
            string sampleInPreview = null;

            FeedbackSite.Jump j = await FeedbackSite.OpenAsync(true, p =>
            {
                confirms++;
                sampleInPreview = p.SampleText;
                return Task.FromResult(true);
            });

            Assert.Equal(1, confirms);
            Assert.Equal(1, uploads);                 // 确认一次只发一次
            Assert.NotNull(got);
            Assert.DoesNotContain("secret-abc", sampleInPreview);
            Assert.DoesNotContain("secretkey123", sampleInPreview);
            Assert.Equal(key, j.LogPackageKey);
            Assert.True(j.AutoLogAttempted);
            Assert.Contains("logpkg=" + Uri.EscapeDataString(key), j.Url);
            Assert.Equal(j.Url, seenUrl);
            Assert.Null(j.UploadError);
            // 包内容已脱敏
            using (var zip = new ZipArchive(new MemoryStream(got), ZipArchiveMode.Read))
            using (var sr = new StreamReader(zip.Entries[0].Open(), Encoding.UTF8))
            {
                string text = sr.ReadToEnd();
                Assert.DoesNotContain("Alice", text);
                Assert.DoesNotContain("secretkey123", text);
            }
        }

        [Fact]
        public async Task UploadFailure_IsReported_OpensPageWithoutLogPkg_AndAttemptsAtMostOnce()
        {
            MakeLogs();
            int uploads = 0;
            FeedbackSite.OpenOverride = u => true;
            LogPackager.DirectoryOverride = () => _dir;
            LogPackager.UploadOverride = z => { uploads++; throw new IOException("HTTP 503"); };

            FeedbackSite.Jump j = await FeedbackSite.OpenAsync(true, p => Task.FromResult(true));
            Assert.Equal(1, uploads);
            Assert.True(j.BrowserLaunched);
            Assert.Null(j.LogPackageKey);
            Assert.False(string.IsNullOrWhiteSpace(j.UploadError));
            Assert.DoesNotContain("logpkg=", j.Url);
        }
    }
}
