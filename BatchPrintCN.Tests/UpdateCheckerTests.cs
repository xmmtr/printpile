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
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BatchPrintCN;
using Xunit;

namespace BatchPrintCN.Tests
{
    /// <summary>
    /// UpdateChecker 更新清单解析与白名单测试（48/49/70 号令口径）。
    /// CheckAsync 经 FetchOverride 注入假网络（不碰真网）；用完必须置回 null。
    /// </summary>
    public sealed class UpdateCheckerTests
    {
        private static readonly Version V121 = new Version(1, 2, 1, 0);

        private static string Manifest(params string[] entries)
        {
            return "{\"versions\":[" + string.Join(",", entries) + "]}";
        }

        private const string GoodEntry = "{\"version\":\"9.9.9.9\",\"date\":\"2026-01-01\",\"url\":\"https://gitee.com/x/p.exe\",\"notes\":\"n\",\"active\":true}";

        // ===== Parse =====

        [Fact]
        public void Parse_ValidManifest_ReadsAllFields()
        {
            var list = UpdateChecker.Parse(Manifest(GoodEntry));
            Assert.Single(list);
            Assert.Equal("9.9.9.9", list[0].Version);
            Assert.Equal("2026-01-01", list[0].Date);
            Assert.Equal("https://gitee.com/x/p.exe", list[0].Url);
            Assert.Equal("n", list[0].Notes);
            Assert.True(list[0].Active);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("not json at all")]
        [InlineData("[]")]                       // 根不是对象
        [InlineData("{\"foo\":1}")]              // 无 versions 键
        [InlineData("{\"versions\":{}}")]        // versions 不是数组
        public void Parse_Malformed_ReturnsEmpty(string json)
        {
            Assert.Empty(UpdateChecker.Parse(json));
        }

        [Fact]
        public void Parse_InactiveFlag_Variants()
        {
            var list = UpdateChecker.Parse(Manifest(
                "{\"version\":\"1\",\"url\":\"u\",\"active\":false}",
                "{\"version\":\"2\",\"url\":\"u\",\"active\":1}",      // 数字非 0 也算开
                "{\"version\":\"3\",\"url\":\"u\",\"active\":0}"));   // 数字 0 = 关
            Assert.False(list[0].Active);
            Assert.True(list[1].Active);
            Assert.False(list[2].Active);
        }

        // ===== MalformedManifest（{"versions":[]} 是合法清单） =====

        [Theory]
        [InlineData("", true)]
        [InlineData(null, true)]
        [InlineData("garbage", true)]
        [InlineData("{}", true)]
        [InlineData("{\"versions\":[]}", false)]
        [InlineData("{\"versions\":[{\"version\":\"1\"}]}", false)]
        public void MalformedManifest_Forms(string json, bool expected)
        {
            Assert.Equal(expected, UpdateChecker.MalformedManifest(json));
        }

        // ===== 版本号解析 =====

        [Theory]
        [InlineData("1.2.1", true)]
        [InlineData("v1.2.1", true)]
        [InlineData(" 1.2.1 ", true)]
        [InlineData("1.2.1.0", true)]
        [InlineData("", false)]
        [InlineData(null, false)]
        [InlineData("beta", false)]
        [InlineData("5.0-beta", false)]     // 带后缀在正式版渠道解析不了
        public void TryVersion_Forms(string s, bool ok)
        {
            Assert.Equal(ok, UpdateChecker.TryVersion(s, out _));
        }

        [Fact]
        public void TryPrereleaseVersion_TakesMainNumberBeforeDash()
        {
            Assert.True(UpdateChecker.TryPrereleaseVersion("4.9.3.0-beta1", out var v));
            Assert.Equal(new Version(4, 9, 3, 0), v);
            Assert.False(UpdateChecker.TryPrereleaseVersion("1.2.3", out _));     // 无后缀不算预发布条目
            Assert.False(UpdateChecker.TryPrereleaseVersion("-beta", out _));     // 连主数字都没有
        }

