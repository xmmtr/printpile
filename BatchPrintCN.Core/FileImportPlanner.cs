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

namespace BatchPrintCN
{
    /// <summary>G（V22）：一次导入的计数结果（按钮、文件夹拖放、Ctrl+V、文件夹按钮共用）。</summary>
    public sealed class ImportSummary
    {
        public List<string> AddedPaths = new List<string>();
        /// <summary>G（V23）：已分类好的任务（与 AddedPaths 一一对应），避免后续再次读文件分类。</summary>
        public List<PrintJob> Jobs = new List<PrintJob>();
        public int TotalSeen;
        public int Duplicates;
        public int Unsupported;
        public int Missing;
        public int NoAccess;
        public bool Cancelled;
        public int Skipped { get { return Duplicates + Unsupported + Missing + NoAccess; } }
    }

    /// <summary>
    /// G（V22）：统一的文件/文件夹导入规划。拖入文件夹与按钮选文件夹走同一段递归枚举与分类，
    /// 统计重复、不支持格式、路径缺失与无权限目录；支持取消标记；不修改输入与现有列表。
    /// </summary>
    public static class FileImportPlanner
    {
        public static ImportSummary Plan(IEnumerable<string> inputs, IEnumerable<string> existingPaths, CancellationToken token = default(CancellationToken))
        {
            var result = new ImportSummary();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (existingPaths != null)
            {
                foreach (string p in existingPaths)
                    if (!string.IsNullOrWhiteSpace(p)) seen.Add(Normalize(p));
            }
            var files = new List<string>();
            foreach (string raw in inputs ?? Enumerable.Empty<string>())
            {
                if (token.IsCancellationRequested) { result.Cancelled = true; break; }
                string path = (raw ?? "").Trim();
                if (path.Length == 0) { result.Missing++; continue; }
                try
                {
                    if (File.Exists(path)) files.Add(path);
                    else if (Directory.Exists(path)) CollectDirectory(path, files, result, token);
                    else result.Missing++;
                }
                catch (UnauthorizedAccessException) { result.NoAccess++; }
                catch (IOException) { result.NoAccess++; }
                catch { result.Missing++; }
            }
            foreach (string path in files)
            {
                if (token.IsCancellationRequested) { result.Cancelled = true; break; }
                result.TotalSeen++;
                string key = Normalize(path);
                if (seen.Contains(key)) { result.Duplicates++; continue; }
                DocKind? kind;
                try { kind = FileClassifier.GetKind(path, out bool accessError); if (accessError) { result.NoAccess++; continue; } }
                catch { result.NoAccess++; continue; }
                if (kind == null) { result.Unsupported++; continue; }
                long size = 0;
                try { size = new FileInfo(path).Length; } catch { }
                seen.Add(key);
                result.AddedPaths.Add(path);
                result.Jobs.Add(new PrintJob { FilePath = path, Kind = kind.Value, Size = size });
            }
            return result;
        }

        private static void CollectDirectory(string root, List<string> files, ImportSummary result, CancellationToken token)
        {
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                if (token.IsCancellationRequested) { result.Cancelled = true; return; }
                string dir = stack.Pop();
                try
                {
                    foreach (string f in Directory.EnumerateFiles(dir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    {
                        if (token.IsCancellationRequested) { result.Cancelled = true; return; }
                        files.Add(f);
                    }
                    string[] subs = Directory.GetDirectories(dir);
                    Array.Sort(subs, StringComparer.OrdinalIgnoreCase);
                    for (int i = subs.Length - 1; i >= 0; i--) stack.Push(subs[i]);
                }
                catch (UnauthorizedAccessException) { result.NoAccess++; }
                catch (DirectoryNotFoundException) { result.NoAccess++; }
                catch (IOException) { result.NoAccess++; }
                catch { result.NoAccess++; }
            }
        }


        private static string Normalize(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            if (Path.IsPathRooted(path)) return path;
            try { return Path.GetFullPath(path); } catch { return path; }
        }
    }
}
