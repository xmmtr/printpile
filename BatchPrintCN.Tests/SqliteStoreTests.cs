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
using System.Linq;
using BatchPrintCN;
using Xunit;

namespace BatchPrintCN.Tests
{
    /// <summary>
    /// SqliteStore 集成式单元测试：真实 SQLite 库（测试输出目录 testwork/portable/data\history.db，每轮清库重来）。
    /// 覆盖：历史 CRUD + 打印机/时间范围/条数过滤 + 模板增删改 + meta 键值。
    /// 时间过滤用 now-8d（周外/十天内）与 now-30d（全外）做边界样本。
    /// </summary>
    public sealed class SqliteStoreTests
    {
        public SqliteStoreTests()
        {
            TestPaths.Init();
            // Microsoft.Data.Sqlite 按连接串维护连接池：上一用例的 using 关了句柄但池仍握着 db 文件，
            // 不清池直接 File.Delete 会抛"文件正被另一进程使用"。清池后再删库，每轮干净重来。
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (string f in new[] { "history.db", "history.db-wal", "history.db-shm" })
            {
                string p = Path.Combine(AppPaths.DataDir, f);
                if (File.Exists(p)) File.Delete(p);
            }
            SqliteStore.EnsureDb();
        }

        private static PrintRecord Rec(string name, string printer, DateTime time, bool ok = true)
        {
            return new PrintRecord
            {
                Name = name, Ext = ".pdf", Copies = 1, Pages = 2, Success = ok,
                Time = time, Printer = printer, Engine = "-", SourceFolder = "",
            };
        }

        // ===== 历史 CRUD 与过滤 =====

        [Fact]
        public void InsertAndQuery_RoundTrip_WithFilters()
        {
            SqliteStore.InsertHistory(Rec("today.pdf", "P1", DateTime.Now));
            SqliteStore.InsertHistory(Rec("week8d.pdf", "P2", DateTime.Now.AddDays(-8)));
            SqliteStore.InsertHistory(Rec("old30d.pdf", "P1", DateTime.Now.AddDays(-30), ok: false));

            Assert.Equal(3, SqliteStore.QueryHistory().Count);                        // all（默认 limit 500）
            Assert.Equal(2, SqliteStore.QueryHistory("P1").Count);                    // 打印机过滤（P1 两行：今天+30天前）
            Assert.Single(SqliteStore.QueryHistory("P2"));
            Assert.Single(SqliteStore.QueryHistory(null, "today"));                   // 只剩今天
            Assert.Single(SqliteStore.QueryHistory(null, "week"));                    // 8 天/30 天都出周
            Assert.Equal(2, SqliteStore.QueryHistory(null, "tendays").Count);         // 8 天在十天内
            Assert.Equal(2, SqliteStore.QueryHistory(null, "all", 2).Count);          // 条数上限
            Assert.Equal(3, SqliteStore.QueryHistory(null, "all", 0).Count);          // limit<=0＝无限制

            var rows = SqliteStore.QueryHistory();                                    // id 倒序＝最新插入在前
            Assert.Equal("old30d.pdf", rows[0].Name);
            Assert.False(rows[0].Success);
            Assert.Equal("today.pdf", rows[2].Name);
        }

        [Fact]
        public void FolderText_EmptyFolderShowsDash()
        {
            SqliteStore.InsertHistory(new PrintRecord
            {
                Name = "n.pdf", Ext = ".pdf", Copies = 1, Pages = 1, Success = true,
                Time = DateTime.Now, Printer = "P", Engine = "-", SourceFolder = @"D:\打印归档",
            });
            SqliteStore.InsertHistory(Rec("plain.pdf", "P", DateTime.Now));
            var rows = SqliteStore.QueryHistory();
            Assert.Equal(@"D:\打印归档", rows.First(r => r.Name == "n.pdf").Folder);
            Assert.Equal("—", rows.First(r => r.Name == "plain.pdf").FolderText);   // 空 folder 的显示兜底
        }

        [Fact]
        public void QueryPrinters_ReturnsDistinctUsedPrinters()
        {
            SqliteStore.InsertHistory(Rec("a.pdf", "PA", DateTime.Now));
            SqliteStore.InsertHistory(Rec("b.pdf", "PB", DateTime.Now));
            SqliteStore.InsertHistory(Rec("c.pdf", "PA", DateTime.Now));
            var ps = SqliteStore.QueryPrinters();
            Assert.Contains("PA", ps);
            Assert.Contains("PB", ps);
            Assert.Single(ps, p => p == "PA");   // 去重
        }

        // ===== 模板 =====

        [Fact]
        public void Template_SaveLoadOverwriteDelete()
        {
            SqliteStore.SaveTemplate("工单模板", new PrintOptions { ScalePercent = 77 });
            Assert.Contains("工单模板", SqliteStore.UserTemplateNames());
            Assert.False(SqliteStore.IsBuiltinTemplate("工单模板"));

            var loaded = SqliteStore.LoadTemplates();
            Assert.Single(loaded);
            Assert.Equal(77, loaded[0].Options.ScalePercent);

            SqliteStore.SaveTemplate("工单模板", new PrintOptions { ScalePercent = 88 });   // 同名覆盖
            Assert.Single(SqliteStore.UserTemplateNames());
            Assert.Equal(88, SqliteStore.LoadTemplates()[0].Options.ScalePercent);

            SqliteStore.DeleteTemplate("工单模板");
            Assert.Empty(SqliteStore.UserTemplateNames());
            Assert.Empty(SqliteStore.LoadTemplates());
        }

        // ===== meta 键值 =====

        [Fact]
        public void Meta_SetGet_MissingKeyNull()
        {
            Assert.Null(SqliteStore.GetMeta("无此键"));
            SqliteStore.SetMeta("k1", "v1");
            Assert.Equal("v1", SqliteStore.GetMeta("k1"));
            SqliteStore.SetMeta("k1", "v2");   // 覆盖
            Assert.Equal("v2", SqliteStore.GetMeta("k1"));
        }
    }
}