        [Theory]
        [InlineData("9.9.9.9", false, true)]      // 正常版本两个渠道都认
        [InlineData("9.9.9.9", true, true)]
        [InlineData("5.0.0.0-beta1", false, false)]   // 预发布：正式渠道不认
        [InlineData("5.0.0.0-beta1", true, true)]     // 测试渠道按主数字认
        public void TryVersionOf_ChannelMatrix(string s, bool preview, bool ok)
        {
            Assert.Equal(ok, UpdateChecker.TryVersionOf(s, preview, out _));
        }

        // ===== NewestUsable =====

        [Fact]
        public void NewestUsable_PicksHighestActiveAllowed()
        {
            string m = Manifest(
                "{\"version\":\"3.0.0.0\",\"url\":\"https://gitee.com/x/a.exe\",\"active\":true}",
                "{\"version\":\"7.0.0.0\",\"url\":\"https://gitee.com/x/b.exe\",\"active\":true}",
                "{\"version\":\"5.0.0.0\",\"url\":\"https://gitee.com/x/c.exe\",\"active\":true}");
            var e = UpdateChecker.NewestUsable(m, V121);
            Assert.NotNull(e);
            Assert.Equal("7.0.0.0", e.Version);   // 清单乱序也取最大（防手工改坏）
        }

        [Fact]
        public void NewestUsable_SkipsInactiveBadVersionAndBadUrl()
        {
            Assert.Null(UpdateChecker.NewestUsable(Manifest(
                "{\"version\":\"9.0.0.0\",\"url\":\"https://gitee.com/x/a.exe\",\"active\":false}"), V121));   // inactive
            Assert.Null(UpdateChecker.NewestUsable(Manifest(
                "{\"version\":\"9.0.0.0\",\"url\":\"https://attacker.example/x.exe\",\"active\":true}"), V121));   // 白名单外
            Assert.Null(UpdateChecker.NewestUsable(Manifest(
                "{\"version\":\"who\",\"url\":\"https://gitee.com/x/a.exe\",\"active\":true}"), V121));   // 版本解析不了
        }

        [Fact]
        public void NewestUsable_NotGreaterThanCurrent_IsNull()
        {
            Assert.Null(UpdateChecker.NewestUsable(Manifest(GoodEntry), new Version(9, 9, 9, 9)));   // 等于当前也不提示
            Assert.NotNull(UpdateChecker.NewestUsable(Manifest(GoodEntry), new Version(9, 9, 9, 8)));
        }

        [Fact]
        public void NewestUsable_PreviewChannel_SeesPrereleaseEntries()
        {
            string m = Manifest("{\"version\":\"5.0.0.0-beta1\",\"url\":\"https://gitee.com/x/p.exe\",\"active\":true}");
            Assert.Null(UpdateChecker.NewestUsable(m, V121, false));
            var e = UpdateChecker.NewestUsable(m, V121, true);
            Assert.NotNull(e);
            Assert.Equal("5.0.0.0-beta1", e.Version);   // 展示保留原文
        }

        // ===== IsAllowedUrl（白名单） =====

        [Theory]
        [InlineData("https://gitee.com/x/y.exe", true)]
        [InlineData("https://mirror.gitee.com/x/y.exe", true)]     // 子域放行
        [InlineData("http://gitee.com/x/y.exe", true)]             // http 也是合法 scheme
        [InlineData("https://attacker.example/x.exe", false)]
        [InlineData("ftp://gitee.com/x.exe", false)]
        [InlineData("gitee.com/x.exe", false)]                     // 相对地址不行
        [InlineData("", false)]
        [InlineData(null, false)]
        [InlineData("javascript:alert(1)", false)]
        public void IsAllowedUrl_Whitelist(string url, bool expected)
        {
            Assert.Equal(expected, UpdateChecker.IsAllowedUrl(url));
        }

        // ===== Classify =====

        [Fact]
        public void Classify_TimeoutVsNetwork()
        {
            Assert.Equal(UpdateChecker.FailKind.Timeout, UpdateChecker.Classify(new TaskCanceledException()));
            Assert.Equal(UpdateChecker.FailKind.Timeout, UpdateChecker.Classify(new OperationCanceledException()));
            Assert.Equal(UpdateChecker.FailKind.Network, UpdateChecker.Classify(new HttpRequestException()));
            Assert.Equal(UpdateChecker.FailKind.Network, UpdateChecker.Classify(new Exception("任意")));
        }

