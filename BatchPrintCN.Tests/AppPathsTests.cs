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
using BatchPrintCN;
using Xunit;

namespace BatchPrintCN.Tests
{
    /// <summary>
    /// AppPaths 便携化目录初始化测试（V4.1/64 号）。
    /// 测试用便携目录与用户配置隔离，目录不可写时应直接报错。
    /// 旧数据迁移的"目标缺失才复制、源原样保留"幂等口径是重点。
    /// 注意：AppPaths 是进程级全局单例，本测试类操作 testwork/portable 下的 config/settings.json，
    /// 与其他测试类的串行由程序集级 DisableTestParallelization 保证。
    /// </summary>
    public sealed class AppPathsTests
    {
        [Fact]
        public void Init_PortableWritableBase_CreatesCanonicalDirectories()
        {
            TestPaths.Init();
            Assert.True(AppPaths.Portable);                        // bin 目录可写
            Assert.Equal(TestPaths.Root, AppPaths.Root);
            Assert.True(Directory.Exists(AppPaths.LogsDir));
            Assert.True(Directory.Exists(AppPaths.TmpDir));
            Assert.True(Directory.Exists(AppPaths.DataDir));
            Assert.True(Directory.Exists(AppPaths.PrintoutDir));
            Assert.True(Directory.Exists(AppPaths.ConfigDir));
            Assert.Equal(Path.Combine(AppPaths.ConfigDir, "settings.json"), AppPaths.SettingsPath);
            Assert.StartsWith("便携目录：", AppPaths.Describe());
        }

        [Fact]
        public void Init_IsolatedRoot_UnwritableDoesNotFallBackToUserProfile()
        {
            TestPaths.Init();
            // 根路径指向现有文件，确保即使以管理员身份运行也无法在其下创建 logs。
            string file = Path.Combine(TestPaths.Root, "not-a-directory");
            File.WriteAllText(file, "");
            try
            {
                Assert.ThrowsAny<IOException>(() => AppPaths.Init(file, useUserProfile: false));
                Assert.Equal(TestPaths.Root, AppPaths.Root);
            }
            finally { File.Delete(file); }
        }

        [Fact]
        public void Init_IsIdempotent()
        {
            TestPaths.Init();
            string root = AppPaths.Root, settings = AppPaths.SettingsPath;
            bool portable = AppPaths.Portable;
            TestPaths.Init();                                       // 二次调用不抛、不改结论
            Assert.Equal(root, AppPaths.Root);
            Assert.Equal(settings, AppPaths.SettingsPath);
            Assert.Equal(portable, AppPaths.Portable);
        }

        [Fact]
        public void Migration_PortableLegacySettings_CopiedOnlyWhenTargetMissing()
        {
            TestPaths.Init();
            string legacy = Path.Combine(AppPaths.Root, "settings.json");       // 旧便携布局：根下平铺
            string target = AppPaths.SettingsPath;

            // 干净起点：清掉目标，写入旧布局 v1 → Init 后应被搬进 config\
            if (File.Exists(target)) File.Delete(target);
            File.WriteAllText(legacy, "v1");
            TestPaths.Init();
            Assert.True(File.Exists(target));
            Assert.Equal("v1", File.ReadAllText(target));

            // 目标已存在时不再覆盖（幂等）：旧布局改 v2 也不会冲掉 config 里的 v1，且旧文件保留
            File.WriteAllText(legacy, "v2");
            TestPaths.Init();
            Assert.Equal("v1", File.ReadAllText(target));
            Assert.Equal("v2", File.ReadAllText(legacy));                       // 源原样保留不删

            // 收尾清理本次测试落在 bin 根下的旧布局文件，避免污染其他用例
            File.Delete(legacy);
        }
    }
}
