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
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace BatchPrintCN
{
    /// <summary>
    /// 52 号令·返修③ / F（V21）：问题反馈日志打包直传（脱敏 + 预览 + 本次明确确认）。
    ///
    /// 仅选择符合应用滚动命名规则的日志，尝试隐藏路径、文件名和旧上传标识。
    /// 预览使用内存中的压缩包，本次明确确认后才发送一次，取消或未确认不上传。
    /// </summary>
    internal static class LogPackager
    {
        /// <summary>zip 大小上限＝10MB（开工令口径）。</summary>
        public const int MaxBytes = 10 * 1024 * 1024;

        /// <summary>站点直传端点（挂在 AboutLinks.HomeUrl 同一域；路径唯一，别处不许再拼）。</summary>
        public const string UploadPath = "/api/feedback-logs";

        /// <summary>自检注入点：非 null 时代替真实 HTTP（返回 key 或抛异常）。</summary>
        internal static Func<byte[], string> UploadOverride = null;

        /// <summary>自检注入点：非 null 时代替真实日志目录（自检日志会把真实目录撑过 10MB，断言需要可控样张）。</summary>
        internal static Func<string> DirectoryOverride = null;

        /// <summary>打包目标目录（宿主传真实日志目录；自检可注入）。</summary>
        internal static string ResolveDirectory()
        {
            var fake = DirectoryOverride;
            return fake != null ? fake() : (FileLogger.LogDirectory ?? "");
        }

        private static HttpClient _http;
        private static HttpClient Http { get { return _http ?? (_http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) }); } }

        /// <summary>打包结果：zip 字节为空＝打包失败（Reason 给人话）。</summary>
        public sealed class Package
        {
            public byte[] Zip;
            public int FileCount;
            public long Size;
            public string Reason;   // 失败原因（只进日志与状态行，不弹窗）
            public bool Ok { get { return Zip != null && Zip.Length > 0; } }
        }

        /// <summary>清单、样例和压缩包来自同一批脱敏数据。确认后不再访问日志目录。</summary>
        public sealed class Preview
        {
            public Package Attachment { get; init; }
            public bool Ok => Attachment.Ok;
            public string Reason => Attachment.Reason;
            public IReadOnlyList<string> Files { get; init; } = Array.Empty<string>();
            public int FileCount => Attachment.FileCount;
            public string SampleText { get; init; } = "";
        }

        private const RegexOptions MatchOptions =
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
        private static readonly Regex AppLogNameRx = new Regex(@"^app-[0-9]{8}(?:_[0-9]+)?\.log$", MatchOptions);
        // 允许路径和文件名包含空格。无法从自由文本可靠判断路径末端时，宁可多隐藏同一行的后半段。
        private static readonly Regex UserPathRx = new Regex(@"[a-z]:[\\/]Users[\\/][^\r\n""<>|]*", MatchOptions);
        private static readonly Regex PathRx = new Regex(@"(?:[a-z]:[\\/]|\\\\)[^\r\n""<>|]*", MatchOptions);
        private static readonly Regex UploadIdRx = new Regex(
            @"(\blogpkg=|\bkey=|feedback-logs/)[^&\s""'<>]+", MatchOptions);
        private static readonly Regex FileNameRx = new Regex(
            @"[^\r\n""<>|\\/:]*\.(pdf|docx?|xlsx?|pptx?|txt|csv|rtf|odt|ods|odp|png|jpe?g|jpe|jfif|bmp|tiff?|gif|webp|emf|wmf)\b",
            MatchOptions);

        internal static string SanitizeText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string s = UploadIdRx.Replace(text, "$1<redacted>");
            s = UserPathRx.Replace(s, "<user-path>");
            s = PathRx.Replace(s, "<path>");
            return FileNameRx.Replace(s, "<file>.$1");
        }

        private static byte[] ReadSanitized(FileInfo fi)
        {
            // 只读取枚举时看到的长度，避免日志持续增长导致超出本次内存预算。
            byte[] bytes = new byte[fi.Length];
            using (var fs = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                fs.ReadExactly(bytes);
            string raw = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
            return Encoding.UTF8.GetBytes(SanitizeText(raw));
        }

        public static Preview BuildPreview(string dir)
        {
            static Preview Failure(string reason) => new Preview { Attachment = new Package { Reason = reason } };
            try
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                    return Failure("日志目录不存在");

                // 与 FileLogger 的按天滚动、最多 30 份保持一致，跳过无关文件和链接。
                var files = new DirectoryInfo(dir).EnumerateFiles("app-*.log")
                    .Where(f => AppLogNameRx.IsMatch(f.Name)
                        && !f.Attributes.HasFlag(FileAttributes.ReparsePoint) && f.Length > 0)
                    .OrderByDescending(f => f.LastWriteTimeUtc).ThenByDescending(f => f.Name)
                    .Take(30);
                var entries = new List<KeyValuePair<string, byte[]>>();
                long remaining = MaxBytes * 2L;
                foreach (var file in files)
                {
                    if (file.Length > remaining)
                    {
                        if (entries.Count == 0) return Failure("最新日志超过 20 MB 读取上限");
                        break;
                    }
                    remaining -= file.Length;
                    entries.Add(new KeyValuePair<string, byte[]>(file.Name, ReadSanitized(file)));
                }
                if (entries.Count == 0) return Failure("日志目录没有可打包的应用日志");

                // 先按最终压缩大小筛选，再展示实际要发送的文件、字节数和样例。
                byte[] zip = ZipFiles(entries);
                while (zip.Length > MaxBytes)
                {
                    if (entries.Count == 1) return Failure("最新日志压缩后超过 10 MB 上限");
                    entries.RemoveAt(entries.Count - 1);
                    zip = ZipFiles(entries);
                }

                var samples = new List<string>();
                foreach (var entry in entries)
                {
                    using var reader = new StreamReader(new MemoryStream(entry.Value), Encoding.UTF8);
                    int count = 0;
                    while (count < 3 && reader.ReadLine() is string line)
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        samples.Add(line.Length > 240 ? line.Substring(0, 240) + "…" : line);
                        count++;
                    }
                    if (samples.Count >= 6) break;
                }
                return new Preview
                {
                    Attachment = new Package { Zip = zip, FileCount = entries.Count, Size = zip.Length },
                    Files = entries.Select(e => e.Key).ToArray(),
                    SampleText = string.Join(Environment.NewLine, samples)
                };
            }
            catch (Exception ex)
            {
                return Failure("日志预览生成失败：" + ex.GetType().Name);
            }
        }

        private static byte[] ZipFiles(List<KeyValuePair<string, byte[]>> files)
        {
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                foreach (var file in files)
                {
                    var entry = zip.CreateEntry(file.Key, CompressionLevel.Optimal);
                    using var es = entry.Open();
                    es.Write(file.Value, 0, file.Value.Length);
                }
            }
            return ms.ToArray();
        }

        /// <summary>上传 zip → 服务端 key。注入优先；真机走 HttpClient multipart（20 秒超时）。异常只抛给调用方说话，不带原文上屏。</summary>
        public static async Task<string> UploadAsync(byte[] zip, string appVersion)
        {
            var fake = UploadOverride;
            if (fake != null) return fake(zip);
            using (var form = new MultipartFormDataContent())
            {
                var fileContent = new ByteArrayContent(zip);
                fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/zip");
                form.Add(fileContent, "logpkg", "logs.zip");
                form.Add(new StringContent(appVersion ?? ""), "app_version");
                var resp = await Http.PostAsync(AboutLinks.HomeUrl.TrimEnd('/') + UploadPath, form).ConfigureAwait(false);
                string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) throw new IOException("HTTP " + (int)resp.StatusCode);
                // 响应 {"ok":true,"key":"feedback-logs/..."}——手解两字段，避免引入 JSON 包
                string key = ExtractString(body, "key");
                bool ok = body.IndexOf("\"ok\":true", StringComparison.Ordinal) >= 0;
                if (!ok || string.IsNullOrWhiteSpace(key)) throw new IOException("响应缺少 key");
                return key;
            }
        }

        /// <summary>从极简 JSON 响应里取字符串字段（值不含转义引号——服务端只回 ASCII 键）。</summary>
        internal static string ExtractString(string json, string field)
        {
            if (string.IsNullOrEmpty(json)) return null;
            string pat = "\"" + field + "\"";
            int k = json.IndexOf(pat, StringComparison.Ordinal);
            if (k < 0) return null;
            int colon = json.IndexOf(':', k + pat.Length);
            int q1 = json.IndexOf('"', colon + 1);
            int q2 = json.IndexOf('"', q1 + 1);
            if (q1 < 0 || q2 < 0) return null;
            return json.Substring(q1 + 1, q2 - q1 - 1);
        }
    }
}