        // ===== CheckAsync（FetchOverride 注入） =====

        [Fact]
        public async Task CheckAsync_FoundViaOverride()
        {
            UpdateChecker.FetchOverride = url => Task.FromResult(Manifest(GoodEntry));
            try
            {
                var r = await UpdateChecker.CheckAsync(V121);
                Assert.Equal(UpdateChecker.Outcome.Found, r.Outcome);
                Assert.Equal("9.9.9.9", r.Latest.Version);
            }
            finally { UpdateChecker.FetchOverride = null; }
        }

        [Fact]
        public async Task CheckAsync_GarbageBody_UpToDateUnrecognized()
        {
            UpdateChecker.FetchOverride = url => Task.FromResult("完全不是清单");
            try
            {
                var r = await UpdateChecker.CheckAsync(V121);
                Assert.Equal(UpdateChecker.Outcome.UpToDate, r.Outcome);
                Assert.True(r.Unrecognized);
            }
            finally { UpdateChecker.FetchOverride = null; }
        }

        [Fact]
        public async Task CheckAsync_AllCandidatesFail_FailedNetwork()
        {
            UpdateChecker.FetchOverride = url => Task.FromException<string>(new HttpRequestException("down"));
            try
            {
                var r = await UpdateChecker.CheckAsync(V121);
                Assert.Equal(UpdateChecker.Outcome.Failed, r.Outcome);
                Assert.Equal(UpdateChecker.FailKind.Network, r.Fail);
            }
            finally { UpdateChecker.FetchOverride = null; }
        }

        // ===== v1.2.2 修（2026-11-08 拍板）：更新包 sha256 完整性校验 =====

