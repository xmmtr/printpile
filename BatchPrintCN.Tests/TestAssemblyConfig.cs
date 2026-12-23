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
using Xunit;

// 被测代码大量使用进程级全局静态（AppPaths.Init 一次性定根目录、SettingsService/日志单例等），
// 测试类之间并行会在静态初始化顺序上产生竞态。整个测试程序集串行执行（当前用例量级下耗时可忽略）。
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace BatchPrintCN.Tests
{
    internal static class TestPaths
    {
        internal static readonly string Root = Path.Combine(AppContext.BaseDirectory, "testwork", "portable");

        internal static void Init() => AppPaths.Init(Root, useUserProfile: false);
    }
}
