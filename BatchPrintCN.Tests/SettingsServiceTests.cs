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
using System.Text.Json;
using BatchPrintCN;
using Xunit;

namespace BatchPrintCN.Tests
{
    /// <summary>
    /// SettingsService 测试：全部纯解析函数 + 磁盘往返回归（跟随系统语言不被钉死 / 原子写不残留 .tmp）。
    /// 磁盘用例操作测试输出目录 testwork/portable 下的 config\settings.json（程序集串行保证无并发；
    /// SettingsService 是全局静态，本类按"写什么读什么"自洽，不依赖执行顺序）。
    /// </summary>
    public sealed class SettingsServiceTests
    {
        // ===== 语言三件套（修整8） =====

        [Theory]
        [InlineData("zh", AppLanguage.ZhCN)]
        [InlineData("en", AppLanguage.EnUS)]
        [InlineData("fr", AppLanguage.EnUS)]     // 只有中英两套资源，其余一律英文
        [InlineData("", AppLanguage.EnUS)]
        [InlineData(null, AppLanguage.EnUS)]
        public void FromCulture_TwoLetterIso(string iso, AppLanguage expected)
        {
            Assert.Equal(expected, SettingsService.FromCulture(iso));
        }

        [Theory]
        [InlineData(null, "zh", AppLanguage.ZhCN)]     // 无保存值 → 跟随系统
        [InlineData(null, "en", AppLanguage.EnUS)]
        [InlineData(AppLanguage.EnUS, "zh", AppLanguage.EnUS)]   // 已保存值优先，不被系统覆盖
        [InlineData(AppLanguage.ZhCN, "en", AppLanguage.ZhCN)]
        public void ResolveEffective_SavedWins(AppLanguage? saved, string iso, AppLanguage expected)
        {
            Assert.Equal(expected, SettingsService.ResolveEffective(saved, iso));
        }

        [Theory]
        [InlineData("zh", AppLanguage.ZhCN)]
        [InlineData("zh-CN", AppLanguage.ZhCN)]
        [InlineData("ZH-Hans", AppLanguage.ZhCN)]
        [InlineData("en", AppLanguage.EnUS)]
        [InlineData("en-US", AppLanguage.EnUS)]
        [InlineData("", null)]
        [InlineData(null, null)]
        [InlineData("de", null)]     // 未知值=没设置过，回退系统语言
        public void ParseSavedLanguage_Forms(string saved, AppLanguage? expected)
        {
            Assert.Equal(expected, SettingsService.ParseSavedLanguage(saved));
        }

        // ===== 关闭行为 / 自动检查 / 渠道 / 时刻 =====

        [Theory]
        [InlineData("ask", CloseBehavior.Ask)]
        [InlineData("minimize", CloseBehavior.Minimize)]
        [InlineData("exit", CloseBehavior.Exit)]
        [InlineData(null, CloseBehavior.Ask)]
        [InlineData("", CloseBehavior.Ask)]
        [InlineData("whatever", CloseBehavior.Ask)]   // 未知值按 Ask（老配置升级不改行为）
        public void ParseCloseBehavior_Forms(string saved, CloseBehavior expected)
        {
            Assert.Equal(expected, SettingsService.ParseCloseBehavior(saved));
        }

        [Theory]
        [InlineData(CloseBehavior.Ask, "ask")]
        [InlineData(CloseBehavior.Minimize, "minimize")]
        [InlineData(CloseBehavior.Exit, "exit")]
        public void CloseBehaviorToKey_RoundTrip(CloseBehavior b, string key)
        {
            Assert.Equal(key, SettingsService.CloseBehaviorToKey(b));
            Assert.Equal(b, SettingsService.ParseCloseBehavior(key));
        }

        [Theory]
        [InlineData(null, true)]     // 缺键＝默认开
        [InlineData(false, false)]
        [InlineData(true, true)]
        public void ParseAutoCheck_NullMeansDefaultOn(bool? saved, bool expected)
        {
            Assert.Equal(expected, SettingsService.ParseAutoCheck(saved));
        }

        [Theory]
        [InlineData("preview", UpdateChannel.Preview)]
        [InlineData("stable", UpdateChannel.Stable)]
        [InlineData(null, UpdateChannel.Stable)]
        [InlineData("junk", UpdateChannel.Stable)]
        public void ParseChannel_Forms(string saved, UpdateChannel expected)
        {
            Assert.Equal(expected, SettingsService.ParseChannel(saved));
        }

        [Fact]
        public void ChannelToKey_RoundTrip()
        {
            Assert.Equal("preview", SettingsService.ChannelToKey(UpdateChannel.Preview));
            Assert.Equal("stable", SettingsService.ChannelToKey(UpdateChannel.Stable));
        }

        [Fact]
        public void ParseUtc_Forms()
        {
            DateTime d = new DateTime(2026, 11, 8, 12, 0, 0, DateTimeKind.Utc);
            string iso = d.ToString("O");
            DateTime? back = SettingsService.ParseUtc(iso);
            Assert.NotNull(back);
            Assert.Equal(d, back.Value.ToUniversalTime());
            Assert.Null(SettingsService.ParseUtc(null));
            Assert.Null(SettingsService.ParseUtc(""));
            Assert.Null(SettingsService.ParseUtc("不是时间"));
        }