        /// <summary>测试临时目录：测试程序集旁 testwork（约定：测试临时文件只放这里或 %TEMP%）。</summary>
        private static string TestWorkDir()
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "testwork");
            Directory.CreateDirectory(dir);
            return dir;
        }

        /// <summary>SHA-256("abc") 标准测试向量（NIST FIPS 180-4；编写时已用 certutil 独立核对，不依赖被测实现算出）。</summary>
        private const string Sha256OfAbc = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

        /// <summary>造一个内容为 "abc" 的临时文件（0x61 0x62 0x63）。</summary>
        private static string WriteAbcFile(string name)
        {
            string p = Path.Combine(TestWorkDir(), name);
            File.WriteAllBytes(p, new byte[] { 0x61, 0x62, 0x63 });
            return p;
        }

        [Fact]
        public void Parse_Sha256Optional_ReadOrNull()
        {
            // v1.2.2 修（2026-11-08 拍板）：可选字段 sha256——带则原文读入（大小写不敏感的比较放在下载后校验里做），
            // 旧清单没有该字段 → null＝不校验（向前兼容：服务端 manifest 契约待同步加 sha256 字段）。
            string withSha = "{\"version\":\"9.9.9.9\",\"url\":\"https://gitee.com/x/p.exe\",\"notes\":\"n\",\"active\":true,"
                + "\"sha256\":\"BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD\"}";
            var a = UpdateChecker.Parse(Manifest(withSha));
            Assert.Single(a);
            Assert.Equal("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD", a[0].Sha256);

            var b = UpdateChecker.Parse(Manifest(GoodEntry));
            Assert.Single(b);
            Assert.Null(b[0].Sha256);
        }

        [Fact]
        public void VerifySha256_MatchingHash_PassesCaseInsensitive()
        {
            string file = WriteAbcFile("sha256-ok.bin");
            try
            {
                Assert.True(UpdateDownloader.VerifySha256(file, Sha256OfAbc));                        // 正确哈希（小写）
                Assert.True(UpdateDownloader.VerifySha256(file, Sha256OfAbc.ToUpperInvariant()));     // 大小写不敏感
            }
            finally { try { File.Delete(file); } catch { } }
        }

        [Fact]
        public void VerifySha256_BadCases_Fail()
        {
            // v1.2.2 修（2026-11-08 拍板）：错哈希/长度不对/非十六进制/期望值空/文件不存在一律不通过（宁可拒装不放过坏包）
            string file = WriteAbcFile("sha256-bad.bin");
            try
            {
                Assert.False(UpdateDownloader.VerifySha256(file, new string('a', 64)));               // 错哈希
                Assert.False(UpdateDownloader.VerifySha256(file, Sha256OfAbc.Substring(1)));          // 63 位（长度不对）
                Assert.False(UpdateDownloader.VerifySha256(file, "z" + Sha256OfAbc.Substring(1)));    // 非十六进制字符
                Assert.False(UpdateDownloader.VerifySha256(file, null));                              // 期望值为空（"不校验"的取舍在上层闸门）
                Assert.False(UpdateDownloader.VerifySha256(file, "   "));
                string absent = Path.Combine(TestWorkDir(), "sha256-absent-" + Guid.NewGuid().ToString("N") + ".bin");
                Assert.False(UpdateDownloader.VerifySha256(absent, Sha256OfAbc));                     // 文件不存在
            }
            finally { try { File.Delete(file); } catch { } }
        }

        [Fact]
        public async Task RunAsync_EntryWithoutSha256_SkipsVerification()
        {
            // v1.2.2 修（2026-11-08 拍板）：清单未带 sha256（向前兼容）→ 下载后不校验、行为照旧——
            // 假流连文件都没落盘也照常成功，证明旧清单不会被新校验误拦。
            UpdateDownloader.FetchOverride = (u, p, c) => Task.FromResult(UpdateDownloader.Outcome.Success("fake"));
            try
            {
                var e = new UpdateChecker.Entry { Version = "0.0.9.1", Url = "https://printpile.cn/a.exe", Active = true };
                UpdateDownloader.Outcome o = await UpdateDownloader.RunAsync(e, null, CancellationToken.None);
                Assert.True(o.Ok);
            }
            finally { UpdateDownloader.FetchOverride = null; }
        }

        [Fact]
        public async Task RunAsync_Sha256Match_Passes()
        {
            // 哈希对得上 → 照常返回成功进入安装段（临时包预置在 %TEMP% 的产品约定路径）
            string temp = UpdateDownloader.TempPathFor(new UpdateChecker.Entry { Version = "0.0.9.3", Url = "https://printpile.cn/a.exe" });
            File.WriteAllBytes(temp, new byte[] { 0x61, 0x62, 0x63 });   // "abc"
            UpdateDownloader.FetchOverride = (u, p, c) => Task.FromResult(UpdateDownloader.Outcome.Success("fake"));
            try
            {
                var e = new UpdateChecker.Entry { Version = "0.0.9.3", Url = "https://printpile.cn/a.exe", Active = true, Sha256 = Sha256OfAbc };
                UpdateDownloader.Outcome o = await UpdateDownloader.RunAsync(e, null, CancellationToken.None);
                Assert.True(o.Ok);
            }
            finally { UpdateDownloader.FetchOverride = null; try { File.Delete(temp); } catch { } }
        }

        [Fact]
        public async Task RunAsync_Sha256Mismatch_FailsAndDeletesTempFile()
        {
            // v1.2.2 修（2026-11-08 拍板）：内容与清单 sha256 对不上 → 走既有「下载失败可重试」分支，且半截临时文件必删
            string temp = UpdateDownloader.TempPathFor(new UpdateChecker.Entry { Version = "0.0.9.2", Url = "https://printpile.cn/a.exe" });
            File.WriteAllBytes(temp, new byte[] { 0x00, 0x01, 0x02 });   // 与 "abc" 的哈希对不上
            UpdateDownloader.FetchOverride = (u, p, c) => Task.FromResult(UpdateDownloader.Outcome.Success("fake"));
            try
            {
                var e = new UpdateChecker.Entry { Version = "0.0.9.2", Url = "https://printpile.cn/a.exe", Active = true, Sha256 = Sha256OfAbc };
                UpdateDownloader.Outcome o = await UpdateDownloader.RunAsync(e, null, CancellationToken.None);
                Assert.False(o.Ok);
                Assert.False(File.Exists(temp));   // 半截文件不许留在 %TEMP%
            }
            finally { UpdateDownloader.FetchOverride = null; try { File.Delete(temp); } catch { } }
        }
    }
}
