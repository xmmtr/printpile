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
using System.Threading;
using BatchPrintCN;
using Xunit;

namespace BatchPrintCN.Tests
{
    /// <summary>
    /// 任务 B 回归：监视文件夹逐份接单、提交成功后才归档、归档区排除与源文件身份核对。
    /// 全部使用合成临时文件与模拟回调，不启动真实打印、不触碰用户目录；观察者/定时器由 WatchersDisabledForTest 关闭，
    /// 测试手动调用 RescanNow / Pump / CompleteTask / PumpMoves（真实实时事件另有一条独立用例）。
    /// </summary>
    public sealed class WatchEngineTests
    {
        private sealed class Sandbox : IDisposable
        {
            private readonly Func<string> _oldStoreOverride;
            public readonly string Root;
            public readonly string Dir;
            public readonly string DoneDir;
            public readonly WatchRule Rule;
            public DateTime ClockNow;
            public bool Busy;
            public Func<WatchEngine.WatchTask, WatchEngine.WatchOfferResult> OfferOverride;
            public readonly List<WatchEngine.WatchTask> Offers = new List<WatchEngine.WatchTask>();
            public readonly List<WatchEngine.WatchTask> Accepted = new List<WatchEngine.WatchTask>();
            public readonly List<WatchEngine.WatchTask> Deferred = new List<WatchEngine.WatchTask>();
            public readonly List<WatchEngine.WatchTask> Rejected = new List<WatchEngine.WatchTask>();
            public readonly List<string> Moves = new List<string>();

            public Sandbox(string tag, bool watchersEnabled = false)
            {
                TestPaths.Init();
                Root = Path.Combine(Path.GetTempPath(), "PrintPile-Watch-" + tag + "-" + Guid.NewGuid().ToString("N"));
                Dir = Path.Combine(Root, "watch");
                DoneDir = Path.Combine(Dir, WatchRules.DoneFolderName);
                Directory.CreateDirectory(Dir);
                Directory.CreateDirectory(DoneDir);

                _oldStoreOverride = WatchRuleStore.PathOverride;
                WatchEngine.ResetForTest();
                WatchEngine.WatchersDisabledForTest = !watchersEnabled;
                WatchRuleStore.PathOverride = () => Path.Combine(Root, "watch-rules.json");

                ClockNow = new DateTime(2026, 12, 22, 9, 0, 0, DateTimeKind.Local);
                Rule = WatchRule.New(Dir);
                Rule.Name = tag;
                Rule.Types = "*.txt";
                Rule.IncludeSubfolders = true;
                Rule.MoveAfterPrint = true;

                WatchEngine.Clock = () => ClockNow;
                WatchEngine.Busy = () => Busy;
                WatchEngine.MoveProbe = (r, p) => Moves.Add(p);
                WatchEngine.Fire = HandleFire;
            }

            private WatchEngine.WatchOfferResult HandleFire(WatchEngine.WatchTask task)
            {
                Offers.Add(task);
                if (OfferOverride != null) return OfferOverride(task);
                if (Busy)
                {
                    Deferred.Add(task);
                    return WatchEngine.WatchOfferResult.Busy;
                }
                Busy = true;
                Accepted.Add(task);
                return WatchEngine.WatchOfferResult.Accepted;
            }

            public string Write(string relativePath, string content = "synthetic fixture")
            {
                string path = Path.Combine(Dir, relativePath);
                string parent = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                File.WriteAllText(path, content);
                return path;
            }

            public void Scan()
            {
                WatchRuleStore.Save(new List<WatchRule> { Rule });
                WatchEngine.RescanNow();
            }

            public void Pump()
            {
                ClockNow = ClockNow.AddSeconds(1);
                WatchEngine.Pump();
                WatchEngine.PumpMoves();
            }

            public void Complete(WatchEngine.WatchTask task, WatchEngine.WatchTaskOutcome outcome = WatchEngine.WatchTaskOutcome.Submitted)
            {
                WatchEngine.CompleteTask(task.TaskId, task.Identity, outcome);
            }

