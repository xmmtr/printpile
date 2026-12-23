using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;

namespace BatchPrintCN
{
    /// <summary>
    /// V4.9 版本内修整第二批·修C：反馈入口改为**跳官网反馈页**（架构修正）。
    /// F（V21）：默认只打开反馈网页，不上传任何日志；勾选「附加诊断日志」后先展示脱敏预览，
    /// 本次明确确认后才上传一次预览中的附件（上传失败仍可继续填写反馈）。
    /// 文档内容永不上传这条红线不变。
    /// </summary>
    public static class FeedbackSite
    {
        /// <summary>官网反馈页地址（54 号令·B：不再自带字面量，基址取自 AboutLinks.SiteBase，改域名只改那一行）。</summary>
        public static readonly string UrlBase = AboutLinks.SiteBase + "/feedback.html";

        /// <summary>来源标记（官网侧据此区分"从程序内点进来"的反馈）。</summary>
        public const string SourceTag = "app";

        /// <summary>完整跳转地址：?from=app&amp;v=当前版本号（&amp;logpkg= 由 本次确认上传接口 在确认上传成功后追加）。</summary>
        public static string Url()
        {
            return UrlBase + "?from=" + SourceTag + "&v=" + Uri.EscapeDataString(AppVersion.Full);
        }

        /// <summary>跳转结果（自检直取，不真开浏览器）。</summary>
        public sealed class Jump
        {
            public string Url;
            public bool BrowserLaunched;
            public bool LogPathCopied;
            public string LogDirectory;
            public string Error;
            // ===== F（V21）：日志附件需本次明确确认 =====
            public bool LogAttachmentRequested;
            public bool LogPreviewShown;
            public bool LogUploadCancelled;
            /// <summary>请求附加日志但没有提供本次确认回调：不上传。</summary>
            public bool ConfirmationRequired;
            /// <summary>确认后实际尝试了打包/上传。</summary>
            public bool AutoLogAttempted;
            /// <summary>日志包上传成功＝服务端返回的短期 key（URL 已带 logpkg）。</summary>
            public string LogPackageKey;
            /// <summary>打包/上传失败原因（只进状态行与日志，浏览器照开）。</summary>
            public string UploadError;
        }

        /// <summary>自检注入点：替换"真开浏览器"这一步（null＝真开）。与 UpdateChecker.FetchOverride 同款口径。</summary>
        internal static Func<string, bool> OpenOverride;

        /// <summary>默认只打开反馈网页（不附加日志，零上传）。</summary>
        public static Jump Open()
        {
            return Open(false);
        }

        /// <summary>兼容口径：即使传入 true，也因没有本次确认回调而不会上传（见 本次确认上传接口）。</summary>
        public static Jump Open(bool attachLogs)
        {
            return OpenAsync(attachLogs).GetAwaiter().GetResult();
        }

        /// <summary>异步版跳转（无本次确认回调：请求附加日志时零上传）。</summary>
        public static async Task<Jump> OpenAsync(bool attachLogs)
        {
            return await OpenAsync(attachLogs, null);
        }

        /// <summary>
        /// 异步版跳转：先复制日志目录到剪贴板（失败不影响开网页），
        /// 若请求附加诊断日志则先生成脱敏预览并等待本次明确确认；确认后才上传预览中的压缩包并追加 logpkg；
        /// 取消、未提供确认回调、预览失败或上传失败都不上传（或只尝试一次），浏览器照常打开。
        /// </summary>
        internal static async Task<Jump> OpenAsync(bool attachLogs, Func<LogPackager.Preview, Task<bool>> confirmAsync)
        {
            var j = new Jump { Url = Url(), LogDirectory = SafeLogDir(), LogAttachmentRequested = attachLogs };
            if (!string.IsNullOrEmpty(j.LogDirectory))
            {
                for (int i = 0; i < 3 && !j.LogPathCopied; i++)
                {
                    try { Clipboard.SetText(j.LogDirectory); j.LogPathCopied = true; }
                    catch (Exception ex) { j.Error = ex.Message; }
                    if (!j.LogPathCopied) System.Threading.Thread.Sleep(60);
                }
            }

            if (attachLogs)
            {
                LogPackager.Preview preview = LogPackager.BuildPreview(LogPackager.ResolveDirectory());
                j.LogPreviewShown = true;
                if (!preview.Ok)
                {
                    j.UploadError = preview.Reason ?? "日志预览失败";
                    FileLogger.Write("反馈日志包：预览失败——" + j.UploadError);
                }
                else if (confirmAsync == null)
                {
                    // 未提供本次确认：按未确认处理，零上传
                    j.ConfirmationRequired = true;
                    j.LogUploadCancelled = true;
                }
                else
                {
                    bool confirmed = false;
                    try { confirmed = await confirmAsync(preview); }
                    catch (Exception ex) { j.UploadError = "确认步骤失败：" + ex.Message; }
                    if (!confirmed)
                    {
                        j.LogUploadCancelled = true;
                        FileLogger.Write("反馈日志包：用户取消发送，本次未上传");
                    }
                    else
                    {
                        // 本次明确确认：只尝试上传一次
                        j.AutoLogAttempted = true;
                        try
                        {
                            LogPackager.Package pkg = preview.Attachment;
                            string key = await LogPackager.UploadAsync(pkg.Zip, AppVersion.Full);
                            if (!string.IsNullOrWhiteSpace(key))
                            {
                                j.LogPackageKey = key;
                                j.Url = j.Url + "&logpkg=" + Uri.EscapeDataString(key);
                                FileLogger.Write("反馈日志包：已上传（" + pkg.FileCount + " 个文件，" + pkg.Size + "B）");
                            }
                            else
                            {
                                j.UploadError = "日志包上传失败：服务端未返回 key";
                            }
                        }
                        catch (Exception ex)
                        {
                            j.UploadError = "日志包上传失败：" + ex.Message;
                            FileLogger.Write("反馈日志包：上传失败——" + ex.GetType().Name);
                        }
                    }
                }
            }

            try
            {
                Func<string, bool> ov = OpenOverride;
                if (ov != null) j.BrowserLaunched = ov(j.Url);
                else
                {
                    Process.Start(new ProcessStartInfo(j.Url) { UseShellExecute = true });
                    j.BrowserLaunched = true;
                }
            }
            catch (Exception ex) { j.Error = (j.Error == null ? "" : j.Error + "；") + ex.Message; }
            return j;
        }

        private static string SafeLogDir()
        {
            try { return FileLogger.LogDirectory; } catch { return ""; }
        }
    }
}
