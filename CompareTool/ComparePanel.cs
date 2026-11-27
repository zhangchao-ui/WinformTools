using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace CompareTool
{
    /// <summary>"文本比较" 页签</summary>
    public class ComparePanel : UserControl
    {
        // 高亮颜色
        private static readonly Color LeftLineColor = Color.FromArgb(255, 225, 225);
        private static readonly Color LeftCharColor = Color.FromArgb(255, 150, 150);
        private static readonly Color RightLineColor = Color.FromArgb(220, 250, 220);
        private static readonly Color RightCharColor = Color.FromArgb(120, 220, 120);

        private const string ReadyText = "就绪。请在左右两侧粘贴文本，按 F5 比较。";

        private PlainRichTextBox _left;
        private PlainRichTextBox _right;
        private Label _leftHeader;
        private Label _rightHeader;
        private string _leftFile;
        private string _rightFile;
        private ToolStripButton _btnIgnoreCase;
        private ToolStripButton _btnIgnoreWs;
        private ToolStripButton _btnSyncScroll;
        private ToolStripButton _btnAutoCompare;
        private ToolStripStatusLabel _status;
        private ToolStripStatusLabel _position;
        private SplitContainer _split;

        private readonly Timer _syncTimer = new Timer();
        private readonly Timer _autoTimer = new Timer();

        private List<DiffBlock> _blocks = new List<DiffBlock>();
        private int _currentBlock = -1;
        private bool _highlighted;
        private bool _suppressTextChanged;

        // 每个文本框的逻辑行起始位置缓存（开启自动换行后，控件自带的行号是"显示行"，不是真实行）
        private int[] _leftStartsCache;
        private int[] _rightStartsCache;

        private int _lastLeftTop = -1, _lastRightTop = -1;

        public ComparePanel()
        {
            Dock = DockStyle.Fill;
            Font = new Font("Microsoft YaHei UI", 9f);
            BuildUi();

            _syncTimer.Interval = 30;
            _syncTimer.Tick += SyncTimer_Tick;
            _syncTimer.Start();

            _autoTimer.Interval = 600;
            _autoTimer.Tick += delegate { _autoTimer.Stop(); RunCompare(); };
        }

        // ------------------------------------------------------------------ 界面

        private void BuildUi()
        {
            var tool = new ToolStrip();
            tool.GripStyle = ToolStripGripStyle.Hidden;
            tool.Padding = new Padding(4, 2, 4, 2);

            var btnCompare = new ToolStripButton("比较 (F5)");
            btnCompare.Font = new Font(Font, FontStyle.Bold);
            btnCompare.Click += delegate { RunCompare(); };

            var btnPrev = new ToolStripButton("< 上一处 (Shift+F8)");
            btnPrev.Click += delegate { GoToBlock(-1); };
            var btnNext = new ToolStripButton("下一处 (F8) >");
            btnNext.Click += delegate { GoToBlock(1); };

            _btnIgnoreCase = new ToolStripButton("忽略大小写") { CheckOnClick = true };
            _btnIgnoreCase.CheckedChanged += delegate { if (_highlighted) RunCompare(); };
            _btnIgnoreWs = new ToolStripButton("忽略空白") { CheckOnClick = true };
            _btnIgnoreWs.CheckedChanged += delegate { if (_highlighted) RunCompare(); };
            _btnSyncScroll = new ToolStripButton("同步滚动") { CheckOnClick = true, Checked = true };
            _btnAutoCompare = new ToolStripButton("自动比较") { CheckOnClick = true, Checked = true };

            var btnSwap = new ToolStripButton("左右交换");
            btnSwap.Click += delegate { Swap(); };
            var btnClearHl = new ToolStripButton("清除高亮");
            btnClearHl.Click += delegate { ClearHighlights(); SetStatus("已清除高亮。"); };
            var btnClearAll = new ToolStripButton("全部清空");
            btnClearAll.Click += delegate
            {
                _suppressTextChanged = true;
                _left.Clear();
                _right.Clear();
                _suppressTextChanged = false;
                _leftStartsCache = null;
                _rightStartsCache = null;
                _leftFile = null;
                _rightFile = null;
                UpdateHeaders();
                ResetDiffState();
                SetStatus(ReadyText);
            };

            tool.Items.AddRange(new ToolStripItem[]
            {
                btnCompare, new ToolStripSeparator(),
                btnPrev, btnNext, new ToolStripSeparator(),
                _btnIgnoreCase, _btnIgnoreWs, new ToolStripSeparator(),
                _btnSyncScroll, _btnAutoCompare, new ToolStripSeparator(),
                btnSwap, btnClearHl, btnClearAll
            });

            _left = new PlainRichTextBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None };
            _right = new PlainRichTextBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None };
            _left.TextChanged += Editor_TextChanged;
            _right.TextChanged += Editor_TextChanged;
            _left.SelectionChanged += delegate { UpdatePosition(_left); };
            _right.SelectionChanged += delegate { UpdatePosition(_right); };
            _left.Enter += delegate { UpdatePosition(_left); };
            _right.Enter += delegate { UpdatePosition(_right); };

            _split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical,
                SplitterWidth = 6
            };
            _split.Panel1.Controls.Add(BuildSide(_left, out _leftHeader));
            _split.Panel2.Controls.Add(BuildSide(_right, out _rightHeader));
            UpdateHeaders();

            var statusStrip = new StatusStrip();
            _status = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
            _position = new ToolStripStatusLabel { AutoSize = true };
            statusStrip.Items.Add(_status);
            statusStrip.Items.Add(_position);

            Controls.Add(_split);
            Controls.Add(tool);
            Controls.Add(statusStrip);

            Load += delegate { _split.SplitterDistance = (_split.Width - _split.SplitterWidth) / 2; };
            Resize += delegate
            {
                if (_split.Width > 100) _split.SplitterDistance = (_split.Width - _split.SplitterWidth) / 2;
            };

            SetStatus(ReadyText);
        }

        private Control BuildSide(PlainRichTextBox editor, out Label header)
        {
            var panel = new Panel { Dock = DockStyle.Fill };

            var top = new Panel { Dock = DockStyle.Top, Height = 32, Padding = new Padding(4, 3, 4, 3) };
            header = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font(Font, FontStyle.Bold),
                AutoEllipsis = true
            };

            var btnOpen = new Button { Text = "打开文件...", Dock = DockStyle.Right, Width = 90 };
            btnOpen.Click += delegate { OpenFileInto(editor); };
            var btnPaste = new Button { Text = "粘贴", Dock = DockStyle.Right, Width = 70 };
            btnPaste.Click += delegate
            {
                editor.Focus();
                editor.SelectAll();
                editor.PastePlain();
            };

            top.Controls.Add(header);
            top.Controls.Add(btnPaste);
            top.Controls.Add(btnOpen);

            var border = new Panel { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle };
            border.Controls.Add(editor);

            panel.Controls.Add(border);
            panel.Controls.Add(top);
            return panel;
        }

        private void UpdateHeaders()
        {
            _leftHeader.Text = "左侧（原始）" + (_leftFile == null ? "" : "：" + _leftFile);
            _rightHeader.Text = "右侧（修改后）" + (_rightFile == null ? "" : "：" + _rightFile);
        }

        /// <summary>由主窗体在本页签激活时调用，处理快捷键。</summary>
        public bool HandleKey(Keys keyData)
        {
            switch (keyData)
            {
                case Keys.F5: RunCompare(); return true;
                case Keys.F8: GoToBlock(1); return true;
                case Keys.Shift | Keys.F8: GoToBlock(-1); return true;
            }
            return false;
        }

        private void OpenFileInto(PlainRichTextBox editor)
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Filter = "文本文件 (*.txt;*.sql;*.xml;*.json;*.cs;*.log)|*.txt;*.sql;*.xml;*.json;*.cs;*.log|所有文件 (*.*)|*.*";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    // 有 BOM 时按 BOM 识别编码，否则按系统默认编码（中文 Windows 为 GBK）
                    editor.Text = File.ReadAllText(dlg.FileName, Encoding.Default);
                    if (editor == _left) _leftFile = Path.GetFileName(dlg.FileName);
                    else _rightFile = Path.GetFileName(dlg.FileName);
                    UpdateHeaders();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, ex.Message, "打开文件", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void Swap()
        {
            _suppressTextChanged = true;
            string l = _left.Text;
            _left.Text = _right.Text;
            _right.Text = l;
            _suppressTextChanged = false;
            _leftStartsCache = null;
            _rightStartsCache = null;

            string f = _leftFile;
            _leftFile = _rightFile;
            _rightFile = f;
            UpdateHeaders();
            RunCompare();
        }

        private void Editor_TextChanged(object sender, EventArgs e)
        {
            if (sender == _left) _leftStartsCache = null; else _rightStartsCache = null;
            if (_suppressTextChanged) return;
            if (_btnAutoCompare.Checked)
            {
                _autoTimer.Stop();
                _autoTimer.Start();
            }
            else if (_highlighted)
            {
                SetStatus("文本已修改，按 F5 重新比较。");
            }
        }

        private void SetStatus(string text)
        {
            _status.Text = text;
        }

        private void UpdatePosition(PlainRichTextBox box)
        {
            int idx = box.SelectionStart;
            int[] starts = GetLineStarts(box);
            int line = LineOfChar(starts, idx);
            int col = idx - starts[line];
            _position.Text = (box == _left ? "左侧" : "右侧") + "  第 " + (line + 1) + " 行，第 " + (col + 1) + " 列";
        }

        // ------------------------------------------------------------------ 逻辑行 <-> 字符位置

        private int[] GetLineStarts(PlainRichTextBox box)
        {
            if (box == _left)
            {
                if (_leftStartsCache == null) _leftStartsCache = LineStarts(SplitLines(box.Text));
                return _leftStartsCache;
            }
            if (_rightStartsCache == null) _rightStartsCache = LineStarts(SplitLines(box.Text));
            return _rightStartsCache;
        }

        private static int LineOfChar(int[] starts, int charIndex)
        {
            int i = Array.BinarySearch(starts, charIndex);
            if (i < 0) i = ~i - 1;
            if (i < 0) i = 0;
            return i;
        }

        private int CharOfLine(PlainRichTextBox box, int line)
        {
            int[] starts = GetLineStarts(box);
            if (line < 0) return 0;
            if (line >= starts.Length) return box.TextLength;
            return starts[line];
        }

        /// <summary>把逻辑行（真实行）滚动到可见区域顶部，前面留 context 行。</summary>
        private void ScrollToLogicalLine(PlainRichTextBox box, int line, int context)
        {
            int charIdx = CharOfLine(box, Math.Max(0, line - context));
            int visualLine = box.GetLineFromCharIndex(charIdx);
            box.ScrollToLine(visualLine);
        }

        private int TopLogicalLine(PlainRichTextBox box)
        {
            return LineOfChar(GetLineStarts(box), box.FirstVisibleCharIndex);
        }

        // ------------------------------------------------------------------ 同步滚动（按真实行对齐）

        private void SyncTimer_Tick(object sender, EventArgs e)
        {
            if (!_btnSyncScroll.Checked || !_left.IsHandleCreated || !_right.IsHandleCreated) return;

            int lt = _left.FirstVisibleLine, rt = _right.FirstVisibleLine;
            if (lt != _lastLeftTop)
                ScrollToLogicalLine(_right, TopLogicalLine(_left), 0);
            else if (rt != _lastRightTop)
                ScrollToLogicalLine(_left, TopLogicalLine(_right), 0);
            RememberScroll();
        }

        private void RememberScroll()
        {
            _lastLeftTop = _left.FirstVisibleLine;
            _lastRightTop = _right.FirstVisibleLine;
        }

        // ------------------------------------------------------------------ 比较

        private void ResetDiffState()
        {
            _blocks = new List<DiffBlock>();
            _currentBlock = -1;
            _highlighted = false;
        }

        private static string[] SplitLines(string text)
        {
            // RichTextBox.Text 使用 "\n" 作为换行符
            return text.Split('\n');
        }

        private static int[] LineStarts(string[] lines)
        {
            var starts = new int[lines.Length];
            int pos = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                starts[i] = pos;
                pos += lines[i].Length + 1;
            }
            return starts;
        }

        private void RunCompare()
        {
            _autoTimer.Stop();
            Cursor = Cursors.WaitCursor;
            try
            {
                string leftText = _left.Text;
                string rightText = _right.Text;
                string[] leftLines = SplitLines(leftText);
                string[] rightLines = SplitLines(rightText);
                int[] leftStarts = LineStarts(leftLines);
                int[] rightStarts = LineStarts(rightLines);
                _leftStartsCache = leftStarts;
                _rightStartsCache = rightStarts;
                bool ic = _btnIgnoreCase.Checked;
                bool iw = _btnIgnoreWs.Checked;

                int[] leftIds, rightIds;
                DiffEngine.LinesToIds(leftLines, rightLines, ic, iw, out leftIds, out rightIds);
                List<DiffOp> ops = DiffEngine.Diff(leftIds, rightIds);
                _blocks = DiffEngine.ToBlocks(ops);
                _currentBlock = -1;

                int modified = 0, removed = 0, added = 0;

                SaveViewState();
                _left.BeginUpdate();
                _right.BeginUpdate();
                _suppressTextChanged = true;
                try
                {
                    ResetBackground(_left);
                    ResetBackground(_right);

                    var lc = new List<int>();
                    var rc = new List<int>();
                    foreach (DiffBlock b in _blocks)
                    {
                        int pairs = Math.Min(b.LeftCount, b.RightCount);
                        modified += pairs;
                        removed += b.LeftCount - pairs;
                        added += b.RightCount - pairs;

                        for (int i = 0; i < pairs; i++)
                        {
                            int li = b.LeftStart + i, ri = b.RightStart + i;
                            HighlightLine(_left, leftStarts, leftLines, li, LeftLineColor);
                            HighlightLine(_right, rightStarts, rightLines, ri, RightLineColor);

                            lc.Clear();
                            rc.Clear();
                            DiffEngine.CharDiff(leftLines[li], rightLines[ri], ic, iw, lc, rc);
                            HighlightChars(_left, leftStarts[li], lc, LeftCharColor);
                            HighlightChars(_right, rightStarts[ri], rc, RightCharColor);
                        }
                        for (int i = pairs; i < b.LeftCount; i++)
                            HighlightLine(_left, leftStarts, leftLines, b.LeftStart + i, LeftCharColor);
                        for (int i = pairs; i < b.RightCount; i++)
                            HighlightLine(_right, rightStarts, rightLines, b.RightStart + i, RightCharColor);
                    }
                }
                finally
                {
                    RestoreViewState();
                    _suppressTextChanged = false;
                    _left.EndUpdate();
                    _right.EndUpdate();
                }

                _highlighted = true;
                if (_blocks.Count == 0)
                {
                    SetStatus(leftText.Length == 0 && rightText.Length == 0
                        ? "两侧都是空的。"
                        : "没有差异，两段文本完全相同" + (ic || iw ? "（在当前忽略选项下）。" : "。"));
                }
                else
                {
                    SetStatus(string.Format(
                        "共 {0} 处差异：修改 {1} 行，删除 {2} 行，新增 {3} 行。   左侧 {4} 行 / 右侧 {5} 行。   按 F8 跳到下一处",
                        _blocks.Count, modified, removed, added, leftLines.Length, rightLines.Length));
                }
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private void ClearHighlights()
        {
            SaveViewState();
            _left.BeginUpdate();
            _right.BeginUpdate();
            _suppressTextChanged = true;
            try
            {
                ResetBackground(_left);
                ResetBackground(_right);
            }
            finally
            {
                RestoreViewState();
                _suppressTextChanged = false;
                _left.EndUpdate();
                _right.EndUpdate();
            }
            ResetDiffState();
        }

        private int _savedLeftSelStart, _savedLeftSelLen, _savedRightSelStart, _savedRightSelLen;
        private Point _savedLeftScroll, _savedRightScroll;

        private void SaveViewState()
        {
            _savedLeftSelStart = _left.SelectionStart;
            _savedLeftSelLen = _left.SelectionLength;
            _savedRightSelStart = _right.SelectionStart;
            _savedRightSelLen = _right.SelectionLength;
            _savedLeftScroll = _left.GetScrollPos();
            _savedRightScroll = _right.GetScrollPos();
        }

        private void RestoreViewState()
        {
            _left.Select(_savedLeftSelStart, _savedLeftSelLen);
            _right.Select(_savedRightSelStart, _savedRightSelLen);
            _left.SetScrollPos(_savedLeftScroll);
            _right.SetScrollPos(_savedRightScroll);
        }

        private static void ResetBackground(PlainRichTextBox box)
        {
            box.SelectAll();
            box.SelectionBackColor = box.BackColor;
        }

        private static void HighlightLine(PlainRichTextBox box, int[] starts, string[] lines, int index, Color color)
        {
            if (index < 0 || index >= lines.Length) return;
            int len = lines[index].Length;
            // 包含换行符，这样空行也能看到高亮
            if (index < lines.Length - 1) len += 1;
            if (len == 0) return;
            box.Select(starts[index], len);
            box.SelectionBackColor = color;
        }

        private static void HighlightChars(PlainRichTextBox box, int lineStart, List<int> positions, Color color)
        {
            if (positions.Count == 0) return;
            positions.Sort();
            int runStart = positions[0], runEnd = positions[0];
            for (int i = 1; i <= positions.Count; i++)
            {
                if (i < positions.Count && positions[i] == runEnd + 1)
                {
                    runEnd = positions[i];
                    continue;
                }
                box.Select(lineStart + runStart, runEnd - runStart + 1);
                box.SelectionBackColor = color;
                if (i < positions.Count) runStart = runEnd = positions[i];
            }
        }

        // ------------------------------------------------------------------ 差异导航

        private void GoToBlock(int direction)
        {
            if (!_highlighted) RunCompare();
            if (_blocks.Count == 0)
            {
                SetStatus("没有差异。");
                return;
            }

            _currentBlock += direction;
            if (_currentBlock >= _blocks.Count) _currentBlock = 0;
            if (_currentBlock < 0) _currentBlock = _blocks.Count - 1;

            DiffBlock b = _blocks[_currentBlock];
            // 只移动光标，不选中文本（选中会盖住高亮颜色）
            _left.Select(CharOfLine(_left, b.LeftStart), 0);
            _right.Select(CharOfLine(_right, b.RightStart), 0);

            ScrollToLogicalLine(_left, b.LeftStart, 3);
            ScrollToLogicalLine(_right, b.RightStart, 3);
            RememberScroll();

            SetStatus(string.Format("第 {0} / {1} 处差异：左侧第 {2} 行（{3} 行）  <->  右侧第 {4} 行（{5} 行）",
                _currentBlock + 1, _blocks.Count,
                b.LeftStart + 1, b.LeftCount, b.RightStart + 1, b.RightCount));
        }
    }
}