            public void Dispose()
            {
                WatchEngine.ResetForTest();
                WatchEngine.Stop();
                WatchRuleStore.PathOverride = _oldStoreOverride;
                try { if (Directory.Exists(Root)) Directory.Delete(Root, true); } catch { }
            }
        }

        [Fact]
        public void ThreeStableFiles_FirstAccepted_RemainingStayPending_OnlyAcceptedTaskArchivesAfterSuccess()
        {
            using (var sb = new Sandbox("three"))
            {
                string f1 = sb.Write("1.txt");
                string f2 = sb.Write("2.txt");
                string f3 = sb.Write("3.txt");
                sb.Scan();
                Assert.Equal(3, WatchEngine.PendingCount(sb.Rule.Id));
                Assert.Empty(sb.Accepted);
                Assert.Empty(sb.Rejected);

                sb.Pump();
                var st = WatchEngine.StatsOf(sb.Rule.Id);
                Assert.Single(sb.Accepted);                         // 只接首份
                Assert.Equal(2, WatchEngine.PendingCount(sb.Rule.Id)); // 另两份留在候选
                Assert.Empty(sb.Rejected);
                Assert.Equal(1, st.Fired);
                Assert.Equal(0, st.Rejected);
                Assert.Equal(0, st.Moved);
                Assert.Empty(sb.Moves);                             // 成功回调前不得归档
                Assert.True(WatchEngine.HandledNow(sb.Accepted[0].Path));
                Assert.Equal(1, new[] { f1, f2, f3 }.Count(WatchEngine.HandledNow));

                // 依次回报提交成功、释放忙碌：每份只接一次、每次成功后归档一次
                for (int i = 0; i < 3; i++)
                {
                    Assert.Equal(i + 1, sb.Accepted.Count);
                    var task = sb.Accepted[i];
                    sb.Complete(task);
                    sb.Busy = false;
                    WatchEngine.PumpMoves();                        // 空闲时归档刚提交成功的那一份
                    Assert.Equal(i + 1, sb.Moves.Count);
                    Assert.Equal(task.Path, sb.Moves[i]);
                    if (i < 2) sb.Pump();
                }

                Assert.Equal(3, sb.Accepted.Count);
                Assert.Equal(3, sb.Accepted.Select(t => t.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count());
                Assert.Equal(3, sb.Accepted.Select(t => t.TaskId).Distinct(StringComparer.Ordinal).Count());
                Assert.Equal(0, WatchEngine.PendingCount(sb.Rule.Id));
                Assert.Equal(3, sb.Moves.Count);
                Assert.Equal(3, WatchEngine.StatsOf(sb.Rule.Id).Moved);
                Assert.Equal(3, WatchEngine.StatsOf(sb.Rule.Id).Completed);
                Assert.All(new[] { f1, f2, f3 }, p => Assert.True(WatchEngine.HandledNow(p)));
            }
        }

        [Fact]
        public void ArrivalOrderReversed_StillAcceptsEachFileOnce()
        {
            using (var sb = new Sandbox("order"))
            {
                sb.Write("c.txt");
                sb.Write("b.txt");
                sb.Write("a.txt");
                sb.Scan();
                for (int i = 0; i < 3; i++)
                {
                    sb.Pump();
                    Assert.Equal(i + 1, sb.Accepted.Count);
                    WatchEngine.CompleteTask(sb.Accepted[i].TaskId, sb.Accepted[i].Identity, WatchEngine.WatchTaskOutcome.Submitted);
                    sb.Busy = false;
                }
                Assert.Equal(3, sb.Accepted.Count);
                Assert.Equal(0, WatchEngine.PendingCount(sb.Rule.Id));
            }
        }

        [Fact]
        public void BusyCallbackResult_KeepsCandidateForNextPump_AndDoesNotArchive()
        {
            using (var sb = new Sandbox("busy"))
            {
                string path = sb.Write("doc.txt");
                sb.Scan();
                int calls = 0;
                sb.OfferOverride = t =>
                {
                    calls++;
                    return calls == 1 ? WatchEngine.WatchOfferResult.Busy : WatchEngine.WatchOfferResult.Accepted;
                };
                sb.Pump();                                          // 第一拍回 Busy：候选保留
                Assert.Equal(1, WatchEngine.PendingCount(sb.Rule.Id));
                Assert.Empty(sb.Accepted);
                Assert.True(sb.Moves.Count == 0);
                Assert.False(WatchEngine.HandledNow(path));
                Assert.Equal(0, WatchEngine.StatsOf(sb.Rule.Id).Fired);

                sb.OfferOverride = null;
                sb.Busy = false;
                sb.Pump();                                          // 下一拍正常接受
                Assert.Single(sb.Accepted);
                Assert.Equal(0, WatchEngine.PendingCount(sb.Rule.Id));
                Assert.Empty(sb.Moves);                             // 未收到成功回调前不归档
            }
        }

        [Fact]
        public void RejectedOffer_DropsCandidate_MarksHandled_AndNeverRequestsArchive()
        {
            using (var sb = new Sandbox("reject"))
            {
                string path = sb.Write("doc.txt");
                sb.Scan();
                sb.OfferOverride = t => WatchEngine.WatchOfferResult.Rejected;
                sb.Pump();
                Assert.Equal(0, WatchEngine.PendingCount(sb.Rule.Id));
                Assert.Empty(sb.Accepted);
                Assert.Single(sb.Offers);
                Assert.Equal(1, WatchEngine.StatsOf(sb.Rule.Id).Rejected);
                Assert.True(WatchEngine.HandledNow(path));           // 同一版本不因重扫反复尝试
                sb.Busy = false;
                WatchEngine.PumpMoves();
                Assert.Empty(sb.Moves);
                sb.Scan();                                          // 重扫同一版本仍不接单
                sb.Pump();
                Assert.Single(sb.Offers);
                Assert.Equal(0, WatchEngine.PendingCount(sb.Rule.Id));
            }
        }

        [Theory]
        [InlineData("Failed")]
        [InlineData("Cancelled")]
        [InlineData("Unknown")]
        public void NonSubmittedOutcome_DoesNotArchive(string outcomeName)
        {
            var outcome = (WatchEngine.WatchTaskOutcome)Enum.Parse(typeof(WatchEngine.WatchTaskOutcome), outcomeName);
            using (var sb = new Sandbox("non-submit"))
            {
                string path = sb.Write("doc.txt");
                sb.Scan();
                sb.Pump();
                Assert.Single(sb.Accepted);
                sb.Complete(sb.Accepted[0], outcome);
                sb.Busy = false;
                WatchEngine.PumpMoves();
                Assert.True(File.Exists(path));
                Assert.Empty(sb.Moves);
                Assert.Equal(0, WatchEngine.StatsOf(sb.Rule.Id).Moved);
                Assert.Equal(1, WatchEngine.StatsOf(sb.Rule.Id).Failed);
                Assert.Equal(0, WatchEngine.StatsOf(sb.Rule.Id).Completed);
            }
        }

        [Fact]
        public void StopAfterSuccessfulSubmission_BeforeFinish_DoesNotArchiveOrReplay()
        {
            using var sb = new Sandbox("stop-after-submit");
            string path = sb.Write("doc.txt");
            sb.Scan();
            sb.Pump();
            var task = Assert.Single(sb.Accepted);
            var coordinator = new BatchCoordinator();
            var batch = coordinator.TryReserve("fake", true);
            var job = new PrintJob { FilePath = path };
            Assert.True(coordinator.TrySeal(batch, new PrintOptions(), new[] { job }));
            var result = new PrintRunResult { Ok = 1, Records = { new PrintRecord { Success = true } } };

            // 最后一页已经提交，在回调归档前按停止。即使本次枚举看不到作业也不能移动原件。
            MainWindow.ReviewStoppedBatch(batch, result, new QueueCancelResult());
            sb.Complete(task, MainWindow.ClassifyWatchOutcome(result));
            sb.Busy = false;
            WatchEngine.PumpMoves();
            sb.Scan();
            sb.Pump();

            Assert.True(File.Exists(path));
            Assert.Empty(sb.Moves);
            Assert.Single(sb.Offers);
            Assert.Equal(0, WatchEngine.StatsOf(sb.Rule.Id).Completed);
            Assert.Same(job, Assert.Single(result.PendingReview));
            Assert.Empty(result.Remaining);
        }

        [Fact]
        public void SourceChangedBeforeSuccessCallback_DoesNotArchiveNewFile()
        {
            using (var sb = new Sandbox("replaced1"))
            {
                string path = sb.Write("doc.txt", "version-one");
                sb.Scan();
                sb.Pump();
                Assert.Single(sb.Accepted);
                File.WriteAllText(path, "version-two-different-size");
                Assert.True(WatchEngine.StatsOf(sb.Rule.Id).Fired == 1);
                sb.Complete(sb.Accepted[0]);                        // 成功回调携带的是旧身份
                sb.Busy = false;
                WatchEngine.PumpMoves();
                Assert.True(File.Exists(path));
                Assert.False(File.Exists(Path.Combine(sb.DoneDir, "doc.txt")));
                Assert.Empty(sb.Moves);
                Assert.Equal(0, WatchEngine.StatsOf(sb.Rule.Id).Moved);
                Assert.Equal(1, WatchEngine.StatsOf(sb.Rule.Id).MoveSkipped);
            }
        }

        [Fact]
        public void SourceReplacedAfterSuccessBeforeMove_DoesNotArchiveNewFile()
        {
            using (var sb = new Sandbox("replaced2"))
            {
                string path = sb.Write("doc.txt", "version-one");
                sb.Scan();
                sb.Pump();
                var task = sb.Accepted[0];
                sb.Complete(task);                                  // 成功回调时身份一致，进入归档队列
                File.WriteAllText(path, "version-two-different-size");
                sb.Busy = false;
                WatchEngine.PumpMoves();                            // 归档前再次核对身份：拒绝搬走新文件
                Assert.True(File.Exists(path));
                Assert.False(File.Exists(Path.Combine(sb.DoneDir, "doc.txt")));
                Assert.Empty(sb.Moves);
                Assert.Equal(0, WatchEngine.StatsOf(sb.Rule.Id).Moved);
                Assert.Equal(1, WatchEngine.StatsOf(sb.Rule.Id).MoveSkipped);
            }
        }

        [Fact]
        public void CompletionWithWrongTaskIdOrIdentity_IsIgnored_ThenCorrectCallbackArchives()
        {
            using (var sb = new Sandbox("callback-id"))
            {
                WatchEngine.MoveProbe = null;                       // 走真实归档，核对任务标识与版本后才移动
                string path = sb.Write("doc.txt");
                sb.Scan();
                sb.Pump();
                var task = sb.Accepted[0];
                WatchEngine.CompleteTask("not-the-task-id", task.Identity, WatchEngine.WatchTaskOutcome.Submitted);
                WatchEngine.CompleteTask(task.TaskId, "wrong-source-version", WatchEngine.WatchTaskOutcome.Submitted);
                sb.Busy = false;
                WatchEngine.PumpMoves();
                Assert.Equal(0, WatchEngine.StatsOf(sb.Rule.Id).Completed);
                Assert.True(File.Exists(path));
                Assert.False(File.Exists(Path.Combine(sb.DoneDir, "doc.txt")));

                WatchEngine.CompleteTask(task.TaskId, task.Identity, WatchEngine.WatchTaskOutcome.Submitted);
                WatchEngine.PumpMoves();
                Assert.Equal(1, WatchEngine.StatsOf(sb.Rule.Id).Completed);
                Assert.False(File.Exists(path));
                Assert.True(File.Exists(Path.Combine(sb.DoneDir, "doc.txt")));
            }
        }

        [Fact]
        public void DoneFolder_IsExcludedFromRescanAndRealtimeEvents_ButNormalSubfolderStillAccepted()
        {
            using (var sb = new Sandbox("done-exclude"))
            {
                sb.Write("normal.txt");
                sb.Write("sub\\child.txt");
                string archived = sb.Write(WatchRules.DoneFolderName + "\\old.txt");
                string deep = sb.Write(WatchRules.DoneFolderName + "\\deep\\older.txt");
                sb.Scan();
                Assert.Equal(2, WatchEngine.PendingCount(sb.Rule.Id));   // 归档区及其深层零接单
                sb.Pump();
                Assert.DoesNotContain(sb.Accepted, t => string.Equals(t.Path, archived, StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(sb.Accepted, t => string.Equals(t.Path, deep, StringComparison.OrdinalIgnoreCase));
                Assert.True(WatchRules.IsInsideDoneFolder(sb.Dir, archived));
                Assert.True(WatchRules.IsInsideDoneFolder(sb.Dir, deep));
                Assert.False(WatchRules.IsInsideDoneFolder(sb.Dir, Path.Combine(sb.Dir, "normal.txt")));
                Assert.False(WatchRules.IsInsideDoneFolder(sb.Dir, Path.Combine(sb.Dir, "已完成2", "x.txt")));
            }

            // 实时事件路径：真实 watcher 下向归档区写文件也不进入候选
            using (var live = new Sandbox("done-live", watchersEnabled: true))
            {
                string subDir = Path.Combine(live.Dir, "sub");
                Directory.CreateDirectory(subDir);                  // 先建好子目录，避免 watcher 与新建目录竞态
                WatchRuleStore.Save(new List<WatchRule> { live.Rule });
                WatchEngine.Apply(new List<WatchRule> { live.Rule });
                string archived = Path.Combine(live.DoneDir, "arrived.txt");
                File.WriteAllText(archived, "archived event");
                Thread.Sleep(1200);
                Assert.Equal(0, WatchEngine.PendingCount(live.Rule.Id));
                string normal = Path.Combine(subDir, "normal.txt");
                File.WriteAllText(normal, "normal event");
                Assert.True(SpinWait.SpinUntil(() => WatchEngine.PendingCount(live.Rule.Id) > 0, 4000));
                bool acceptedNormal = false;
                for (int i = 0; i < 10 && !acceptedNormal; i++)
                {
                    live.Busy = false;
                    live.Pump();
                    acceptedNormal = live.Accepted.Any(t => string.Equals(t.Path, normal, StringComparison.OrdinalIgnoreCase));
                    if (!acceptedNormal) Thread.Sleep(100);
                }
                Assert.True(acceptedNormal);
                Assert.DoesNotContain(live.Accepted, t => string.Equals(t.Path, archived, StringComparison.OrdinalIgnoreCase));
            }
        }

        [Fact]
        public void MoveFailure_KeepsOriginal_DoesNotIncrementMoved_AndCountsFailure()
        {
            using (var sb = new Sandbox("move-fail"))
            {
                WatchEngine.MoveProbe = null;                       // 走真实 File.Move 失败路径
                string path = sb.Write("doc.txt");
                Directory.Delete(sb.DoneDir, true);
                File.WriteAllText(sb.DoneDir, "block done folder path");   // 让 Directory.CreateDirectory 失败
                sb.Scan();
                sb.Pump();
                sb.Complete(sb.Accepted[0]);
                sb.Busy = false;
                WatchEngine.PumpMoves();
                Assert.True(File.Exists(path));
                Assert.Empty(sb.Moves);
                Assert.Equal(0, WatchEngine.StatsOf(sb.Rule.Id).Moved);
                Assert.Equal(1, WatchEngine.StatsOf(sb.Rule.Id).MoveFailed);
            }
        }

        [Fact]
        public void SameNameArchive_AddsSuffixAndNeverOverwrites()
        {
            using (var sb = new Sandbox("same-name"))
            {
                WatchEngine.MoveProbe = null;                       // 走真实 MoveToDone（撞名加序号）
                string first = sb.Write("dup.txt", "first");
                string moved1 = WatchEngine.MoveToForTest(sb.Rule, first);
                Assert.Equal(Path.Combine(sb.DoneDir, "dup.txt"), moved1);
                string second = sb.Write("dup.txt", "second");
                string moved2 = WatchEngine.MoveToForTest(sb.Rule, second);
                Assert.Equal(Path.Combine(sb.DoneDir, "dup (2).txt"), moved2);
                Assert.Equal("first", File.ReadAllText(Path.Combine(sb.DoneDir, "dup.txt")));
                Assert.Equal("second", File.ReadAllText(Path.Combine(sb.DoneDir, "dup (2).txt")));
            }
        }

        [Fact]
        public void OutcomeClassification_RequiresExplicitSubmitSuccess()
        {
            var successRecords = new List<PrintRecord> { new PrintRecord { Success = true } };
            var ok = new PrintRunResult { Ok = 1, Fail = 0, Records = successRecords };
            Assert.Equal(WatchEngine.WatchTaskOutcome.Submitted, MainWindow.ClassifyWatchOutcome(ok));

            var failed = new PrintRunResult { Ok = 0, Fail = 1, Records = new List<PrintRecord> { new PrintRecord { Success = false } } };
            Assert.Equal(WatchEngine.WatchTaskOutcome.Failed, MainWindow.ClassifyWatchOutcome(failed));

            var mixed = new PrintRunResult { Ok = 1, Fail = 1, Records = successRecords };
            Assert.Equal(WatchEngine.WatchTaskOutcome.Failed, MainWindow.ClassifyWatchOutcome(mixed));

            var remaining = new List<PrintJob> { new PrintJob() };
            var cancelled = new PrintRunResult { Ok = 0, Fail = 0, Remaining = remaining };
            Assert.Equal(WatchEngine.WatchTaskOutcome.Cancelled, MainWindow.ClassifyWatchOutcome(cancelled));

            var partial = new PrintRunResult { Ok = 1, Fail = 0, Records = successRecords, Remaining = remaining };
            Assert.Equal(WatchEngine.WatchTaskOutcome.Unknown, MainWindow.ClassifyWatchOutcome(partial));

            Assert.Equal(WatchEngine.WatchTaskOutcome.Unknown, MainWindow.ClassifyWatchOutcome(null));
            Assert.Equal(WatchEngine.WatchTaskOutcome.Unknown, MainWindow.ClassifyWatchOutcome(new PrintRunResult()));
            var noSuccessRecord = new PrintRunResult { Ok = 1, Fail = 0, Records = new List<PrintRecord>() };
            Assert.Equal(WatchEngine.WatchTaskOutcome.Unknown, MainWindow.ClassifyWatchOutcome(noSuccessRecord));
        }

        [Fact]
        public void HundredBurstFiles_AreEachAcceptedOnce_AndEachArchivedOnce()
        {
            using (var sb = new Sandbox("burst100"))
            {
                var files = Enumerable.Range(1, 100).Select(i => sb.Write(i.ToString("000") + ".txt")).ToList();
                sb.Scan();
                Assert.Equal(100, WatchEngine.PendingCount(sb.Rule.Id));
                for (int i = 0; i < 100; i++)
                {
                    sb.Pump();
                    Assert.Equal(i + 1, sb.Accepted.Count);
                    sb.Complete(sb.Accepted[i]);
                    sb.Busy = false;
                    WatchEngine.PumpMoves();
                }
                Assert.Equal(100, sb.Accepted.Count);
                Assert.Equal(100, sb.Accepted.Select(t => t.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count());
                Assert.Equal(0, WatchEngine.PendingCount(sb.Rule.Id));
                Assert.Equal(100, sb.Moves.Count);
                Assert.Equal(100, WatchEngine.StatsOf(sb.Rule.Id).Moved);
                Assert.All(files, f => Assert.True(WatchEngine.HandledNow(f)));
            }
        }
    }
}
