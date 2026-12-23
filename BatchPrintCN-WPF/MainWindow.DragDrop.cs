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
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Printing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

using System.Windows.Input;
using Microsoft.Win32;

namespace BatchPrintCN
{

    // V4.2.3 M4 拆分：文件添加/移除/拖拽/Ctrl+V 粘贴（原样搬移，零行为变化）。
    public partial class MainWindow
    {
        private ImportSummary _lastImportSummary;
        internal ImportSummary LastImportSummaryForTest { get { return _lastImportSummary; } }

        private void AddFiles(IEnumerable<string> paths)
        {
            // Ctrl+V 也可能带入文件夹。由 RunImport 统一判断是否需要确认，纯文件照常直接加入。
            RunImport(paths, true);
        }

        /// <summary>G（V22）：按钮、拖入文件/文件夹、Ctrl+V 共用的导入收口；返回实际加入行数。</summary>
        private int RunImport(IEnumerable<string> paths, bool askConfirmForFolder)
        {
            if (paths == null) return 0;
            if (_printBusy) return 0;   // 修整19（五批）：添加的唯一收口——按钮、拖拽、Ctrl+V 三条路都进这里，打印中一律不接受
            List<string> inputs = paths.ToList();
            ImportSummary summary;
            try
            {
                summary = FileImportPlanner.Plan(inputs, _rows.Select(r => r.Job.FilePath));
            }
            catch (Exception ex)
            {
                AppendLog(L("s.Error") + ": " + ex.Message);
                return 0;
            }
            _lastImportSummary = summary;
            if (summary.Cancelled)
            {
                AppendLog(L("s.ImportCancelled"));
                UpdateStatus();
                return 0;
            }
            bool hasFolder = inputs.Any(p => Directory.Exists(p));
            if (askConfirmForFolder && hasFolder && summary.AddedPaths.Count > 0 && IsVisible)
            {
                string msg = ImportSummaryText(summary) + "\n\n" + L("s.ImportConfirm");
                if (MessageBox.Show(this, msg, L("s.ImportConfirmTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                {
                    AppendLog(L("s.ImportCancelled"));
                    UpdateStatus();
                    return 0;
                }
            }
            int added = 0;
            var current = new HashSet<string>(_rows.Select(r => r.Job.FilePath), StringComparer.OrdinalIgnoreCase);
            foreach (PrintJob job in summary.Jobs)
            {
                try
                {
                    if (!current.Add(job.FilePath)) continue;   // G（V23）：大目录导入用哈希集去重，避免逐行 O(n²) 查找
                    var row = new RowVm(job);
                    row.SetGlobalOptionsHint(_options);
                    _rows.Add(row);
                    added++;
                }
                catch (Exception ex) { AppendLog(L("s.LogAddFailed") + job.FilePath + " → " + ex.Message); }
            }
            AppendLog(L("s.LogAdded").Replace("{0}", added.ToString()).Replace("{1}", _rows.Count.ToString()));
            if (summary.Skipped > 0) AppendLog(ImportSummaryText(summary));
            UpdateStatus();
            return added;
        }

        private string ImportSummaryText(ImportSummary s)
        {
            return L("s.ImportSummaryFmt")
                .Replace("{0}", s.AddedPaths.Count.ToString())
                .Replace("{1}", s.Duplicates.ToString())
                .Replace("{2}", s.Unsupported.ToString())
                .Replace("{3}", s.NoAccess.ToString())
                .Replace("{4}", s.Missing.ToString());
        }

        /// <summary>修整19 断言用：走真实 AddFiles 收口（返回调用后的行数，用来证明"打印中不接受新文件"）。</summary>
        internal int AddFilesForTest(IEnumerable<string> paths) { AddFiles(paths); return _rows.Count; }
        internal int ImportPathsForTest(IEnumerable<string> paths) { return RunImport(paths, false); }

        private void OnAddFiles(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = L("s.AddFiles"),
                Multiselect = true,
                Filter = "支持的文件|*.pdf;*.doc;*.docx;*.odt;*.rtf;*.xls;*.xlsx;*.ods;*.csv;*.ppt;*.pptx;*.odp;*.txt;*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.gif;*.webp;*.emf;*.wmf|所有文件|*.*"
            };
            if (dlg.ShowDialog(this) == true) AddFiles(dlg.FileNames);
        }

        private void OnAddFolder(object sender, RoutedEventArgs e)
        {
            // G（V22）：与拖入文件夹共用 RunImport（同一递归枚举与分类/计数/确认取消），不再各走各的枚举。
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = L("s.AddFolder"), Multiselect = false };
            if (dlg.ShowDialog(this) != true) return;
            try { RunImport(new[] { dlg.FolderName }, true); }
            catch (Exception ex) { MessageBox.Show(this, L("s.Error") + ": " + ex.Message, L("s.Error"), MessageBoxButton.OK, MessageBoxImage.Error); }
        }

