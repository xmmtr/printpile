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

namespace BatchPrintCN
{
    /// <summary>
    /// v1.2.2 修（2026-11-08 拍板）：用户主动取消打印（如加密 PDF 弹窗里点了取消）时由打印引擎抛出，
    /// 取代原先泛型 Exception——异常类型与失败、故障说开，方便上层与日志把"用户不打了"与"打不了"分开看。
    /// D（V14/V16）：MayHaveSubmitted=true 表示停止时该文件已经进入提交/渲染阶段（可能已部分提交，
    /// 必须单列「待核对」而不是当作确定未提交自动续打）；false 表示尚未提交，可留在续打队列。
    /// </summary>
    public sealed class PrintCancelledException : Exception
    {
        public bool MayHaveSubmitted { get; }

        public PrintCancelledException(string message) : this(message, false) { }

        public PrintCancelledException(string message, bool mayHaveSubmitted) : base(message)
        {
            MayHaveSubmitted = mayHaveSubmitted;
        }
    }
}