        [Fact]
        public void ResolveThemeName_MigrationFromOldThemeKey()
        {
            Assert.Equal("自定义蓝", SettingsService.ResolveThemeName("自定义蓝", AppTheme.Light));
            Assert.Equal("深色", SettingsService.ResolveThemeName(null, AppTheme.Dark));
            Assert.Equal("浅色", SettingsService.ResolveThemeName("  ", AppTheme.Light));
        }

        // ===== 磁盘往返回归（v1.2.2 修的两处 P1） =====

        [Fact]
        public void Save_WithNoSavedLanguage_WritesNullNotZh()
        {
            // 回归：老配置无语言键（"跟随系统"）→ Load → 改任意设置触发 Save →
            // 旧实现把 Language 钉成 "zh"，英语系统用户重启后语言被永久改中文。
            TestPaths.Init();
            string sp = AppPaths.SettingsPath;
            if (File.Exists(sp)) File.Delete(sp);
            try
            {
                File.WriteAllText(sp, "{}");
                SettingsService.Load();
                SettingsService.Save();
                using (var doc = JsonDocument.Parse(File.ReadAllText(sp)))
                {
                    JsonElement v;
                    bool has = doc.RootElement.TryGetProperty("Language", out v);
                    Assert.False(has && v.ValueKind != JsonValueKind.Null, "Language 应为 null/缺键，实际=" + File.ReadAllText(sp));
                }
            }
            finally { if (File.Exists(sp)) File.Delete(sp); }
        }

        [Fact]
        public void Save_IsAtomic_NoTmpLeftBehind()
        {
            // 回归：原子写（.tmp + File.Replace）——保存后不应残留 .tmp，目标文件应为完整 JSON
            TestPaths.Init();
            string sp = AppPaths.SettingsPath;
            if (File.Exists(sp)) File.Delete(sp);
            try
            {
                File.WriteAllText(sp, "{\"Language\":\"en\"}");
                SettingsService.Load();
                SettingsService.Save();
                Assert.False(File.Exists(sp + ".tmp"));
                using (var doc = JsonDocument.Parse(File.ReadAllText(sp)))
                {
                    Assert.Equal("en", doc.RootElement.GetProperty("Language").GetString());
                }
            }
            finally { if (File.Exists(sp)) File.Delete(sp); }
        }

        // ===== 虚拟打印机保存位置 =====

        [Fact]
        public void Printout_OldConfigDefaults_AskOnAndPortableDir()
        {
            // 老配置无两枚新键：目录＝默认便携目录、询问＝开（不改变既有行为）
            TestPaths.Init();
            string sp = AppPaths.SettingsPath;
            if (File.Exists(sp)) File.Delete(sp);
            try
            {
                File.WriteAllText(sp, "{}");
                SettingsService.Load();
                Assert.Equal(SettingsService.DefaultPrintoutDirectory, SettingsService.PrintoutDirectory);
                Assert.True(SettingsService.AskPrintoutEveryTime);
            }
            finally { if (File.Exists(sp)) File.Delete(sp); }
        }

        [Fact]
        public void Printout_CustomDirAndAskOff_RoundTripThroughFile()
        {
            TestPaths.Init();
            string sp = AppPaths.SettingsPath;
            if (File.Exists(sp)) File.Delete(sp);
            try
            {
                File.WriteAllText(sp, "{}");
                SettingsService.Load();
                string custom = Path.Combine(Path.GetTempPath(), "PrintPile-printout-test");
                SettingsService.SetPrintoutDirectory(custom);
                SettingsService.SetAskPrintoutEveryTime(false);
                Assert.Equal(custom, SettingsService.PrintoutDirectory);
                Assert.False(SettingsService.AskPrintoutEveryTime);

                SettingsService.Load();   // 从磁盘读回（两枚键已落盘）
                Assert.Equal(custom, SettingsService.PrintoutDirectory);
                Assert.False(SettingsService.AskPrintoutEveryTime);

                SettingsService.SetPrintoutDirectory(null);   // 空值＝恢复默认目录
                Assert.Equal(SettingsService.DefaultPrintoutDirectory, SettingsService.PrintoutDirectory);
                SettingsService.SetAskPrintoutEveryTime(true);
                Assert.True(SettingsService.AskPrintoutEveryTime);
            }
            finally
            {
                SettingsService.SetPrintoutDirectory(null);
                SettingsService.SetAskPrintoutEveryTime(true);
                if (File.Exists(sp)) File.Delete(sp);
            }
        }

        [Fact]
        public void Load_CorruptFile_FallsBackToDefaults_NoThrow()
        {
            TestPaths.Init();
            string sp = AppPaths.SettingsPath;
            if (File.Exists(sp)) File.Delete(sp);
            try
            {
                File.WriteAllText(sp, "{这不是 JSON");
                SettingsService.Load();   // 吞掉异常回默认，绝不抛
            }
            finally { if (File.Exists(sp)) File.Delete(sp); }
        }
    }
}