        private void OnRemove(object sender, RoutedEventArgs e)
        {
            var selected = Grid.SelectedItems.Cast<RowVm>().ToList();
            foreach (RowVm r in selected) _rows.Remove(r);
            ResetContinue();
            AppendLog(L("s.LogRemoved").Replace("{0}", selected.Count.ToString()));
            UpdateStatus();
        }

        private void OnClear(object sender, RoutedEventArgs e)
        {
            _rows.Clear();
            ResetContinue();
            AppendLog(L("s.LogCleared"));
            UpdateStatus();
        }

        /// <summary>列表被改动后，放弃"继续打印"状态，回到"开始打印"。</summary>
        private void ResetContinue()
        {
            if (_worker != null && _worker.IsAlive) return;
            if (_remaining != null && _remaining.Count > 0)
            {
                _remaining = null;
                BtnStart.Content = L("s.StartPrint");
            }
        }

        // 修整19（V4.4 五批）：拖拽与 Ctrl+V 是两条"不进按钮"的入口，SetControlsBusy 关掉 AllowDrop 只是不给反馈，
        // 真正挡住要在事件里各判一道（_printBusy）——打印途中不接受新文件。
        private void OnDragOver(object sender, System.Windows.DragEventArgs e)
        {
            if (_printBusy) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnDrop(object sender, System.Windows.DragEventArgs e)
        {
            if (_printBusy) return;
            if (e.Data.GetDataPresent(DataFormats.FileDrop)) RunImport(e.Data.GetData(DataFormats.FileDrop) as string[], true);
        }

        /// <summary>G（V22）：全局 Ctrl+V 只处理非文本编辑焦点——输入框/参数框里的粘贴交给控件本身，不再被拦截。</summary>
        internal static bool ShouldInterceptPaste(Key key, ModifierKeys modifiers, bool textEditingFocus)
        {
            if (key != Key.V || (modifiers & ModifierKeys.Control) != ModifierKeys.Control) return false;
            return !textEditingFocus;
        }

        private static bool IsTextEditingFocus()
        {
            DependencyObject d = Keyboard.FocusedElement as DependencyObject;
            while (d != null)
            {
                if (d is System.Windows.Controls.Primitives.TextBoxBase) return true;
                if (d is PasswordBox) return true;
                try { d = System.Windows.Media.VisualTreeHelper.GetParent(d); }
                catch { d = null; }
            }
            return false;
        }

        /// <summary>R5：Ctrl+V 从剪贴板粘贴文件（已复制/剪切的文件直接加入打印列表）。修整19：打印途中不接收。</summary>
        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_printBusy) return;
            if (!ShouldInterceptPaste(e.Key, Keyboard.Modifiers, IsTextEditingFocus())) return;
            PasteFromClipboard();
            e.Handled = true;
        }

        private void PasteFromClipboard()
        {
            try
            {
                if (Clipboard.ContainsFileDropList())
                    AddFiles(Clipboard.GetFileDropList().Cast<string>());
            }
            catch { /* 剪贴板被其它进程占用时静默忽略 */ }
        }

    }
}
